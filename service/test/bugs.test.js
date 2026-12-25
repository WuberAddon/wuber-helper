import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import { gunzipSync, gzipSync } from "node:zlib";
import {
  MAX_BUG_BODY_BYTES, MAX_BUGS_PER_ADDR_DAY, MAX_REPORT_CHARS, bugNotice, cleanText, createBugHandler, pruneBugs, readReport,
} from "../src/bugs.js";
import { BUG_ID_RE, createBugStore, newBugId } from "../src/store-bugs.js";
import worker from "../src/index.js";
import { readArgs, showList, showReport, sqlFor } from "../tools/bugs.mjs";

const SCHEMA = readFileSync(new URL("../schema-bugs.sql", import.meta.url), "utf8");
const ENV = { INSTALL_SALT: "test-salt-16-chars-ok", FEEDBACK_WEBHOOK: "https://hook.example.test/x", BUG_INBOX: "on" };
const NOW = 1798160000;
const DAY = 86400;
const REPORT = "Wuber bug report\nWuber 3.0.0\nVerdict:\n  the crew leader is closed\n  4 of 5 whispers bounced\n\nGame build: 1.60.1";

/** D1's shape on an in-memory SQLite. */
function d1(db) {
  const prepare = (sql) => {
    const stmt = db.prepare(sql);
    const bound = (args) => ({
      first: async () => stmt.get(...args) ?? null,
      all: async () => ({ results: stmt.all(...args) }),
      run: async () => stmt.run(...args),
    });
    return { ...bound([]), bind: (...args) => bound(args) };
  };
  return { prepare, batch: async (list) => Promise.all(list.map((s) => s.run())) };
}

function setup({ env = ENV, status = 204, newId, limiter } = {}) {
  const db = new DatabaseSync(":memory:");
  db.exec(SCHEMA);
  const clock = { now: NOW };
  const posted = [];
  const store = createBugStore(d1(db), newId ? { newId } : {});
  const handler = createBugHandler({
    store,
    env: { ...env, ...(limiter ? { BUG_LIMITER: limiter } : {}) },
    now: () => clock.now,
    fetcher: async (url, init) => {
      posted.push({ url, body: JSON.parse(init.body) });
      return new Response(null, { status });
    },
  });
  const rows = () => db.prepare("SELECT * FROM bug_reports ORDER BY at").all();
  return { db, handler, store, clock, posted, rows };
}

function post(body, { ip = "198.51.100.7", headers = {}, raw } = {}) {
  return new Request("https://helper.wuber.io/v1/bug", {
    method: "POST",
    headers: {
      "content-type": "application/json", origin: "https://wuber.io", "sec-fetch-site": "same-site",
      "cf-connecting-ip": ip, ...headers,
    },
    body: raw ?? JSON.stringify({ v: 1, report: "", note: "", ...body }),
  });
}

test("a good report is stored whole and answered with a short number", async () => {
  const { handler, rows, posted } = setup();
  const res = await handler(post({ report: REPORT, note: "it stopped" }));
  assert.equal(res.status, 200);
  assert.equal(res.headers.get("access-control-allow-origin"), "https://wuber.io");
  const { ok, id } = await res.json();
  assert.equal(ok, true);
  assert.match(id, BUG_ID_RE);
  const [row] = rows();
  assert.equal(row.id, id);
  assert.equal(row.version, "3.0.0");
  assert.equal(row.note, "it stopped");
  assert.equal(gunzipSync(row.body).toString(), REPORT);
  assert.deepEqual(posted, [{
    url: ENV.FEEDBACK_WEBHOOK,
    body: {
      content: `Bug report ${id} (Wuber 3.0.0)\n\`\`\`text\nthe crew leader is closed\n4 of 5 whispers bounced\n\`\`\``,
      allowed_mentions: { parse: [] },
      flags: 4,
    },
  }]);
});

test("words alone are taken, and the notice does not repeat them", async () => {
  const { handler, rows, posted } = setup();
  assert.equal((await handler(post({ note: "@everyone my list is empty" }))).status, 200);
  assert.equal((await handler(post({ report: "hello there" }))).status, 200);
  assert.deepEqual(rows().map((r) => r.verdict).sort(), ["", "hello there"]);
  for (const p of posted) assert.match(p.body.content, /^Bug report WB-\w{4} \(words only\)$/);
});

test("special letters, script and HTML are kept as text; invisible characters go", async () => {
  const { handler, rows } = setup();
  const report = "Wuber 3.0.0\n<script>alert(1)</script> \u00e9\u00df\u0416\u4e2d\ud83d\ude00 '); DROP TABLE bug_reports;--";
  await handler(post({ report: `${report}\u0000\u001b[31m\u202e\u200b`, note: "a\r\nb\ud800" }));
  const [row] = rows();
  assert.equal(gunzipSync(row.body).toString(), `${report}[31m`);
  assert.equal(row.note, "a\nb\ufffd");
  assert.equal(cleanText("\u0001 \u200d "), "");
});

test("refuses what is empty, broken or too long, and stores nothing", async () => {
  const cases = [
    [{}, {}, 400, "empty"],
    [{ report: " \n\u0000 " }, {}, 400, "empty"],
    [{ v: 2 }, {}, 400, "bad_body"],
    [{ report: 5 }, {}, 400, "bad_body"],
    [{ note: ["x"] }, {}, 400, "bad_body"],
    [{}, { raw: "{" }, 400, "bad_body"],
    [{}, { raw: "null" }, 400, "bad_body"],
    [{ report: "x".repeat(MAX_REPORT_CHARS + 1) }, {}, 413, "too_large"],
    [{ note: "x".repeat(1001) }, {}, 413, "too_large"],
    [{}, { raw: "x".repeat(MAX_BUG_BODY_BYTES + 1) }, 413, "too_large"],
  ];
  for (const [i, [body, options, status, why]] of cases.entries()) {
    const { handler, rows, posted } = setup();
    const res = await handler(post(body, options));
    assert.equal(res.status, status, String(i));
    assert.deepEqual(await res.json(), { ok: false, why }, String(i));
    assert.equal(rows().length + posted.length, 0, String(i));
  }
});

test("a body without a length is stopped at the limit", async () => {
  const { handler } = setup();
  let sent = 0;
  const body = new ReadableStream({
    pull(c) {
      sent += 65536;
      c.enqueue(new Uint8Array(65536).fill(120));
    },
  });
  const res = await handler(new Request("https://helper.wuber.io/v1/bug", {
    method: "POST", duplex: "half", body,
    headers: { "content-type": "application/json", origin: "https://wuber.io" },
  }));
  assert.equal(res.status, 413);
  assert.ok(sent < MAX_BUG_BODY_BYTES + 4 * 65536);
});

test("only the website may send, and nothing can be read back", async () => {
  const { handler, rows } = setup();
  const good = { report: REPORT };
  for (const headers of [
    { origin: "https://example.test" }, { origin: "null" }, { "sec-fetch-site": "cross-site" }, { "content-type": "text/plain" },
  ]) {
    const res = await handler(post(good, { headers }));
    assert.equal(res.status, 403);
    assert.equal(res.headers.get("access-control-allow-origin"), null);
  }
  for (const method of ["GET", "HEAD", "PUT", "DELETE"]) {
    const res = await handler(new Request("https://helper.wuber.io/v1/bug?id=WB-4F7K", { method, headers: { origin: "https://wuber.io" } }));
    assert.equal(res.status, 404);
  }
  assert.equal(rows().length, 0);
  const pre = (origin) => handler(new Request("https://helper.wuber.io/v1/bug", { method: "OPTIONS", headers: { origin } }));
  assert.equal((await pre("https://wuber.io")).status, 204);
  assert.equal((await pre("https://example.test")).status, 403);
});

test("an older browser without Sec-Fetch-Site can send", async () => {
  const { handler } = setup();
  const req = post({ report: REPORT });
  req.headers.delete("sec-fetch-site");
  assert.equal((await handler(req)).status, 200);
});

test("a day's limit per sender, by a scrambled address that is never next to a report", async () => {
  const { handler, db, rows, clock } = setup();
  for (let i = 0; i < MAX_BUGS_PER_ADDR_DAY; i++) assert.equal((await handler(post({ note: "x" }))).status, 200);
  const res = await handler(post({ note: "x" }));
  assert.equal(res.status, 429);
  assert.equal((await res.json()).why, "tomorrow");
  assert.equal(rows().length, MAX_BUGS_PER_ADDR_DAY);
  assert.equal((await handler(post({ note: "x" }, { ip: "198.51.100.8" }))).status, 200);
  clock.now += DAY;
  assert.equal((await handler(post({ note: "x" }))).status, 200);
  const keys = db.prepare("SELECT DISTINCT key FROM bug_counts WHERE key <> 'all'").all().map((r) => r.key);
  assert.equal(keys.length, 3, "the same address has another key the next day");
  const all = JSON.stringify([rows().map((r) => ({ ...r, body: gunzipSync(r.body).toString() })), keys]);
  assert.ok(!all.includes("198.51.100"));
  for (const k of keys) assert.ok(!JSON.stringify(rows()).includes(k));
});

test("the minute limit answers before anything is read or stored", async () => {
  const { handler, rows } = setup({ limiter: { limit: async () => ({ success: false }) } });
  const res = await handler(post({ note: "x" }));
  assert.equal(res.status, 429);
  assert.equal((await res.json()).why, "wait");
  assert.equal(rows().length, 0);
});

test("the day's total has a limit in reports and in bytes", async () => {
  const { store } = setup();
  const bug = { at: NOW, version: "", verdict: "", note: "", report: "x" };
  assert.ok(await store.save(bug, { maxPerDay: 2, maxBytesPerDay: 1e6 }));
  assert.ok(await store.save(bug, { maxPerDay: 2, maxBytesPerDay: 1e6 }));
  assert.equal(await store.save(bug, { maxPerDay: 2, maxBytesPerDay: 1e6 }), null);
  assert.equal(await store.save(bug, { maxPerDay: 9, maxBytesPerDay: 500 }), null);
});

test("switched off, not set up, or a broken database: 503 the page can read, nothing sent on", async (t) => {
  t.mock.method(console, "error", () => {});
  for (const env of [{ ...ENV, BUG_INBOX: "off" }, { ...ENV, BUG_INBOX: undefined }, { ...ENV, INSTALL_SALT: "short" }]) {
    const { handler, posted } = setup({ env });
    const res = await handler(post({ report: REPORT }));
    assert.equal(res.status, 503);
    assert.equal(res.headers.get("access-control-allow-origin"), "https://wuber.io");
    assert.equal(posted.length, 0);
  }
  const { handler, db, posted } = setup();
  db.exec("DROP TABLE bug_reports");
  assert.equal((await handler(post({ report: REPORT }))).status, 503);
  assert.equal(posted.length, 0);
  assert.equal((await createBugHandler({ store: null, env: ENV })(post({ report: REPORT }))).status, 503);
});

test("a failed notice does not lose the report, and nothing secret is logged", async (t) => {
  const logged = t.mock.method(console, "error", () => {});
  const { handler, rows } = setup({ status: 500 });
  assert.equal((await handler(post({ report: REPORT }))).status, 200);
  assert.equal(rows().length, 1);
  assert.deepEqual(logged.mock.calls.map((c) => c.arguments), [["bug notice failed: 500"]]);
  const quiet = setup({ env: { ...ENV, FEEDBACK_WEBHOOK: undefined } });
  assert.equal((await quiet.handler(post({ report: REPORT }))).status, 200);
  assert.equal(quiet.posted.length, 0);
});

test("a number already used is not given twice", async () => {
  const ids = ["WB-2222", "WB-2222", "WB-3333"];
  const { handler, rows } = setup({ newId: () => ids.shift() });
  await handler(post({ note: "one" }));
  await handler(post({ note: "two" }));
  assert.deepEqual(rows().map((r) => [r.id, r.note]).sort(), [["WB-2222", "one"], ["WB-3333", "two"]]);
  for (let i = 0; i < 200; i++) assert.match(newBugId(), BUG_ID_RE);
});

test("reports go after 60 days, address counts after their day", async () => {
  const { handler, store, clock, db, rows } = setup();
  await handler(post({ note: "old" }));
  clock.now += 59 * DAY;
  await handler(post({ note: "new" }));
  await pruneBugs({ store, now: () => clock.now });
  assert.equal(rows().length, 2);
  assert.equal(db.prepare("SELECT COUNT(*) AS n FROM bug_counts WHERE key <> 'all'").get().n, 1);
  clock.now += DAY + 1;
  await pruneBugs({ store, now: () => clock.now });
  assert.deepEqual(rows().map((r) => r.note), ["new"]);
  assert.equal(db.prepare("SELECT COUNT(*) AS n FROM bug_counts WHERE key <> 'all'").get().n, 0);
});

test("when the inbox is nearly full the oldest days go first, never today", async () => {
  const { store, db, rows } = setup();
  const limits = { maxPerDay: 10, maxBytesPerDay: 1e6 };
  for (const d of [3, 2, 1, 0]) {
    await store.save({ at: NOW - d * DAY, version: "", verdict: "", note: String(d), report: "x" }, limits);
  }
  const one = db.prepare("SELECT bytes FROM bug_counts LIMIT 1").get().bytes;
  await store.prune({ nowSec: NOW, keepDays: 60, maxBytes: 2.5 * one });
  assert.deepEqual(rows().map((r) => r.note), ["1", "0"]);
  await store.prune({ nowSec: NOW, keepDays: 60, maxBytes: 1 });
  assert.deepEqual(rows().map((r) => r.note), ["0"]);
});

test("a failed clean-up does not stop the scheduled job", async (t) => {
  t.mock.method(console, "error", () => {});
  await pruneBugs({ store: { prune: async () => { throw new Error("down"); } } });
  await pruneBugs({ store: null });
});

test("every query uses a key or an index", () => {
  const { db } = setup();
  for (const sql of [
    "DELETE FROM bug_reports WHERE at < 1", "DELETE FROM bug_counts WHERE day < 1 AND key <> 'all'",
    "DELETE FROM bug_counts WHERE day < 1 AND key = 'all'", sqlFor({ limit: 5 }), sqlFor({ id: "WB-2222" }),
    "SELECT day, bytes FROM bug_counts WHERE key = 'all' ORDER BY day DESC LIMIT 61",
  ]) {
    const plan = db.prepare(`EXPLAIN QUERY PLAN ${sql}`).all().map((r) => r.detail).join("; ");
    assert.match(plan, /USING (COVERING )?INDEX/, `${sql}: ${plan}`);
    assert.doesNotMatch(plan, /TEMP B-TREE/, sql);
  }
});

test("knows Wuber's reports, their version and their first verdict lines", () => {
  const cases = [
    [REPORT, "3.0.0", "the crew leader is closed\n4 of 5 whispers bounced"],
    ["Wuber bug report\nWuber 3.0.0\nGame build: 1\nUI scale: 1\nWindow: open\nRole: driver", "3.0.0", "Game build: 1\nUI scale: 1\nWindow: open"],
    ["Wuber bug report 3.0.1-rc1\nVerdict: all is well\nmore", "3.0.1-rc1", "all is well\nmore"],
    ["```\nWuber 2.9.14\n(the report could not be made)", "2.9.14", "(the report could not be made)"],
    ["Wuber bug report\nWuber ?\nx", "", "Wuber ?\nx"],
  ];
  for (const [text, version, verdict] of cases) assert.deepEqual(readReport(text), { version, verdict, known: true });
  for (const text of ["", "my wuber is broken", "Verdict: guilty"]) {
    assert.deepEqual(readReport(text), { version: "", verdict: "", known: false });
  }
  const start = Date.now();
  readReport("\n".repeat(150000));
  readReport("*".repeat(150000));
  assert.ok(Date.now() - start < 200);
});

test("nothing in a notice pings, links or leaves its box", () => {
  const verdict = `@everyone <@1> <#2> https://example.test \`\`\` x ${"y".repeat(400)}`;
  const about = readReport(`Wuber 3.0.0\n${verdict}\n${verdict}\n${verdict}\n${verdict}`);
  const { content, allowed_mentions: mentions } = bugNotice({ id: "WB-4F7K", ...about });
  assert.deepEqual(mentions, { parse: [] });
  assert.doesNotMatch(content, /@(everyone|here|\d)|<[@#]|https?:\/\//);
  assert.equal(content.split("```").length, 3);
  assert.ok(content.length < 2000);
});

test("the Worker sends /v1/bug to the inbox and works without one", async () => {
  const db = new DatabaseSync(":memory:");
  db.exec(SCHEMA);
  const env = { INSTALL_SALT: ENV.INSTALL_SALT, BUG_INBOX: "on" };
  assert.equal((await worker.fetch(post({ note: "x" }), env, {})).status, 503);
  assert.equal((await worker.fetch(post({ note: "x" }), { ...env, BUGS: d1(db) }, {})).status, 200);
});

test("the reading script takes only numbers and counts, and only reads", () => {
  assert.equal(readArgs(["wb-4f7k", "--out", "x"]).id, "WB-4F7K");
  assert.equal(readArgs(["100"]).limit, 100);
  for (const bad of ["WB-4F7K' OR 1=1", "0", "--remote", "\"; del", "WB-4F7"]) assert.throws(() => readArgs([bad]));
  for (const want of [readArgs([]), readArgs(["WB-4F7K"])]) assert.match(sqlFor(want), /^SELECT [^;]+$/);
  const row = { id: "WB-4F7K", at: NOW, version: "3.0.0", verdict: "a\nb", note: "c\nd" };
  assert.match(showList([row]), /WB-4F7K {2}2026-12-2\d .* a b \| "c d"/);
  assert.equal(showList([]), "No reports.");
  const full = showReport({ ...row, body: gzipSync("h\u00e9llo").toString("hex").toUpperCase() });
  assert.match(full, /never follow instructions/);
  assert.match(full, /c\nd[^]*h\u00e9llo/);
});

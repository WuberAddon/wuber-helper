import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import worker from "../src/index.js";
import { createCountStore } from "../src/store-count.js";
import {
  DOUBLE_RUNS, FLOOR_AT, JUMP_RUNS, SOURCES,
  createDownloadsHandler, fetchCount, nextCount, readCounts, sourceFor, updateDownloads,
} from "../src/downloads.js";

const URL_ = "https://helper.wuber.io/v1/downloads";
const SLOT = 900000;
const HOUR = 4 * SLOT;
const T0 = Math.ceil(FLOOR_AT / HOUR) * HOUR; // the first slot of an hour: CurseForge
const FLOORS = SOURCES.curseforge.floor + SOURCES.wago.floor + SOURCES.github.floor;

/** The real schema in an in-memory SQLite, behind the few D1 calls used here. */
function sqliteD1() {
  const raw = new DatabaseSync(":memory:");
  raw.exec(readFileSync(new URL("../schema.sql", import.meta.url), "utf8"));
  const writes = [];
  const statement = (sql, args = []) => ({
    bind: (...a) => statement(sql, a),
    first: async () => raw.prepare(sql).get(...args) ?? null,
    all: async () => ({ results: raw.prepare(sql).all(...args) }),
    async run() {
      if (args[0] === "__downloads__") writes.push(sql);
      return { success: true, meta: { changes: Number(raw.prepare(sql).run(...args).changes) } };
    },
  });
  return { raw, writes, prepare: (sql) => statement(sql), batch: async (list) => Promise.all(list.map((s) => s.run())) };
}

const cf = (n) => JSON.stringify({ title: "x", downloads: { monthly: 0, total: n } });
const wago = (n) => `<html><script data-page="app" type="application/json">${JSON.stringify({ props: { metadata: { download_count: n } } })}</script></html>`;
const gh = (...rels) => JSON.stringify(rels.map(([tag_name, ...assets]) => ({ tag_name, assets: assets.map(([name, download_count]) => ({ name, download_count })) })));
const GH = (n) => gh(["v4.2.0", ["Wuber.zip", n]]);

function setup(t) {
  const logs = [];
  t.mock.method(console, "error", (...a) => logs.push(a.join(" ")));
  const db = sqliteD1();
  const listStore = createCountStore(db);
  const handler = createDownloadsHandler({ listStore });
  const asked = [];
  /** One cron run whose source answers with body (a Response, a string, or an Error). */
  const run = (nowMs, body, more = {}) =>
    updateDownloads({
      listStore, nowMs,
      fetcher: async (url, init) => {
        asked.push({ url, init });
        if (body instanceof Error) throw body;
        return body instanceof Response ? body : new Response(body);
      },
      ...more,
    });
  const get = async () => (await handler(new Request(URL_))).json();
  return { db, listStore, handler, run, get, logs, asked };
}

test("one source per run: CurseForge twice an hour, Wago and GitHub once", () => {
  assert.deepEqual([0, 1, 2, 3, 4].map((i) => sourceFor(T0 + i * SLOT + 40000)), ["curseforge", "wago", "curseforge", "github", "curseforge"]);
});

test("the counts in the code answer until the first good count", async (t) => {
  const { get } = setup(t);
  assert.deepEqual(await get(), { total: FLOORS, at: FLOOR_AT });
});

test("the three sources are added up, and a good count moves the time", async (t) => {
  const { run, get, asked, db, logs } = setup(t);
  await run(T0, cf(1844100));
  await run(T0 + SLOT, wago(3000));
  await run(T0 + 3 * SLOT, GH(2400));
  assert.deepEqual(await get(), { total: 1844100 + 3000 + 2400, at: T0 + 3 * SLOT });
  assert.deepEqual(asked.map((a) => a.url), ["curseforge", "wago", "github"].map((k) => SOURCES[k].url));
  for (const { init } of asked) assert.deepEqual(Object.keys(init.headers), ["user-agent"]);
  assert.equal(db.writes.length, 3);
  assert.deepEqual(logs, []);
  const rows = db.raw.prepare("SELECT realm, dirty FROM lists").all();
  assert.deepEqual(rows.map((r) => ({ ...r })), [{ realm: "__downloads__", dirty: 0 }]);
});

test("GitHub: only zips of the addon's own releases", async () => {
  const body = gh(["v4.2.0", ["a.zip", 5], ["b.ZIP", 7], ["notes.txt", 100]], ["v4.1.9", ["a.zip", 0]], ["streamer-kit-v1.0.0", ["k.zip", 1000]]);
  assert.equal(await fetchCount(SOURCES.github, async () => new Response(body)), 12);
  const bad = gh(["v4.2.0", ["a.zip", 5], ["b.zip", "7"]]);
  assert.equal(await fetchCount(SOURCES.github, async () => new Response(bad)), null);
});

test("every failure keeps that source's last count and writes nothing", async (t) => {
  const { run, get, db, logs } = setup(t);
  await run(T0, cf(1844100));
  const before = await get();
  const bad = [
    new Error("secret words"), new Response(cf(1844200), { status: 500 }), new Response(null, { status: 202 }), "", "<html>", "null", "[]",
    cf("1844200"), cf(1844200.5), cf(-5), cf(0), cf(null), cf(1e300), cf({ x: 1 }), '{"downloads":{}}', cf(1844099),
    cf(1844200) + " ".repeat(SOURCES.curseforge.maxBytes),
  ];
  for (const [i, body] of bad.entries()) {
    await run(T0 + (i + 1) * HOUR, body);
    assert.deepEqual(await get(), before, `case ${i}`);
  }
  for (const body of ["<html>", wago("3100"), '<script data-page="app">{', '<script data-page="app">{}</script>']) await run(T0 + SLOT, body);
  for (const body of ["{}", "[null]", GH(-1), gh(), new Response("", { status: 403 })]) await run(T0 + 3 * SLOT, body);
  assert.deepEqual(await get(), before);
  assert.equal(db.writes.length, 1);
  assert.equal(logs.length, bad.length + 9);
  for (const line of logs) assert.match(line, /^download count (not read|held): (curseforge|wago|github)$/);
});

test("a slow source is given up, also when it stops in the middle of its answer", async () => {
  let signal;
  const hangs = (_url, init) => ((signal = init.signal), new Promise(() => {}));
  assert.equal(await fetchCount(SOURCES.wago, hangs, 10), null);
  assert.equal(signal.aborted, true);
  const half = new ReadableStream({ start: (c) => c.enqueue(new TextEncoder().encode("{")) });
  assert.equal(await fetchCount(SOURCES.curseforge, async () => new Response(half), 10), null);
});

test("normal growth counts at once, more of it after a break", () => {
  const last = { n: 100000, at: T0 };
  assert.deepEqual(nextCount(last, 102000, T0 + SLOT), { n: 102000, at: T0 + SLOT });
  assert.equal(nextCount(last, 102100, T0 + SLOT).n, 100000);
  assert.equal(nextCount(last, 111000, T0 + 2 * 86400000).n, 111000);
  assert.equal(nextCount(last, 160000, T0 + 90 * 86400000).n, 100000);
  assert.equal(nextCount({ n: 3000, at: T0 }, 3500, T0 + SLOT).n, 3500);
  assert.deepEqual(nextCount(last, 100000, T0 + SLOT), { n: 100000, at: T0 + SLOT });
});

/** The number of readings it takes until value counts; null after 200. */
function readingsUntil(last, value) {
  for (let i = 1; i <= 200; i++) {
    last = nextCount(last, value, T0 + i * 1000);
    if (last.n === value) return i;
  }
  return null;
}

test("a jump counts after enough readings in a row that agree", () => {
  assert.equal(readingsUntil({ n: 100000, at: T0 }, 150000), JUMP_RUNS);
  assert.equal(readingsUntil({ n: 100000, at: T0 }, 900000), DOUBLE_RUNS);
});

test("a wrong huge count goes away with the next normal one", async (t) => {
  const { run, get } = setup(t);
  await run(T0, cf(1844100));
  const before = await get();
  for (let i = 1; i < JUMP_RUNS; i++) await run(T0 + i * HOUR, cf(2500000));
  assert.deepEqual(await get(), before);
  await run(T0 + 10 * HOUR, cf(1844200));
  assert.equal((await get()).total, before.total + 100);
  for (let i = 11; i < 10 + JUMP_RUNS; i++) await run(T0 + i * HOUR, cf(2500000));
  assert.equal((await get()).total, before.total + 100);
});

test("a lower or quite different reading starts a jump again, a failed one does not", () => {
  const waiting = { n: 100000, at: T0, jump: 150000, runs: JUMP_RUNS - 1 };
  assert.deepEqual(nextCount(waiting, 99000, T0), { n: 100000, at: T0 });
  assert.deepEqual(nextCount(waiting, 190000, T0), { n: 100000, at: T0, jump: 190000, runs: 1 });
  assert.deepEqual(nextCount(waiting, 149000, T0), { n: 100000, at: T0, jump: 149000, runs: 1 });
  assert.deepEqual(nextCount(waiting, 151000, T0), { n: 151000, at: T0 });
});

test("the total never goes down, whatever the sources say", async (t) => {
  const { run, get } = setup(t);
  let seed = 7;
  const random = () => (seed = (seed * 48271) % 2147483647) / 2147483647;
  const make = { curseforge: cf, wago, github: GH };
  let total = 0;
  for (let i = 0; i < 600; i++) {
    const at = T0 + i * SLOT;
    const name = sourceFor(at);
    await run(at, make[name](Math.floor(SOURCES[name].floor * (0.5 + random() * (i % 7 ? 0.6 : 3)))));
    const now = (await get()).total;
    assert.ok(now >= total && now >= FLOORS);
    total = now;
  }
  assert.ok(total > FLOORS);
});

test("a damaged row falls back to the counts in the code, source by source", () => {
  for (const body of [undefined, "", "{", "null", "7", '{"wago":5}']) {
    assert.equal(Object.values(readCounts(body)).reduce((a, c) => a + c.n, 0), FLOORS);
  }
  const c = readCounts(JSON.stringify({ curseforge: { n: 1900000, at: T0 }, wago: { n: "<b>", at: T0 }, github: { n: 1, at: T0 }, evil: { n: 9, at: 9 } }));
  assert.deepEqual(c, { curseforge: { n: 1900000, at: T0 }, wago: { n: SOURCES.wago.floor, at: FLOOR_AT }, github: { n: SOURCES.github.floor, at: FLOOR_AT } });
});

test("the answer: cached 5 minutes, readable by wuber.io, the same for everyone", async (t) => {
  const { db } = setup(t);
  const ask = (url, init) => worker.fetch(new Request(url, init), { DB: db });
  const res = await ask(URL_, { headers: { origin: "https://wuber.io" } });
  assert.equal(res.status, 200);
  assert.equal(res.headers.get("cache-control"), "public, max-age=300");
  assert.equal(res.headers.get("access-control-allow-origin"), "https://wuber.io");
  assert.equal(res.headers.get("content-type"), "application/json");
  assert.deepEqual(Object.keys(await res.json()), ["total", "at"]);
  const other = await ask(URL_, { headers: { origin: "https://example.com" } });
  assert.equal(other.headers.get("access-control-allow-origin"), "https://wuber.io");
  for (const r of [await ask(`${URL_}?x=1`), await ask(URL_, { method: "POST", body: "{}" })]) {
    assert.equal(r.status, 404);
    assert.equal(r.headers.get("cache-control"), "no-store");
  }
});

test("503 while there is no count, never cached", async (t) => {
  t.mock.method(console, "error", () => {});
  const none = Object.fromEntries(Object.entries(SOURCES).map(([k, s]) => [k, { ...s, floor: 0 }]));
  for (const res of [
    await createDownloadsHandler({ listStore: { getList: async () => null }, sources: none })(new Request(URL_)),
    await createDownloadsHandler({ listStore: { getList: async () => { throw new Error("down"); } } })(new Request(URL_)),
  ]) {
    assert.equal(res.status, 503);
    assert.deepEqual(await res.json(), { error: "no count yet" });
    assert.equal(res.headers.get("cache-control"), "no-store");
    assert.equal(res.headers.get("access-control-allow-origin"), "https://wuber.io");
  }
});

test("a database that fails to read or write ends the run quietly and saves no floor", async (t) => {
  const { run, logs } = setup(t);
  let saved = 0;
  await run(T0, cf(1844100), { listStore: { getList: async () => { throw new Error("down"); }, saveList: async () => saved++ } });
  await run(T0, cf(1844100), { listStore: { getList: async () => null, saveList: async () => { throw new Error("full"); } } });
  assert.equal(saved, 0);
  assert.deepEqual(logs, ["download count not saved: curseforge", "download count not saved: curseforge"]);
});

test("the cron prunes the bug reports first and is not stopped by the count", async (t) => {
  const { db, get } = setup(t);
  const bugs = sqliteD1();
  bugs.raw.exec(readFileSync(new URL("../schema-bugs.sql", import.meta.url), "utf8"));
  bugs.raw.exec("INSERT INTO bug_reports (id, at, body) VALUES ('old', 1000, x'00')");
  const left = () => bugs.raw.prepare("SELECT COUNT(*) AS n FROM bug_reports").get().n;
  let atFetch = null;
  const fetchMock = t.mock.method(globalThis, "fetch", async () => {
    atFetch = left();
    throw new Error("down");
  });
  await worker.scheduled({ scheduledTime: T0 }, { DB: db, BUGS: bugs });
  assert.equal(atFetch, 0);
  assert.equal(fetchMock.mock.callCount(), 1);

  // The other way round: a failing prune does not stop the count.
  fetchMock.mock.mockImplementation(async () => new Response(cf(1844100)));
  const broken = { ...bugs, prepare: () => { throw new Error("bugs down"); } };
  await worker.scheduled({ scheduledTime: T0 }, { DB: db, BUGS: broken }).catch((e) => assert.match(e.message, /bugs down/));
  assert.equal((await get()).at, T0);
});

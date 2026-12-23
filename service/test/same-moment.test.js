import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import { createHandler } from "../src/routes.js";
import { createD1Store } from "../src/store-d1.js";

// Requests that arrive together. Every database call takes time here, so the requests overlap as they do on the
// live service; a batch is one transaction, as in D1. The steps are counted, not timed: each run is the same.

const ENV = { ADMIN_TOKEN: "test-admin-token-24-chars-ok", INSTALL_SALT: "test-salt-16-chars-ok" };
const T0 = 1765091400;
const DAY = 86400;
const OWNER = "a".repeat(32);
const install = (n) => n.toString(16).padStart(32, "0");
const MIA = { name: "Mia Farwalker", realm: "EU-PvE", faction: "H" };
const LETTERS = "abcdefghijklmnopqrstuvwxyz";
const nameNo = (n) => `Name${LETTERS[n % 26]}${LETTERS[Math.floor(n / 26) % 26]}${LETTERS[Math.floor(n / 676) % 26]} Walker`;
const steps = async (n) => {
  for (let i = 0; i < n; i++) await new Promise((r) => setImmediate(r));
};
const CALL = 4;

function setup(options = {}) {
  const sqlite = new DatabaseSync(":memory:");
  sqlite.exec(readFileSync(new URL("../schema.sql", import.meta.url), "utf8"));
  const exec = (sql, args) => {
    const st = sqlite.prepare(sql);
    if (/^\s*select|\breturning\b/i.test(sql)) return { results: st.all(...args), meta: { changes: 0 } };
    return { results: [], meta: { changes: Number(st.run(...args).changes) } };
  };
  const call = async (work) => {
    await steps(CALL);
    return work();
  };
  const db = {
    prepare: (sql) => ({
      bind: (...args) => ({
        sql,
        args,
        first: () => call(() => exec(sql, args).results[0] ?? null),
        all: () => call(() => exec(sql, args)),
        run: () => call(() => exec(sql, args)),
      }),
    }),
    batch: (stmts) => call(() => {
      sqlite.exec("BEGIN");
      try {
        const out = stmts.map((s) => exec(s.sql, s.args));
        sqlite.exec("COMMIT");
        return out;
      } catch (e) {
        sqlite.exec("ROLLBACK");
        throw e;
      }
    }),
  };
  const clock = { sec: T0 };
  const handler = createHandler({ store: createD1Store(db), env: ENV, now: () => clock.sec, sendCounters: new Map(), ...options });
  const post = async (path, body, ip, headers = {}) => {
    const r = await handler(new Request(`https://helper.wuber.io${path}`, {
      method: "POST",
      headers: { "content-type": "application/json", "cf-connecting-ip": ip, ...headers },
      body: JSON.stringify(body),
    }));
    return { status: r.status, body: await r.json() };
  };
  const send = (who, body, ip = "198.51.100.1") => post("/v1/send", { v: 1, install: who, ...body }, ip);
  const takeOff = (ip = "198.51.100.9", name = MIA.name) =>
    post("/v1/takeoff", { name, realm: MIA.realm }, ip, { origin: "https://wuber.io", "sec-fetch-site": "same-site" });
  const strike = () =>
    post("/v1/strike", { name: MIA.name, realm: MIA.realm, undo: false }, "198.51.100.8", { authorization: `Bearer ${ENV.ADMIN_TOKEN}` });
  const all = (sql) => sqlite.prepare(sql).all();
  return { sqlite, clock, send, takeOff, strike, all };
}

/** One upload of the name in every step around the removal. */
async function together(t, removal, first, uploads = 40) {
  const jobs = [];
  for (let k = 0; k < uploads; k++) {
    if (k === first) jobs.push(removal());
    jobs.push(t.send(install(100 + k), { chars: [{ ...MIA, role: "r" }] }, `203.0.113.${k}`));
    await steps(1);
  }
  await Promise.all(jobs);
}

test("a website removal leaves the name to the Helper that listed it, whatever arrives at the same moment", async () => {
  for (const first of [0, 5, 10]) {
    const t = setup();
    await t.send(OWNER, { chars: [{ ...MIA, role: "d" }] });
    await together(t, () => t.takeOff(), first);
    assert.deepEqual(t.all("SELECT name FROM names"), []);
    assert.deepEqual(t.all("SELECT why FROM removed").map((r) => r.why), ["site_ask"]);
    const back = await t.send(OWNER, { chars: [{ ...MIA, role: "d" }] });
    assert.deepEqual(back.body, { ok: true, takeoff_asked: [MIA] });
  }
});

test("a removal by the team stands, whatever arrives at the same moment, for a listed and an unlisted name", async () => {
  for (const listed of [true, false]) {
    const t = setup();
    if (listed) await t.send(OWNER, { chars: [{ ...MIA, role: "d" }] });
    // Without a listing the first uploads may list the name before the removal is there: it goes again with the removal.
    await together(t, () => t.strike(), 0);
    assert.deepEqual(t.all("SELECT name FROM names"), [], `listed before: ${listed}`);
    assert.deepEqual(t.all("SELECT why FROM removed").map((r) => r.why), ["strike"]);
  }
});

test("a removal by the team at any step of an upload is not undone by it", async () => {
  for (const before of ["nothing", "a question", "an old hold"]) {
    for (let at = 0; at < 40; at++) {
      const t = setup();
      if (before === "a question") {
        await t.send(OWNER, { chars: [{ ...MIA, role: "d" }] });
        await t.takeOff();
      }
      if (before === "an old hold") {
        await t.takeOff();
        t.clock.sec += DAY;
      }
      const job = t.send(OWNER, { chars: [{ ...MIA, role: "d" }] });
      await steps(at);
      await t.strike();
      await job;
      assert.deepEqual(t.all("SELECT name FROM names"), [], `${before}, step ${at}`);
      assert.deepEqual(t.all("SELECT why FROM removed").map((r) => r.why), ["strike"]);
    }
  }
});

test("a website removal during the listing Helper's own upload never leaves the name free", async () => {
  for (let at = 0; at < 40; at++) {
    const t = setup();
    await t.send(OWNER, { chars: [{ ...MIA, role: "d" }] });
    await t.takeOff("198.51.100.7");
    const job = t.send(OWNER, { chars: [{ ...MIA, role: "d" }] });
    await steps(at);
    await t.takeOff();
    await job;
    const other = await t.send(install(9), { chars: [{ ...MIA, role: "r" }] }, "203.0.113.9");
    assert.equal(other.body.refused?.length, 1, `step ${at}`);
  }
});

test("two Helpers that list the two sides at the same moment: one holds the name", async () => {
  for (let gap = 0; gap < 12; gap++) {
    const t = setup();
    const one = t.send(OWNER, { chars: [{ ...MIA, role: "d" }] });
    await steps(gap);
    await Promise.all([one, t.send(install(9), { chars: [{ ...MIA, faction: "A", role: "d" }] }, "203.0.113.9")]);
    assert.equal(t.all("SELECT name FROM names").length, 1, `gap ${gap}`);
  }
});

test("uploads sent together count one by one against the limits of their address", async () => {
  const t = setup();
  const ip = "203.0.113.7";
  const list = (from) => Array.from({ length: 50 }, (_, i) => ({ name: nameNo(from + i), realm: "EU-PvE", faction: "H", role: "d" }));
  const answers = await Promise.all(Array.from({ length: 19 }, (_, k) => t.send(install(k + 1), { chars: list(k * 50) }, ip)));
  assert.equal(t.all("SELECT COUNT(*) AS n FROM names")[0].n, 100);
  assert.ok(answers.every((r) => r.status === 200 || (r.status === 429 && r.body.why === "rate_limit")));

  const u = setup({ maxWritesPerAddrDay: 300, addrRefreshReserve: 0 });
  await u.send(OWNER, { chars: list(0) });
  await Promise.all(Array.from({ length: 19 }, (_, k) =>
    u.send(install(k + 1), { seen: list(0).map(({ role, ...n }) => ({ ...n, at: T0 - 100 + k })) }, ip)));
  const spent = u.all("SELECT seen FROM installs WHERE hash LIKE '__addr_new__:%' ORDER BY seen DESC")[0].seen;
  assert.ok(spent <= 360, `${spent} rows`);
});

test("two uploads from one address at the same moment are both stored", async () => {
  for (let gap = 0; gap < 12; gap++) {
    const t = setup();
    const one = t.send(OWNER, { chars: [{ ...MIA, role: "d" }] });
    await steps(gap);
    const both = await Promise.all([one, t.send(install(9), { chars: [{ ...MIA, name: "Dan Oakhollow", role: "d" }] })]);
    assert.deepEqual(both.map((r) => r.body), [{ ok: true }, { ok: true }]);
    assert.equal(t.all("SELECT name FROM names").length, 2);
    assert.equal(t.all("SELECT sends FROM installs WHERE hash LIKE '__addr_new__:%'")[0].sends, 2);
  }
});

test("website removals sent together count one by one against the day's limit", async () => {
  const t = setup();
  // One counter per handler stands for one server; the day's limit holds across servers.
  t.sqlite.exec("DELETE FROM installs");
  await t.takeOff("203.0.113.7", "Warm Up");
  t.sqlite.exec("UPDATE installs SET sends = 8 WHERE hash LIKE '__addr_takeoff__:%'");
  const answers = await Promise.all(["One", "Two", "Three", "Four"].map((n) => t.takeOff("203.0.113.7", `Name ${n}`)));
  assert.equal(answers.filter((r) => r.status === 200).length, 2);
  assert.equal(t.all("SELECT sends FROM installs WHERE hash LIKE '__addr_takeoff__:%'")[0].sends, 10);
});

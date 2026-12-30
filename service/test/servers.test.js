import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import { createHandler } from "../src/routes.js";
import { createFakeStore } from "../src/store-fake.js";
import { createD1Store } from "../src/store-d1.js";
import { createD1ListStore, createListRebuilder, runScheduled } from "../src/lists.js";
import { createServersHandler, aggregateServers, checkServerEntries, SERVER_KEEP_SEC, SERVERS_SAVE_SEC } from "../src/servers.js";

const ENV = { ADMIN_TOKEN: "test-admin-token-24-chars-ok", INSTALL_SALT: "test-salt-16-chars-ok" };
const BASE = "https://helper.wuber.io";
const id = (n) => String(n).padStart(32, "0");

/** The real schema in an in-memory SQLite, behind the few D1 calls the service makes. */
function sqliteD1() {
  const db = new DatabaseSync(":memory:");
  db.exec(readFileSync(new URL("../schema.sql", import.meta.url), "utf8"));
  const statement = (sql, args = []) => ({
    bind: (...a) => statement(sql, a),
    async first() {
      return db.prepare(sql).get(...args) ?? null;
    },
    async all() {
      return { results: db.prepare(sql).all(...args) };
    },
    async run() {
      const r = db.prepare(sql).run(...args);
      return { success: true, meta: { changes: Number(r.changes) } };
    },
  });
  return {
    raw: db,
    prepare: (sql) => statement(sql),
    async batch(stmts) {
      const out = [];
      for (const s of stmts) out.push(/^\s*select/i.test(s.sql) ? await s.all() : await s.run());
      return out;
    },
  };
}

function withSql(d1) {
  const prepare = d1.prepare;
  d1.prepare = (sql) => {
    const wrap = (st) => Object.assign(st, { sql, bind: ((bind) => (...a) => wrap(bind(...a)))(st.bind) });
    return wrap(prepare(sql));
  };
  return d1;
}

function setup() {
  const db = withSql(sqliteD1());
  const store = createD1Store(db);
  const listStore = createD1ListStore(db);
  const clock = { sec: 1765600000 };
  const onListsChanged = createListRebuilder({ listStore, now: () => clock.sec * 1000, gapMs: 0 });
  const handler = createHandler({ store, env: ENV, now: () => clock.sec, onListsChanged });
  const serversHandler = createServersHandler({ listStore, now: () => clock.sec });
  const post = (path, body) =>
    handler(new Request(`${BASE}${path}`, { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(body) }));
  const charFor = (n) => {
    const a = String.fromCharCode(65 + Math.floor(n / 26));
    const b = String.fromCharCode(65 + (n % 26));
    return { name: `Server ${a}${b}name`, realm: "EU-PvE", faction: "H", role: "r" };
  };
  const send = (n, servers, extra = {}) => post("/v1/send", { v: 1, install: id(n), chars: [charFor(n)], off: [], seen: [], ...(servers === undefined ? {} : { servers }), ...extra });
  const get = async () => {
    const res = await serversHandler(new Request(`${BASE}/v1/servers`));
    return { res, body: await res.json() };
  };
  const claims = () => db.raw.prepare("SELECT * FROM server_claims").all();
  return { db, clock, post, send, get, claims, store, listStore };
}

const claim = (sid, realm) => [{ id: sid, realm }];

test("three installs saying the same realm publish it, with the cache header", async () => {
  const t = setup();
  for (const n of [1, 2, 3]) assert.equal((await t.send(n, claim(6939, "EU-PvE"))).status, 200);
  const { res, body } = await t.get();
  assert.equal(res.headers.get("cache-control"), "public, max-age=3600");
  assert.deepEqual(body, { v: 1, made: t.clock.sec, servers: { 6939: "EU-PvE" } });
});

test("two installs are not enough", async () => {
  const t = setup();
  for (const n of [1, 2]) await t.send(n, claim(6939, "EU-PvE"));
  assert.deepEqual((await t.get()).body.servers, {});
});

test("3 against 3 is not published, 3 against 1 is", async () => {
  const t = setup();
  for (const n of [1, 2, 3]) await t.send(n, claim(7001, "EU-PvP"));
  for (const n of [4, 5, 6]) await t.send(n, claim(7001, "EU-PvE"));
  for (const n of [1, 2, 3]) await t.send(n + 10, claim(7002, "EU-PvP"));
  await t.send(20, claim(7002, "EU-RP"));
  assert.deepEqual((await t.get()).body.servers, { 7002: "EU-PvP" });
});

test("the same install sending twice counts once, and a newer claim replaces its older one", async () => {
  const t = setup();
  for (let i = 0; i < 4; i++) await t.send(1, claim(6939, "EU-PvE"));
  await t.send(2, claim(6939, "EU-PvE"));
  assert.deepEqual((await t.get()).body.servers, {});
  assert.equal(t.claims().length, 2);
  await t.send(1, claim(6939, "EU-PvP"));
  assert.equal(t.claims().find((c) => c.realm === "EU-PvP").install_hash.length, 64);
  assert.equal(t.claims().length, 2);
});

test("forget removes the install's claims", async () => {
  const t = setup();
  for (const n of [1, 2, 3]) await t.send(n, claim(6939, "EU-PvE"));
  assert.equal(t.claims().length, 3);
  assert.equal((await t.post("/v1/forget", { v: 1, install: id(3) })).status, 200);
  assert.equal(t.claims().length, 2);
  assert.deepEqual((await t.get()).body.servers, {});
});

test("bad entries are dropped silently and the send still works", async () => {
  const t = setup();
  const bad = [
    { id: 0, realm: "EU-PvE" }, { id: 10000000, realm: "EU-PvE" }, { id: 1.5, realm: "EU-PvE" }, { id: "6939", realm: "EU-PvE" },
    { id: 5, realm: "Mars" }, { id: 6, realm: 7 }, null, 4, "x", { id: 7 }, [],
  ];
  const res = await t.send(1, [...bad, { id: 9999999, realm: "US-HC" }]);
  assert.equal(res.status, 200);
  assert.deepEqual(t.claims().map((c) => [c.server_id, c.realm]), [[9999999, "US-HC"]]);
  assert.equal((await t.send(2, "nope")).status, 200);
  assert.equal((await t.send(3, { id: 1, realm: "EU-PvE" })).status, 200);
  assert.equal(t.claims().length, 1);
});

test("at most 16 entries are read, and one id with two realms in a send is left out", async () => {
  const many = Array.from({ length: 20 }, (_, i) => ({ id: i + 1, realm: "EU-PvE" }));
  assert.equal(checkServerEntries(many).length, 16);
  assert.deepEqual(checkServerEntries([{ id: 1, realm: "EU-PvE" }, { id: 1, realm: "EU-PvP" }, { id: 2, realm: "EU-PvE" }]), [{ id: 2, realm: "EU-PvE" }]);
  const t = setup();
  await t.send(1, many);
  assert.equal(t.claims().length, 16);
});

test("an old Helper send without servers still works", async () => {
  const t = setup();
  const res = await t.send(1);
  assert.equal(res.status, 200);
  assert.deepEqual(await res.json(), { ok: true });
  assert.equal(t.claims().length, 0);
  assert.deepEqual((await t.get()).body.servers, {});
});

test("a rate-limited send stores no claims", async () => {
  const t = setup();
  let last;
  for (let i = 0; i < 62; i++) last = await t.send(1, claim(100 + (i % 3), "EU-PvE"));
  assert.equal(last.status, 429);
  assert.equal(t.claims().length, 3);
});

test("the cron deletes claims older than 60 days", async () => {
  const t = setup();
  await t.send(1, claim(6939, "EU-PvE"));
  t.clock.sec += SERVER_KEEP_SEC - 100;
  await runScheduled({ store: t.store, listStore: t.listStore, now: () => t.clock.sec });
  assert.equal(t.claims().length, 1);
  t.clock.sec += 200;
  await runScheduled({ store: t.store, listStore: t.listStore, now: () => t.clock.sec });
  assert.equal(t.claims().length, 0);
});

test("the table lists ids ascending and ignores anything under the bar", () => {
  const rows = [
    { server_id: 20, realm: "EU-PvP", n: 3 },
    { server_id: 5, realm: "EU-PvE", n: 4 },
    { server_id: 5, realm: "EU-PvP", n: 1 },
    { server_id: 9, realm: "US-PvE", n: 2 },
  ];
  assert.deepEqual(aggregateServers(rows), { 5: "EU-PvE", 20: "EU-PvP" });
  assert.deepEqual(Object.keys(aggregateServers(rows)), ["5", "20"]);
});

test("the fake store takes and forgets claims too", async () => {
  const store = createFakeStore();
  await store.upsertName({ realm: "EU-PvE", faction: "H", key: "mia farwalker", name: "Mia Farwalker", role: "d", confirmedDay: 20430, addedBy: "a" });
  await store.saveServers({ installHash: "a", entries: claim(1, "EU-PvE"), at: 1 });
  await store.saveServers({ installHash: "a", entries: claim(1, "EU-PvE"), at: 2 });
  assert.deepEqual(store.getServerTally(), [{ server_id: 1, realm: "EU-PvE", n: 1 }]);
  await store.forgetInstall("a");
  assert.deepEqual(store.getServerTally(), []);
});

test("a counted table is answered again for an hour, then counted anew", async () => {
  const t = setup();
  let counts = 0;
  const listStore = { ...t.listStore, getServerTally: () => (counts++, t.listStore.getServerTally()) };
  const handler = createServersHandler({ listStore, now: () => t.clock.sec, saveSec: SERVERS_SAVE_SEC });
  const get = async () => (await handler(new Request(`${BASE}/v1/servers`))).json();
  for (const n of [1, 2, 3]) await t.send(n, claim(6939, "EU-PvE"));
  const first = await get();
  assert.deepEqual(first.servers, { 6939: "EU-PvE" });
  for (const n of [1, 2, 3]) await t.send(n, claim(6940, "EU-PvP"));
  t.clock.sec += SERVERS_SAVE_SEC - 1;
  assert.deepEqual(await get(), first);
  assert.equal(counts, 1);
  t.clock.sec += 1;
  assert.deepEqual((await get()).servers, { 6939: "EU-PvE", 6940: "EU-PvP" });
  assert.equal(counts, 2);
  assert.ok((await t.listStore.getDirtyLists()).every((d) => d.realm !== "__servers__"));
});

test("a table that cannot be saved or read back is still answered", async () => {
  const broken = async () => { throw new Error("no table"); };
  const listStore = { getList: broken, saveList: broken, getServerTally: async () => [{ server_id: 5, realm: "EU-PvE", n: 3 }] };
  const res = await createServersHandler({ listStore, now: () => 1765600000, saveSec: SERVERS_SAVE_SEC })(new Request(`${BASE}/v1/servers`));
  assert.equal(res.status, 200);
  assert.deepEqual((await res.json()).servers, { 5: "EU-PvE" });
});

test("the frequent questions use their indexes", () => {
  const db = sqliteD1().raw;
  const plan = (sql) => db.prepare(`EXPLAIN QUERY PLAN ${sql}`).all().map((r) => r.detail).join("; ");
  assert.match(plan("SELECT realm, faction, ver, made FROM lists WHERE realm IN ('a', 'b') AND dirty = 1"), /idx_lists_dirty/);
  assert.match(plan("SELECT live, dead, at FROM channel_reports WHERE realm = 'a' AND faction = 'H' AND at >= 1 ORDER BY at DESC LIMIT 5"), /idx_channel_reports_world_at/);
  assert.match(plan("SELECT 1 AS ok FROM names WHERE added_by = 'a' AND realm = 'a' AND faction = 'H' LIMIT 1"), /idx_names_added_world/);
  assert.match(plan("SELECT DISTINCT +realm AS realm, +faction AS faction FROM names WHERE confirmed_day < 5"), /idx_names_confirmed_day/);
});

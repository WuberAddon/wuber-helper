import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import { createHandler } from "../src/routes.js";
import { createFakeStore } from "../src/store-fake.js";
import { createD1Store } from "../src/store-d1.js";
import { createD1ListStore, createListHandler, createListRebuilder, runScheduled } from "../src/lists.js";
import { aggregateChannels, checkChannelEntry } from "../src/channels.js";

const ENV = { ADMIN_TOKEN: "secret-admin", INSTALL_SALT: "test-salt-16-chars-ok" };
const BASE = "https://helper.wuber.io";
const URL_EU_H = `${BASE}/v1/list/EU-PvE/H.json`;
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
  const list = createListHandler({ listStore });
  const post = (path, body) =>
    handler(new Request(`${BASE}${path}`, { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(body) }));
  // Every install lists one driver of its own first: a report counts only from an install with a name there.
  const send = (n, channels, extra = {}) =>
    post("/v1/send", {
      v: 1,
      install: id(n),
      chars: [{ name: `Driver ${"abcdefghij"[n % 10]}${"abcdefghij"[Math.floor(n / 10) % 10]}`, realm: "EU-PvE", faction: "H", role: "d" }],
      channels,
      ...extra,
    });
  const get = async () => (await list(new Request(URL_EU_H))).json();
  const cron = () => runScheduled({ store, listStore, now: () => clock.sec });
  return { db, clock, post, send, get, cron };
}

const report = (live, dead = [], extra = {}) => [{ realm: "EU-PvE", faction: "H", live, dead, ...extra }];

test("a list with no reports has no channels key", async () => {
  const t = setup();
  await t.send(1);
  assert.equal("channels" in (await t.get()), false);
});

test("the live name and a dead name said twice are published with the time", async () => {
  const t = setup();
  await t.send(1, report("WuberNet", ["wuberrideh"]));
  assert.deepEqual((await t.get()).channels, { live: "WuberNet", dead: [], made: t.clock.sec });
  t.clock.sec += 10;
  await t.send(2, report("WuberNet", ["WuberRideH"]));
  assert.deepEqual((await t.get()).channels, { live: "WuberNet", dead: ["wuberrideh"], made: t.clock.sec });
  assert.equal((await t.get()).v, 1);
});

test("the live name needs a majority of the reporters who name one", async () => {
  const rows = (...lives) => lives.map((live, i) => ({ live, dead: "", at: 100 + i }));
  assert.equal(aggregateChannels(rows("WuberNet", "WuberRideH")), null);
  assert.equal(aggregateChannels(rows("WuberNet", "wubernet", "WuberRideH")).live.toLowerCase(), "wubernet");
});

test("a name more reporters call live than dead is not published as dead", () => {
  const c = aggregateChannels([
    { live: "WuberNet", dead: "", at: 3 },
    { live: "WuberNet", dead: "", at: 2 },
    { live: "WuberNet", dead: "", at: 1 },
    { live: "", dead: "wubernet", at: 4 },
    { live: "", dead: "wubernet", at: 5 },
  ]);
  assert.deepEqual(c, { live: "WuberNet", dead: [], made: 3 });
});

test("one install counts once however often it sends", async () => {
  const t = setup();
  for (let i = 0; i < 3; i++) {
    t.clock.sec += 7200;
    await t.send(1, report("", ["wuberrideh"]));
  }
  assert.equal("channels" in (await t.get()), false);
});

test("an install with no listed name in that world is not counted", async () => {
  const t = setup();
  for (const n of [1, 2]) await t.post("/v1/send", { v: 1, install: id(n), channels: report("WuberEvil", ["wubernet"]) });
  await t.send(3);
  assert.equal("channels" in (await t.get()), false);
  assert.equal(t.db.raw.prepare("SELECT COUNT(*) AS n FROM channel_reports").get().n, 0);
});

test("only channel names get in: never character names or anything else", () => {
  const bad = ["Mia Farwalker", "Trade", "Wuber", "Wuber Net", 'Wuber"]=1', "Wuber" + "x".repeat(17), 5, null];
  for (const name of bad) assert.equal(checkChannelEntry({ realm: "EU-PvE", faction: "H", live: name, dead: [name] }), null, String(name));
  assert.deepEqual(checkChannelEntry({ realm: "EU-PvE", faction: "H", live: "WuberNet", dead: ["WuberRideH", "wuberrideh", "Trade"] }), {
    realm: "EU-PvE",
    faction: "H",
    live: "WuberNet",
    dead: ["wuberrideh"],
  });
  assert.equal(checkChannelEntry({ realm: "XX", faction: "H", live: "WuberNet" }), null);
});

test("at most 12 dead names are kept and published", () => {
  const dead = Array.from({ length: 30 }, (_, i) => `wubertest${i}`);
  assert.equal(checkChannelEntry({ realm: "EU-PvE", faction: "H", dead }).dead.length, 12);
  const rows = [dead.slice(0, 12), dead.slice(12, 24), dead.slice(0, 12), dead.slice(12, 24)].map((d, i) => ({ live: "", dead: d.join(","), at: i }));
  assert.equal(aggregateChannels(rows).dead.length, 12);
});

test("reports older than 6 hours leave the list at the next cron run", async () => {
  const t = setup();
  await t.send(1, report("WuberNet"));
  assert.ok((await t.get()).channels);
  t.clock.sec += 6 * 3600 + 60;
  await t.cron();
  assert.equal("channels" in (await t.get()), false);
});

test("reports are deleted after 7 days, and at once by forget", async () => {
  const t = setup();
  const count = () => t.db.raw.prepare("SELECT COUNT(*) AS n FROM channel_reports").get().n;
  await t.send(1, report("WuberNet"));
  await t.send(2, report("WuberNet"));
  await t.post("/v1/forget", { v: 1, install: id(2) });
  assert.equal(count(), 1);
  t.clock.sec += 7 * 86400 + 60;
  await t.cron();
  assert.equal(count(), 0);
});

test("nothing about the reporter is kept but the scrambled install number", () => {
  const db = sqliteD1();
  const cols = db.raw.prepare("SELECT name FROM pragma_table_info('channel_reports')").all().map((r) => r.name);
  assert.deepEqual(cols, ["realm", "faction", "hash", "at", "live", "dead"]);
});

test("lists and sends still work before the new table exists", async () => {
  const t = setup();
  t.db.raw.exec("DROP TABLE channel_reports");
  assert.equal((await t.send(1, report("WuberNet"))).status, 200);
  assert.equal((await t.get()).names.length, 1);
  assert.equal((await t.post("/v1/forget", { v: 1, install: id(1) })).status, 200);
  await t.cron();
});

test("the fake store takes a send with channels too", async () => {
  const handler = createHandler({ store: createFakeStore(), env: ENV });
  const res = await handler(
    new Request(`${BASE}/v1/send`, { method: "POST", body: JSON.stringify({ v: 1, install: id(1), channels: report("WuberNet") }) }),
  );
  assert.equal(res.status, 200);
});

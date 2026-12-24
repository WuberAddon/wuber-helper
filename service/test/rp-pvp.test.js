// The RP-PvP realm types (EU-RPPvP, US-RPPvP) through every route, on the real schema in an in-memory SQLite.
import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import worker from "../src/index.js";
import { FACTIONS, REALMS } from "../src/check.js";
import { createD1ListStore, createListHandler, rebuildDirtyLists } from "../src/lists.js";
import { createHandler } from "../src/routes.js";
import { createD1Store } from "../src/store-d1.js";

const ADMIN_TOKEN = "test-admin-token-24-chars-ok";
const INSTALL_SALT = "test-salt-16-chars-ok";
const BASE = "https://helper.wuber.io";
const A = "a".repeat(32);
const B = "b".repeat(32);
const C = "c".repeat(32);
const TYPES = ["EU-RPPvP", "US-RPPvP"];
const FROM_SITE = { origin: "https://wuber.io", "sec-fetch-site": "same-site" };

function sqliteD1() {
  const sqlite = new DatabaseSync(":memory:");
  sqlite.exec(readFileSync(new URL("../schema.sql", import.meta.url), "utf8"));
  const statement = (sql, args = []) => ({
    sql,
    bind: (...a) => statement(sql, a),
    first: async () => sqlite.prepare(sql).get(...args) ?? null,
    all: async () => ({ results: sqlite.prepare(sql).all(...args) }),
    run: async () => ({ success: true, meta: { changes: Number(sqlite.prepare(sql).run(...args).changes) } }),
  });
  return {
    sqlite,
    prepare: (sql) => statement(sql),
    async batch(stmts) {
      const out = [];
      for (const s of stmts) out.push(/^\s*select/i.test(s.sql) ? await s.all() : await s.run());
      return out;
    },
  };
}

/** The whole Worker, as deployed, over a fresh database. */
function setup() {
  const db = sqliteD1();
  const env = { DB: db, ADMIN_TOKEN, INSTALL_SALT };
  let ip = 0;
  const post = async (path, body, headers = {}) => {
    ip += 1;
    const res = await worker.fetch(
      new Request(`${BASE}${path}`, {
        method: "POST",
        headers: { "content-type": "application/json", "cf-connecting-ip": `198.51.100.${ip}`, ...headers },
        body: JSON.stringify(body),
      }),
      env,
    );
    return { status: res.status, body: await res.json() };
  };
  const send = (install, body) => post("/v1/send", { v: 1, install, ...body });
  /** The list as its next build says (the Worker spaces rebuilds of one list by 5 seconds). */
  const list = async (realm, faction) => {
    await rebuildDirtyLists({ listStore: createD1ListStore(db), nowSec: Math.floor(Date.now() / 1000), maxPerRun: 20 });
    const res = await worker.fetch(new Request(`${BASE}/v1/list/${realm}/${faction}.json`), env);
    assert.equal(res.status, 200);
    return res.json();
  };
  const names = async (realm, faction) => (await list(realm, faction)).names.map((n) => n[0]);
  return { db, env, post, send, list, names };
}

const mia = (realm, faction = "H", role = "d") => ({ name: "Mia Farwalker", realm, faction, role });

for (const realm of TYPES) {
  test(`${realm}: a sent character is on that list straight after the send, and on no other`, async () => {
    const t = setup();
    assert.deepEqual(await t.send(A, { chars: [mia(realm)] }), { status: 200, body: { ok: true } });
    const res = await worker.fetch(new Request(`${BASE}/v1/list/${realm}/H.json`), t.env);
    const body = await res.json();
    assert.equal(res.headers.get("access-control-allow-origin"), "*");
    assert.equal(body.realm, realm);
    assert.equal(body.faction, "H");
    assert.deepEqual(body.names, [["Mia Farwalker", "d", 0, 0]]);
    for (const other of REALMS) {
      for (const faction of FACTIONS) {
        if (other !== realm || faction !== "H") assert.deepEqual(await t.names(other, faction), [], `${other}/${faction}`);
      }
    }
  });

  test(`${realm}: sightings, channel news and server numbers are taken`, async () => {
    const t = setup();
    const at = Math.floor(Date.now() / 1000) - 60;
    for (const [i, install] of [A, B, C].entries()) {
      const res = await t.send(install, {
        chars: [i === 0 ? mia(realm) : { ...mia(realm, "H", "r"), name: `Rider ${"XYZ"[i]}ane` }],
        seen: i === 0 ? [] : [{ name: "Mia Farwalker", realm, faction: "H", at, place: 0 }],
        channels: [{ realm, faction: "H", live: "WuberNet", dead: [] }],
        servers: [{ id: 7300, realm }],
      });
      assert.deepEqual(res, { status: 200, body: { ok: true } });
    }
    const body = await t.list(realm, "H");
    assert.deepEqual(body.names[0], ["Mia Farwalker", "d", at, 0]);
    assert.equal(body.channels.live, "WuberNet");
    const servers = await (await worker.fetch(new Request(`${BASE}/v1/servers`), t.env)).json();
    assert.deepEqual(servers.servers, { 7300: realm });
  });

  test(`${realm}: every way off the list works`, async () => {
    const t = setup();
    await t.send(A, { chars: [mia(realm)] });
    await t.send(A, { off: [{ name: "Mia Farwalker", realm, faction: "H" }] });
    assert.deepEqual(await t.names(realm, "H"), [], "unticked");

    await t.send(A, { chars: [mia(realm)] });
    assert.deepEqual(await t.names(realm, "H"), ["Mia Farwalker"]);
    const site = await t.post("/v1/takeoff", { name: "Mia Farwalker", realm }, FROM_SITE);
    assert.deepEqual(site, { status: 200, body: { ok: true, removed: true } });
    assert.deepEqual(await t.names(realm, "H"), [], "Take me off");

    await t.send(A, { chars: [mia(realm)] });
    assert.deepEqual(await t.names(realm, "H"), ["Mia Farwalker"]);
    await t.post("/v1/forget", { v: 1, install: A });
    assert.deepEqual(await t.names(realm, "H"), [], "Take all my names off");

    await t.post("/v1/strike", { name: "Mia Farwalker", realm, undo: false }, { authorization: `Bearer ${ADMIN_TOKEN}` });
    await t.send(A, { chars: [mia(realm)] });
    assert.deepEqual(await t.names(realm, "H"), [], "struck");
  });
}

test("RP, PvP and RP-PvP are three realm types: a name on one is not held, moved or taken off on the others", async () => {
  const t = setup();
  await t.send(A, { chars: [mia("EU-RP")] });
  assert.deepEqual((await t.send(B, { chars: [mia("EU-RPPvP")] })).body, { ok: true });
  assert.deepEqual((await t.send(C, { chars: [mia("EU-PvP")] })).body, { ok: true });
  await t.post("/v1/takeoff", { name: "Mia Farwalker", realm: "EU-RPPvP" }, FROM_SITE);
  assert.deepEqual(await t.names("EU-RPPvP", "H"), []);
  assert.deepEqual(await t.names("EU-RP", "H"), ["Mia Farwalker"]);
  assert.deepEqual(await t.names("EU-PvP", "H"), ["Mia Farwalker"]);
});

test("a character moved from another realm type to RP-PvP leaves the old list and is on the new one after one send", async () => {
  const t = setup();
  await t.send(A, { chars: [mia("EU-RP")] });
  const moved = await t.send(A, { chars: [mia("EU-RPPvP")], off: [{ name: "Mia Farwalker", realm: "EU-RP", faction: "H" }] });
  assert.deepEqual(moved, { status: 200, body: { ok: true } });
  assert.deepEqual(await t.names("EU-RP", "H"), []);
  assert.deepEqual(await t.names("EU-RPPvP", "H"), ["Mia Farwalker"]);
});

test("the limits count RP-PvP names like any other: 50 characters for one install over all realm types", async () => {
  const t = setup();
  const letters = "abcdefghijklmnopqrstuvwxyz";
  const chars = Array.from({ length: 50 }, (_, i) => ({
    name: `Name${letters[i % 26]}${letters[Math.floor(i / 26)]} Walker`,
    realm: i % 2 ? "EU-RPPvP" : "EU-RP",
    faction: "H",
    role: "r",
  }));
  assert.deepEqual((await t.send(A, { chars })).body, { ok: true });
  assert.deepEqual((await t.send(A, { chars: [mia("EU-RPPvP")] })).body, {
    ok: true,
    refused: [{ name: "Mia Farwalker", realm: "EU-RPPvP", faction: "H", why: "too_many" }],
  });
  assert.equal(t.db.sqlite.prepare("SELECT COUNT(*) AS n FROM names").get().n, 50);
});

test("a database from before RP-PvP needs no change: its lists stay byte for byte, the new ones start empty", async () => {
  const t = setup();
  const kept = '{"v":1,"made":1765093320,"realm":"EU-RP","faction":"H","names":[["Rita Roleplay","r",0,0]]}';
  t.db.sqlite.prepare("INSERT INTO lists (realm, faction, body, made, dirty, ver) VALUES ('EU-RP', 'H', ?, 1765093320, 0, 3)").run(kept);
  const oldList = async () => (await worker.fetch(new Request(`${BASE}/v1/list/EU-RP/H.json`), t.env)).text();
  assert.equal(await oldList(), kept);
  assert.deepEqual(await t.list("EU-RPPvP", "H"), { v: 1, made: 0, realm: "EU-RPPvP", faction: "H", names: [] });
  await t.send(A, { chars: [mia("EU-RPPvP")] });
  assert.equal(await oldList(), kept);
  assert.deepEqual(await t.names("EU-RPPvP", "H"), ["Mia Farwalker"]);
});

test("with all 20 lists waiting, one timer run builds 16 and the next one the rest", async () => {
  const db = sqliteD1();
  const store = createD1Store(db);
  const listStore = createD1ListStore(db);
  for (const realm of REALMS) {
    for (const faction of FACTIONS) {
      await store.upsertName({ realm, faction, key: "mia farwalker", name: "Mia Farwalker", role: "d", confirmedDay: 20400, addedBy: "h1" });
    }
  }
  assert.equal((await listStore.getDirtyLists()).length, 20);
  assert.equal((await rebuildDirtyLists({ listStore, nowSec: 1 })).length, 16);
  assert.equal((await rebuildDirtyLists({ listStore, nowSec: 2 })).length, 4);
  assert.equal((await listStore.getDirtyLists()).length, 0);
});

test("a Helper that knows only the eight older types is answered as before", async () => {
  const older = REALMS.filter((r) => !TYPES.includes(r));
  assert.deepEqual(older, ["EU-PvE", "EU-PvP", "EU-RP", "EU-HC", "US-PvE", "US-PvP", "US-RP", "US-HC"]);
  const db = sqliteD1();
  const handler = createHandler({ store: createD1Store(db), env: { ADMIN_TOKEN, INSTALL_SALT } });
  const res = await handler(
    new Request(`${BASE}/v1/send`, {
      method: "POST",
      headers: { "content-type": "application/json", "x-wuber-helper": "1.1.6" },
      body: JSON.stringify({ v: 1, install: A, chars: older.map((realm) => mia(realm)), off: [], seen: [] }),
    }),
  );
  assert.equal(res.status, 200);
  assert.deepEqual(await res.json(), { ok: true });
  await rebuildDirtyLists({ listStore: createD1ListStore(db), nowSec: 1765093320 });
  const list = createListHandler({ listStore: createD1ListStore(db) });
  for (const realm of older) {
    const text = await (await list(new Request(`${BASE}/v1/list/${realm}/H.json`))).text();
    assert.equal(text, `{"v":1,"made":1765093320,"realm":"${realm}","faction":"H","names":[["Mia Farwalker","d",0,0]]}`);
  }
});

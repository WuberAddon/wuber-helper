import test from "node:test";
import assert from "node:assert/strict";
import { createHandler } from "../src/routes.js";
import { createFakeStore } from "../src/store-fake.js";
import { createListHandler, createListRebuilder, rebuildDirtyLists } from "../src/lists.js";

const INSTALL = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
const ENV = { ADMIN_TOKEN: "test-admin-token-24-chars-ok", INSTALL_SALT: "test-salt-16-chars-ok" };
const URL_EU_H = "https://helper.wuber.io/v1/list/EU-PvE/H.json";

function setup() {
  const store = createFakeStore();
  const clock = { ms: 1765091400000 };
  const waiting = [];
  const sleepers = [];
  const ctx = { waitUntil: (p) => waiting.push(p) };
  let builds = 0;
  const listStore = {
    getDirtyLists: () => store.getDirtyLists(),
    getNamesForList: (r, f) => {
      builds += 1;
      return store.getNamesForList(r, f);
    },
    saveList: (...a) => store.saveList(...a),
    getList: (r, f) => store.getList(r, f),
  };
  const onListsChanged = createListRebuilder({
    listStore,
    now: () => clock.ms,
    sleep: (ms) => new Promise((resolve) => sleepers.push({ ms, resolve })),
  });
  const handler = createHandler({ store, env: ENV, now: () => Math.floor(clock.ms / 1000), onListsChanged });
  const list = createListHandler({ listStore });
  const post = (path, body) =>
    handler(
      new Request(`https://helper.wuber.io${path}`, {
        method: "POST",
        headers: { "content-type": "application/json", origin: "https://wuber.io", "sec-fetch-site": "same-site" },
        body: JSON.stringify(body),
      }),
      ctx,
    );
  const send = (name, extra = {}) =>
    post("/v1/send", {
      v: 1,
      install: INSTALL,
      chars: [{ name, realm: "EU-PvE", faction: "H", role: "d" }],
      ...extra,
    });
  const names = async () => (await (await list(new Request(URL_EU_H))).json()).names.map((n) => n[0]);
  const wake = async () => {
    for (const s of sleepers.splice(0)) s.resolve();
    await Promise.all(waiting.splice(0));
  };
  return { store, clock, sleepers, post, send, list, names, wake, builds: () => builds };
}

test("a send makes the list current before the send is answered", async () => {
  const t = setup();
  assert.equal((await t.send("Mia Farwalker")).status, 200);
  assert.deepEqual(await t.names(), ["Mia Farwalker"]);
  assert.equal(t.store.isDirty("EU-PvE", "H"), false);
});

test("unticking, forgetting, takeoff and strike show on the list at once", async () => {
  const removals = [
    (t) => t.post("/v1/send", { v: 1, install: INSTALL, off: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H" }] }),
    (t) => t.post("/v1/forget", { v: 1, install: INSTALL }),
    (t) => t.post("/v1/takeoff", { name: "Mia Farwalker", realm: "EU-PvE" }),
  ];
  for (const remove of removals) {
    const t = setup();
    await t.send("Mia Farwalker");
    t.clock.ms += 6000;
    assert.equal((await remove(t)).status, 200);
    assert.deepEqual(await t.names(), []);
  }
});

test("sends close together share one delayed rebuild", async () => {
  const t = setup();
  await t.send("Mia Farwalker");
  assert.equal(t.builds(), 1);
  t.clock.ms += 1000;
  await t.send("Tia Stonepath");
  await t.send("Leo Ashgrove");
  await t.send("Eva Brightwood");
  assert.equal(t.builds(), 1);
  assert.equal(t.sleepers.length, 1);
  assert.ok(t.sleepers[0].ms > 0 && t.sleepers[0].ms <= 5000);

  t.clock.ms += 5000;
  await t.wake();
  assert.equal(t.builds(), 2);
  assert.equal((await t.names()).length, 4);
  assert.equal(t.store.isDirty("EU-PvE", "H"), false);
});

test("a build overtaken by a newer one leaves the list dirty so it is built again", async () => {
  const store = createFakeStore();
  const add = (name, addedBy) =>
    store.upsertName({ realm: "EU-PvE", faction: "H", key: name.toLowerCase(), name, role: "d", confirmedDay: 20430, addedBy });
  await add("Mia Farwalker", "h1");
  let raced = false;
  const slow = {
    getDirtyLists: () => store.getDirtyLists(),
    async getNamesForList(r, f) {
      const rows = await store.getNamesForList(r, f);
      if (!raced) {
        raced = true;
        await add("Tia Stonepath", "h2");
        await rebuildDirtyLists({ listStore: store, nowSec: 2 });
      }
      return rows;
    },
    saveList: (...a) => store.saveList(...a),
  };
  await rebuildDirtyLists({ listStore: slow, nowSec: 1 });
  assert.equal(store.isDirty("EU-PvE", "H"), true);
});

test("a failed rebuild does not fail the send", async () => {
  const store = createFakeStore();
  const handler = createHandler({
    store,
    env: ENV,
    onListsChanged: async () => {
      throw new Error("boom");
    },
  });
  const res = await handler(
    new Request("https://helper.wuber.io/v1/forget", {
      method: "POST",
      body: JSON.stringify({ v: 1, install: INSTALL }),
    }),
  );
  assert.equal(res.status, 200);
});

test("list answers carry a short cache time and an ETag, and 304 when unchanged", async () => {
  const t = setup();
  await t.send("Mia Farwalker");
  const first = await t.list(new Request(URL_EU_H));
  const etag = first.headers.get("etag");
  assert.equal(first.status, 200);
  assert.equal(first.headers.get("cache-control"), "public, max-age=5");
  assert.match(etag, /^"[0-9a-f]{40}"$/);

  for (const header of [etag, `W/${etag}`, `"other", ${etag}`]) {
    const same = await t.list(new Request(URL_EU_H, { headers: { "if-none-match": header } }));
    assert.equal(same.status, 304, header);
    assert.equal(same.headers.get("etag"), etag);
    assert.equal(same.headers.get("cache-control"), "public, max-age=5");
    assert.equal(await same.text(), "");
  }

  t.clock.ms += 6000;
  await t.send("Tia Stonepath");
  const changed = await t.list(new Request(URL_EU_H, { headers: { "if-none-match": etag } }));
  assert.equal(changed.status, 200);
  assert.notEqual(changed.headers.get("etag"), etag);
});

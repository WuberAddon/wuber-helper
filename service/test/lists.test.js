import test from "node:test";
import assert from "node:assert/strict";
import worker from "../src/index.js";
import { REALMS, FACTIONS } from "../src/check.js";
import { createFakeStore } from "../src/store-fake.js";
import {
  MAX_LIST_ENTRIES,
  buildAllLists,
  buildListPayload,
  createD1ListStore,
  createListHandler,
  rebuildDirtyLists,
  runScheduled,
} from "../src/lists.js";

function createFakeListStore(store) {
  const lists = new Map();
  const rebuilt = [];
  const pk = (r, f) => `${r}\0${f}`;

  return {
    lists,
    rebuilt,
    setDirty(realm, faction, dirty = 1) {
      const k = pk(realm, faction);
      const cur = lists.get(k) || {
        realm,
        faction,
        body: buildListPayload(realm, faction, [], 0),
        made: 0,
        dirty,
      };
      cur.dirty = dirty;
      lists.set(k, cur);
    },
    async getDirtyLists() {
      const out = [];
      for (const r of REALMS) {
        for (const f of FACTIONS) {
          const cur = lists.get(pk(r, f));
          if (cur && cur.dirty === 1) {
            out.push({ realm: r, faction: f });
          } else if (typeof store.isDirty === "function" && store.isDirty(r, f)) {
            out.push({ realm: r, faction: f });
          }
        }
      }
      return out;
    },
    async getNamesForList(realm, faction) {
      const out = [];
      for (const w of store.writes) {
        // Not used directly; read from store's internal map via getName-compatible scan if needed.
      }
      return out;
    },
    async saveList(realm, faction, body, made) {
      lists.set(pk(realm, faction), { realm, faction, body, made, dirty: 0 });
      if (typeof store.clearDirty === "function") store.clearDirty(realm, faction);
      rebuilt.push({ realm, faction, made });
    },
    async getList(realm, faction) {
      const cur = lists.get(pk(realm, faction));
      return cur ? { body: cur.body, made: cur.made } : null;
    },
  };
}

function createInMemoryNameBacking() {
  const rows = new Map();
  const lists = new Map();
  const pk = (r, f) => `${r}\0${f}`;
  const nk = (r, f, k) => `${r}\0${f}\0${k}`;

  return {
    rows,
    lists,
    seed(realm, faction, name, role, lastOpen, place, confirmedDay, addedBy = "h1") {
      const key = name.toLowerCase();
      rows.set(nk(realm, faction, key), {
        realm,
        faction,
        key,
        name,
        role,
        last_open: lastOpen,
        place,
        confirmed_day: confirmedDay,
        added_by: addedBy,
      });
      const cur = lists.get(pk(realm, faction)) || { realm, faction, body: "", made: 0, dirty: 1 };
      cur.dirty = 1;
      lists.set(pk(realm, faction), cur);
    },
    setClean(realm, faction, body, made) {
      lists.set(pk(realm, faction), { realm, faction, body, made, dirty: 0 });
    },
    store: {
      async dropOlderThan(cutoffDay) {
        for (const [k, row] of rows.entries()) {
          if (row.confirmed_day < cutoffDay) {
            rows.delete(k);
            const lk = pk(row.realm, row.faction);
            const cur = lists.get(lk) || { realm: row.realm, faction: row.faction, body: "", made: 0, dirty: 1 };
            cur.dirty = 1;
            lists.set(lk, cur);
          }
        }
      },
    },
    listStore: {
      async getDirtyLists() {
        const out = [];
        for (const cur of lists.values()) {
          if (cur.dirty === 1) out.push({ realm: cur.realm, faction: cur.faction, ver: cur.ver || 0 });
        }
        return out;
      },
      async getNamesForList(realm, faction) {
        const out = [];
        for (const row of rows.values()) {
          if (row.realm === realm && row.faction === faction) out.push(row);
        }
        return out;
      },
      async saveList(realm, faction, body, made, expectedVer) {
        const cur = lists.get(pk(realm, faction));
        const stillSameVer = !cur || expectedVer === undefined || (cur.ver || 0) === expectedVer;
        lists.set(pk(realm, faction), {
          realm,
          faction,
          body,
          made,
          dirty: stillSameVer ? 0 : cur.dirty,
          ver: cur?.ver || 0,
        });
      },
      async getList(realm, faction) {
        const cur = lists.get(pk(realm, faction));
        return cur ? { body: cur.body, made: cur.made } : null;
      },
    },
  };
}

test("buildListPayload orders drivers newest first, then clickers, then riders", () => {
  const rows = [
    { name: "Bob Rider", role: "r", last_open: 9999, place: 0 },
    { name: "Cara Clicker", role: "c", last_open: 5000, place: 0 },
    { name: "Dan OldDriver", role: "d", last_open: 100, place: 2 },
    { name: "Ada NewDriver", role: "d", last_open: 2000, place: 3 },
    { name: "Eve NeverHeard", role: "d", last_open: 0, place: 0 },
  ];

  const json = buildListPayload("EU-PvE", "H", rows, 1765093320);
  const parsed = JSON.parse(json);

  assert.deepEqual(parsed, {
    v: 1,
    made: 1765093320,
    realm: "EU-PvE",
    faction: "H",
    names: [
      ["Ada NewDriver", "d", 2000, 3],
      ["Dan OldDriver", "d", 100, 2],
      ["Eve NeverHeard", "d", 0, 0],
      ["Cara Clicker", "c", 5000, 0],
      ["Bob Rider", "r", 9999, 0],
    ],
  });
});

test("buildListPayload caps output at 2,000 entries keeping highest priority", () => {
  const rows = [];
  for (let i = 0; i < 2050; i++) {
    rows.push({
      name: `Rider ${String.fromCharCode(65 + (i % 26))}${String.fromCharCode(65 + Math.floor(i / 26) % 26)}`,
      role: "r",
      last_open: 0,
      place: 0,
    });
  }
  for (let i = 0; i < 50; i++) {
    rows.push({
      name: `Driver ${String.fromCharCode(65 + (i % 26))}${String.fromCharCode(65 + Math.floor(i / 26) % 26)}`,
      role: "d",
      last_open: 1000 + i,
      place: 1,
    });
  }

  const parsed = JSON.parse(buildListPayload("US-PvP", "A", rows, 1765093320));
  assert.equal(parsed.names.length, MAX_LIST_ENTRIES);
  assert.equal(parsed.names[0][1], "d");
  assert.equal(parsed.names[0][2], 1049);
  assert.equal(parsed.names[49][1], "d");
  assert.equal(parsed.names[50][1], "r");
});

test("rebuildDirtyLists only rebuilds dirty lists and clears dirty flag", async () => {
  const backing = createInMemoryNameBacking();
  backing.seed("EU-PvE", "H", "Mia Farwalker", "d", 1765091400, 3, 20430);
  backing.seed("US-PvE", "A", "Dan Oakhollow", "r", 0, 0, 20430);
  backing.setClean("US-PvE", "A", '{"v":1,"made":100,"realm":"US-PvE","faction":"A","names":[]}', 100);

  const rebuilt = await rebuildDirtyLists({
    listStore: backing.listStore,
    nowSec: 1765093320,
  });

  assert.deepEqual(rebuilt, [{ realm: "EU-PvE", faction: "H" }]);
  assert.equal((await backing.listStore.getDirtyLists()).length, 0);

  const euList = JSON.parse((await backing.listStore.getList("EU-PvE", "H")).body);
  assert.equal(euList.made, 1765093320);
  assert.deepEqual(euList.names, [["Mia Farwalker", "d", 1765091400, 3]]);

  const usList = await backing.listStore.getList("US-PvE", "A");
  assert.equal(usList.made, 100);
});

test("runScheduled drops names confirmed 31 days ago, keeps 29 days ago, and rebuilds dirty lists", async () => {
  const backing = createInMemoryNameBacking();
  const today = 20430;
  const nowSec = today * 86400 + 600;

  backing.seed("EU-PvE", "H", "Old Driver", "d", 1000, 1, today - 31);
  backing.seed("EU-PvE", "H", "Fresh Driver", "d", 2000, 2, today - 29);
  backing.setClean("EU-PvE", "H", '{"v":1,"made":10,"realm":"EU-PvE","faction":"H","names":[]}', 10);

  await runScheduled({
    store: backing.store,
    listStore: backing.listStore,
    now: () => nowSec,
  });

  assert.equal((await backing.listStore.getDirtyLists()).length, 0);
  const saved = JSON.parse((await backing.listStore.getList("EU-PvE", "H")).body);
  assert.deepEqual(saved.names, [["Fresh Driver", "d", 2000, 2]]);
});

test("buildAllLists builds all 20 lists from 5,000 fake names in under 50 ms (median of 5)", () => {
  const rowsByKey = new Map();
  for (const r of REALMS) {
    for (const f of FACTIONS) {
      rowsByKey.set(`${r}\0${f}`, []);
    }
  }
  const roles = ["d", "c", "r"];
  for (let i = 0; i < 5000; i++) {
    const r = REALMS[i % REALMS.length];
    const f = FACTIONS[Math.floor(i / REALMS.length) % FACTIONS.length];
    rowsByKey.get(`${r}\0${f}`).push({
      name: `Player Name${String.fromCharCode(65 + (i % 26))}`,
      role: roles[i % 3],
      last_open: i % 3 === 0 ? 1765090000 + i : 0,
      place: i % 5,
    });
  }

  // Warm up JIT once, then measure 5 runs and take the median to avoid shared-runner jitter
  buildAllLists(rowsByKey, 1765093320);
  const samples = [];
  let built;
  for (let i = 0; i < 5; i++) {
    const t0 = performance.now();
    built = buildAllLists(rowsByKey, 1765093320);
    samples.push(performance.now() - t0);
  }
  samples.sort((a, b) => a - b);
  const medianMs = samples[2];

  assert.equal(built.size, 20);
  assert.ok(
    medianMs < 50,
    `buildAllLists median ${medianMs.toFixed(2)} ms (samples: ${samples.map((s) => s.toFixed(2)).join(", ")}; budget < 50 ms)`,
  );
});

test("GET /v1/list replies let any web page read them (the wuber.io growing card)", async () => {
  const backing = createInMemoryNameBacking();
  const body = buildListPayload("EU-PvE", "H", [{ name: "Mia Farwalker", role: "d", last_open: 1765091400, place: 3 }], 1765093320);
  backing.setClean("EU-PvE", "H", body, 1765093320);
  const handler = createListHandler({ listStore: backing.listStore });

  const hit = await handler(new Request("https://helper.wuber.io/v1/list/EU-PvE/H.json", { headers: { origin: "https://wuber.io" } }));
  assert.equal(hit.status, 200);
  assert.equal(hit.headers.get("access-control-allow-origin"), "*");

  const etag = hit.headers.get("etag");
  const same = await handler(new Request("https://helper.wuber.io/v1/list/EU-PvE/H.json", { headers: { "if-none-match": etag } }));
  assert.equal(same.status, 304);
  assert.equal(same.headers.get("access-control-allow-origin"), "*");

  const empty = await handler(new Request("https://helper.wuber.io/v1/list/US-HC/A.json"));
  assert.equal(empty.headers.get("access-control-allow-origin"), "*");

  const missing = await handler(new Request("https://helper.wuber.io/v1/list/Mars/H.json"));
  assert.equal(missing.status, 404);
  assert.equal(missing.headers.get("access-control-allow-origin"), "*");
});

test("GET /v1/list/<realm>/<faction>.json serves cached JSON or empty list for all 20 pairs, and 404s unknown", async () => {
  const backing = createInMemoryNameBacking();
  const body = buildListPayload("EU-PvE", "H", [{ name: "Mia Farwalker", role: "d", last_open: 1765091400, place: 3 }], 1765093320);
  backing.setClean("EU-PvE", "H", body, 1765093320);

  const handler = createListHandler({ listStore: backing.listStore });

  const hit = await handler(new Request("https://helper.wuber.io/v1/list/EU-PvE/H.json"));
  assert.equal(hit.status, 200);
  assert.equal(hit.headers.get("content-type"), "application/json");
  assert.equal(hit.headers.get("cache-control"), "public, max-age=5");
  assert.equal(await hit.text(), body);

  for (const realm of REALMS) {
    for (const faction of FACTIONS) {
      if (realm === "EU-PvE" && faction === "H") continue;
      const empty = await handler(new Request(`https://helper.wuber.io/v1/list/${realm}/${faction}.json`));
      assert.equal(empty.status, 200, `expected 200 for ${realm}/${faction}`);
      assert.equal(empty.headers.get("cache-control"), "public, max-age=5");
      assert.deepEqual(await empty.json(), { v: 1, made: 0, realm, faction, names: [] });
    }
  }

  for (const badUrl of [
    "https://helper.wuber.io/v1/list/EU-RP-PvP/H.json",
    "https://helper.wuber.io/v1/list/EU-RPPVP/H.json",
    "https://helper.wuber.io/v1/list/EU-PvE/X.json",
    "https://helper.wuber.io/v1/list/Mars/H.json",
    "https://helper.wuber.io/v1/list/EU-PvE/N.json",
    "https://helper.wuber.io/v1/list/EU-PvE/H",
    "https://helper.wuber.io/v1/other",
  ]) {
    const res = await handler(new Request(badUrl));
    assert.equal(res.status, 404, `expected 404 for ${badUrl}`);
  }

  const postRes = await handler(new Request("https://helper.wuber.io/v1/list/EU-PvE/H.json", { method: "POST" }));
  assert.equal(postRes.status, 404);
});

test("D1 list store queries every table by primary key or index", async () => {
  const queries = [];
  const db = {
    prepare(sql) {
      return {
        bind(...args) {
          queries.push({ sql, args });
          return {
            async first() {
              return null;
            },
            async all() {
              return { results: [] };
            },
            async run() {
              return { success: true, meta: { changes: 1 } };
            },
          };
        },
      };
    },
  };

  const listStore = createD1ListStore(db);
  await listStore.getDirtyLists();
  await listStore.getNamesForList("EU-PvE", "H");
  await listStore.saveList("EU-PvE", "H", "{}", 1765093320, 1);
  await listStore.getList("EU-PvE", "H");

  assert.equal(queries.length, 4);
  const saveSql = queries[2].sql.replace(/\s+/g, " ").trim().toLowerCase();
  assert.ok(saveSql.includes("lists.ver = ?"), `saveList missing ver check: ${queries[2].sql}`);
  for (const { sql } of queries) {
    const s = sql.replace(/\s+/g, " ").trim().toLowerCase();
    if (s.includes("from names")) {
      assert.ok(s.includes("where realm = ? and faction = ?"), `names query missing PK prefix: ${sql}`);
    }
    if (s.includes("from lists")) {
      const ok = s.includes("where realm = ? and faction = ?") || s.includes("where realm in (");
      assert.ok(ok, `lists query missing PK WHERE: ${sql}`);
    }
  }
});

test("worker fetch and scheduled wire GET /v1/list, POST writes, and cron drop+rebuild", async (t) => {
  t.mock.method(console, "error", () => {});
  t.mock.method(globalThis, "fetch", async () => new Response("", { status: 500 })); // the download count
  const queries = [];
  const db = {
    prepare(sql) {
      return {
        bind(...args) {
          queries.push({ sql, args });
          return {
            async first() {
              if (sql.includes("FROM lists WHERE realm = ?")) {
                return { body: '{"v":1,"made":5,"realm":"EU-PvE","faction":"H","names":[]}', made: 5 };
              }
              return null;
            },
            async all() {
              return { results: [] };
            },
            async run() {
              return { success: true, meta: { changes: 0 } };
            },
          };
        },
      };
    },
  };

  const env = { DB: db, INSTALL_SALT: "0123456789abcdef" };

  const getRes = await worker.fetch(new Request("https://helper.wuber.io/v1/list/EU-PvE/H.json"), env);
  assert.equal(getRes.status, 200);
  assert.equal(getRes.headers.get("cache-control"), "public, max-age=5");

  const badGet = await worker.fetch(new Request("https://helper.wuber.io/v1/list/EU-RP-PvP/H.json"), env);
  assert.equal(badGet.status, 404);

  const badPost = await worker.fetch(
    new Request("https://helper.wuber.io/v1/forget", { method: "POST", body: "{}" }),
    env,
  );
  assert.equal(badPost.status, 400);

  await worker.scheduled({}, env);
  assert.ok(queries.some((q) => q.sql.includes("DELETE FROM names WHERE confirmed_day < ?")));
  assert.ok(queries.some((q) => q.sql.includes("FROM lists WHERE realm IN")));
});

test("rebuildDirtyLists leaves list dirty if modified mid-build, and clears dirty without race", async () => {
  const store = createFakeStore();
  await store.upsertName({
    realm: "EU-PvE", faction: "H", key: "mia farwalker", name: "Mia Farwalker",
    role: "d", confirmedDay: 20430, addedBy: "h1",
  });

  // With race: getNamesForList triggers a new write while the build is in flight
  let raceInjected = false;
  const racingListStore = {
    getDirtyLists: () => store.getDirtyLists(),
    async getNamesForList(realm, faction) {
      const rows = await store.getNamesForList(realm, faction);
      if (!raceInjected) {
        raceInjected = true;
        await store.upsertName({
          realm: "EU-PvE", faction: "H", key: "tia stonepath", name: "Tia Stonepath",
          role: "d", confirmedDay: 20430, addedBy: "h2",
        });
      }
      return rows;
    },
    saveList: (realm, faction, body, made, expectedVer) => store.saveList(realm, faction, body, made, expectedVer),
    getList: (realm, faction) => store.getList(realm, faction),
  };

  await rebuildDirtyLists({ listStore: racingListStore, nowSec: 1765093320 });
  assert.equal(store.isDirty("EU-PvE", "H"), true);
  const firstBody = JSON.parse((await store.getList("EU-PvE", "H")).body);
  assert.deepEqual(firstBody.names.map((n) => n[0]), ["Mia Farwalker"]);

  // Without race: next rebuild clears dirty and includes Tia Stonepath
  await rebuildDirtyLists({ listStore: store, nowSec: 1765093400 });
  assert.equal(store.isDirty("EU-PvE", "H"), false);
  const secondBody = JSON.parse((await store.getList("EU-PvE", "H")).body);
  assert.deepEqual(secondBody.names.map((n) => n[0]), ["Mia Farwalker", "Tia Stonepath"]);
});

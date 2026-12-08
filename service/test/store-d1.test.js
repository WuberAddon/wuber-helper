import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import { createD1Store } from "../src/store-d1.js";
import { createFakeStore } from "../src/store-fake.js";

function createMockDb() {
  const queries = [];
  const db = {
    queries,
    prepare(sql) {
      return {
        bind(...args) {
          queries.push({ sql, args });
          return {
            async first() {
              if (sql.includes("COUNT(*)")) return { cnt: 0 };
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
  return db;
}

test("every D1 query uses a primary key or an index", async () => {
  const db = createMockDb();
  const store = createD1Store(db);

  await store.upsertName({
    realm: "EU-PvE",
    faction: "H",
    key: "mia farwalker",
    name: "Mia Farwalker",
    role: "d",
    confirmedDay: 20430,
    addedBy: "h1",
  });
  await store.markSeen({
    realm: "EU-PvE",
    faction: "H",
    key: "mia farwalker",
    at: 1765091400,
    place: 0,
  });
  await store.removeName({ realm: "EU-PvE", faction: "H", key: "mia farwalker", addedBy: "h1" });
  await store.removeBothFactions({
    realm: "EU-PvE",
    key: "mia farwalker",
    why: "site",
    at: 1765091400,
    byInstall: "h1",
  });
  await store.clearRemoved({ realm: "EU-PvE", key: "mia farwalker" });
  await store.forgetInstall("h1");
  await store.isRemoved("EU-PvE", "mia farwalker");
  await store.countToday("h1", 20430);
  await store.recordSend("h1", 20430, 2);
  await store.countInstallNames("h1");
  await store.hasName("EU-PvE", "H", "mia farwalker");
  await store.dropOlderThan(20400, 20430);

  assert.ok(db.queries.length > 0);
  for (const { sql } of db.queries) {
    const s = sql.replace(/\s+/g, " ").trim().toLowerCase();
    if (s.includes("from names") || s.includes("update names")) {
      const hasIndexedWhere =
        s.includes("where realm = ? and faction = ? and key = ?") ||
        s.includes("where added_by = ?") ||
        s.includes("where confirmed_day < ?");
      assert.ok(hasIndexedWhere, `names query missing PK/index WHERE: ${sql}`);
    }
    if (s.includes("from removed") || s.includes("delete from removed")) {
      assert.ok(s.includes("where realm = ? and key = ?"), `removed query missing PK WHERE: ${sql}`);
    }
    if (s.includes("from installs") || s.includes("delete from installs")) {
      const ok = s.includes("where hash = ? and day = ?") || s.includes("where day < ?");
      assert.ok(ok, `installs query missing PK/index WHERE: ${sql}`);
    }
  }
});

test("D1 upsertName skips no-op writes, preserves first owner, and allows 30-day stale takeover", async () => {
  const rows = new Map();
  const queries = [];
  const db = {
    prepare(sql) {
      return {
        bind(...args) {
          queries.push({ sql, args });
          const s = sql.replace(/\s+/g, " ").trim().toLowerCase();
          return {
            async first() {
              if (s.startsWith("select name, role, confirmed_day, added_by from names")) {
                const k = `${args[0]}\0${args[1]}\0${args[2]}`;
                return rows.get(k) || null;
              }
              return null;
            },
            async all() {
              return { results: [] };
            },
            async run() {
              if (s.startsWith("insert into names")) {
                const [realm, faction, key, name, role, confirmedDay, addedBy] = args;
                const k = `${realm}\0${faction}\0${key}`;
                rows.set(k, { realm, faction, key, name, role, confirmed_day: confirmedDay, added_by: addedBy });
                return { success: true, meta: { changes: 1 } };
              }
              if (s.startsWith("update names set name = ?, role = ?, confirmed_day = ? where realm = ?")) {
                const [name, role, confirmedDay, realm, faction, key, addedBy] = args;
                const k = `${realm}\0${faction}\0${key}`;
                const cur = rows.get(k);
                if (cur && cur.added_by === addedBy) {
                  cur.name = name;
                  cur.role = role;
                  cur.confirmed_day = confirmedDay;
                  return { success: true, meta: { changes: 1 } };
                }
                return { success: true, meta: { changes: 0 } };
              }
              if (s.startsWith("update names set name = ?, role = ?, confirmed_day = ?, added_by = ? where realm = ?")) {
                const [name, role, confirmedDay, addedBy, realm, faction, key, cutoff] = args;
                const k = `${realm}\0${faction}\0${key}`;
                const cur = rows.get(k);
                if (cur && cur.confirmed_day < cutoff) {
                  cur.name = name;
                  cur.role = role;
                  cur.confirmed_day = confirmedDay;
                  cur.added_by = addedBy;
                  return { success: true, meta: { changes: 1 } };
                }
                return { success: true, meta: { changes: 0 } };
              }
              return { success: true, meta: { changes: 1 } };
            },
          };
        },
      };
    },
  };

  const store = createD1Store(db);

  // First insert: SELECT + INSERT + markDirty
  await store.upsertName({
    realm: "EU-PvE", faction: "H", key: "mia farwalker", name: "Mia Farwalker", role: "d", confirmedDay: 100, addedBy: "h1",
  });
  assert.equal(queries.length, 3);

  // Repeat same day/name/role/owner: 1 SELECT only, 0 writes
  queries.length = 0;
  await store.upsertName({
    realm: "EU-PvE", faction: "H", key: "mia farwalker", name: "Mia Farwalker", role: "d", confirmedDay: 100, addedBy: "h1",
  });
  assert.equal(queries.length, 1);

  // Role change by owner: SELECT + UPDATE + markDirty
  queries.length = 0;
  await store.upsertName({
    realm: "EU-PvE", faction: "H", key: "mia farwalker", name: "Mia Farwalker", role: "c", confirmedDay: 100, addedBy: "h1",
  });
  assert.equal(queries.length, 3);
  assert.equal(rows.get("EU-PvE\0H\0mia farwalker").role, "c");

  // Different owner within 30 days: 1 SELECT only, 0 writes
  queries.length = 0;
  await store.upsertName({
    realm: "EU-PvE", faction: "H", key: "mia farwalker", name: "Mia Farwalker", role: "r", confirmedDay: 130, addedBy: "h2",
  });
  assert.equal(queries.length, 1);
  assert.equal(rows.get("EU-PvE\0H\0mia farwalker").added_by, "h1");

  // Different owner past 30 days (day 131): SELECT + UPDATE + markDirty
  queries.length = 0;
  await store.upsertName({
    realm: "EU-PvE", faction: "H", key: "mia farwalker", name: "Mia Farwalker", role: "r", confirmedDay: 131, addedBy: "h2",
  });
  assert.equal(queries.length, 3);
  assert.equal(rows.get("EU-PvE\0H\0mia farwalker").added_by, "h2");
});

function createSqliteD1Db() {
  const sqlite = new DatabaseSync(":memory:");
  const schema = readFileSync(new URL("../schema.sql", import.meta.url), "utf8");
  sqlite.exec(schema);
  return {
    sqlite,
    prepare(sql) {
      const stmt = sqlite.prepare(sql);
      return {
        bind(...args) {
          return {
            async first() {
              const row = stmt.get(...args);
              return row ?? null;
            },
            async all() {
              return { results: stmt.all(...args) };
            },
            async run() {
              const info = stmt.run(...args);
              return { success: true, meta: { changes: Number(info.changes) } };
            },
          };
        },
      };
    },
  };
}

test("D1 markSeen is monotonic: newer moves time and place, older/equal/non-driver change nothing", async () => {
  const db = createSqliteD1Db();
  const store = createD1Store(db);

  await store.upsertName({
    realm: "EU-PvE", faction: "H", key: "mia farwalker", name: "Mia Farwalker", role: "d", confirmedDay: 20430, addedBy: "h1",
  });
  await store.upsertName({
    realm: "EU-PvE", faction: "H", key: "bob clicker", name: "Bob Clicker", role: "c", confirmedDay: 20430, addedBy: "h1",
  });

  const getRow = (key) => {
    const r = db.sqlite.prepare("SELECT last_open, place FROM names WHERE realm = 'EU-PvE' AND faction = 'H' AND key = ?").get(key);
    return r ? { last_open: r.last_open, place: r.place } : null;
  };
  const getVer = () =>
    db.sqlite.prepare("SELECT ver FROM lists WHERE realm = 'EU-PvE' AND faction = 'H'").get()?.ver ?? 0;

  assert.equal(await store.markSeen({ realm: "EU-PvE", faction: "H", key: "mia farwalker", at: 1000, place: 2 }), true);
  assert.deepEqual(getRow("mia farwalker"), { last_open: 1000, place: 2 });
  const ver1 = getVer();

  assert.equal(await store.markSeen({ realm: "EU-PvE", faction: "H", key: "mia farwalker", at: 2000, place: 5 }), true);
  assert.deepEqual(getRow("mia farwalker"), { last_open: 2000, place: 5 });
  const ver2 = getVer();
  assert.ok(ver2 > ver1);

  // Older sighting: changes neither time nor place, does not bump list ver
  assert.equal(await store.markSeen({ realm: "EU-PvE", faction: "H", key: "mia farwalker", at: 1500, place: 9 }), false);
  assert.deepEqual(getRow("mia farwalker"), { last_open: 2000, place: 5 });
  assert.equal(getVer(), ver2);

  // Equal-time sighting: changes neither time nor place, does not bump list ver
  assert.equal(await store.markSeen({ realm: "EU-PvE", faction: "H", key: "mia farwalker", at: 2000, place: 7 }), false);
  assert.deepEqual(getRow("mia farwalker"), { last_open: 2000, place: 5 });
  assert.equal(getVer(), ver2);

  // Non-driver row: never touched
  assert.equal(await store.markSeen({ realm: "EU-PvE", faction: "H", key: "bob clicker", at: 3000, place: 1 }), false);
  assert.deepEqual(getRow("bob clicker"), { last_open: 0, place: 0 });
  assert.equal(getVer(), ver2);
});

test("fake store markSeen is monotonic and skips non-drivers", async () => {
  const store = createFakeStore();
  await store.upsertName({
    realm: "EU-PvE", faction: "H", key: "mia farwalker", name: "Mia Farwalker", role: "d", confirmedDay: 20430, addedBy: "h1",
  });
  await store.upsertName({
    realm: "EU-PvE", faction: "H", key: "bob clicker", name: "Bob Clicker", role: "c", confirmedDay: 20430, addedBy: "h1",
  });

  assert.equal(await store.markSeen({ realm: "EU-PvE", faction: "H", key: "mia farwalker", at: 2000, place: 5 }), true);
  assert.equal(await store.markSeen({ realm: "EU-PvE", faction: "H", key: "mia farwalker", at: 1500, place: 9 }), false);
  assert.equal(await store.markSeen({ realm: "EU-PvE", faction: "H", key: "mia farwalker", at: 2000, place: 7 }), false);
  assert.equal(await store.markSeen({ realm: "EU-PvE", faction: "H", key: "bob clicker", at: 3000, place: 1 }), false);

  const driver = store.getName("EU-PvE", "H", "mia farwalker");
  assert.equal(driver.last_open, 2000);
  assert.equal(driver.place, 5);
  const clicker = store.getName("EU-PvE", "H", "bob clicker");
  assert.equal(clicker.last_open, 0);
  assert.equal(clicker.place, 0);
});

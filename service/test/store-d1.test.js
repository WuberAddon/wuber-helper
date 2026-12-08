import test from "node:test";
import assert from "node:assert/strict";
import { createD1Store } from "../src/store-d1.js";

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

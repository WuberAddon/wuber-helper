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

test("D1 applySend batches reads and writes under 50 invocations and skips no-ops", async () => {
  const names = new Map();
  const removed = new Map();
  const installs = new Map();
  const lists = new Map();
  let batchCalls = 0;
  let stmtExecs = 0;

  function execStmt(sql, args) {
    stmtExecs += 1;
    const s = sql.replace(/\s+/g, " ").trim().toLowerCase();
    if (s.startsWith("select sends, seen from installs")) {
      const rec = installs.get(`${args[0]}\0${args[1]}`);
      return { results: rec ? [rec] : [] };
    }
    if (s.startsWith("select count(*) as cnt from names")) {
      let cnt = 0;
      for (const r of names.values()) if (r.added_by === args[0]) cnt++;
      return { results: [{ cnt }] };
    }
    if (s.startsWith("select realm, faction, key, name, role, last_open, place, confirmed_day, added_by from names")) {
      const r = names.get(`${args[0]}\0${args[1]}\0${args[2]}`);
      return { results: r ? [r] : [] };
    }
    if (s.startsWith("select realm, key, why, by_install from removed")) {
      const r = removed.get(`${args[0]}\0${args[1]}`);
      return { results: r ? [r] : [] };
    }
    if (s.startsWith("insert into names")) {
      const [realm, faction, key, name, role, confirmedDay, addedBy] = args;
      names.set(`${realm}\0${faction}\0${key}`, {
        realm, faction, key, name, role, last_open: 0, place: 0, confirmed_day: confirmedDay, added_by: addedBy,
      });
      return { success: true, meta: { changes: 1 } };
    }
    if (s.startsWith("update names set name = ?, role = ?, confirmed_day = ?")) {
      const [name, role, confirmedDay, realm, faction, key] = args;
      const cur = names.get(`${realm}\0${faction}\0${key}`);
      if (cur) { cur.name = name; cur.role = role; cur.confirmed_day = confirmedDay; }
      return { success: true, meta: { changes: cur ? 1 : 0 } };
    }
    if (s.startsWith("update names set last_open = ?, place = ?")) {
      const [at, place, realm, faction, key] = args;
      const cur = names.get(`${realm}\0${faction}\0${key}`);
      if (cur && cur.role === "d" && (cur.last_open < at || (cur.last_open === at && cur.place !== place))) {
        cur.last_open = at;
        cur.place = place;
        return { success: true, meta: { changes: 1 } };
      }
      return { success: true, meta: { changes: 0 } };
    }
    if (s.startsWith("insert into lists")) {
      const [realm, faction] = args;
      const cur = lists.get(`${realm}\0${faction}`) || { dirty: 1, ver: 0 };
      cur.dirty = 1;
      cur.ver += 1;
      lists.set(`${realm}\0${faction}`, cur);
      return { success: true, meta: { changes: 1 } };
    }
    if (s.startsWith("insert into installs")) {
      const [hash, day, seenCount] = args;
      const k = `${hash}\0${day}`;
      const cur = installs.get(k) || { hash, day, sends: 0, seen: 0 };
      cur.sends += 1;
      cur.seen += seenCount;
      installs.set(k, cur);
      return { success: true, meta: { changes: 1 } };
    }
    return { results: [], success: true, meta: { changes: 0 } };
  }

  const db = {
    prepare(sql) {
      return {
        bind(...args) {
          return {
            _sql: sql,
            _args: args,
            async first() { return execStmt(sql, args).results?.[0] || null; },
            async all() { return execStmt(sql, args); },
            async run() { return execStmt(sql, args); },
          };
        },
      };
    },
    async batch(stmts) {
      batchCalls += 1;
      return stmts.map((st) => execStmt(st._sql, st._args));
    },
  };

  const store = createD1Store(db);

  // 12-char first send of the day
  const chars12 = [];
  for (let i = 0; i < 12; i++) {
    const ch = String.fromCharCode(65 + i);
    chars12.push({ name: `Driver ${ch}name`, realm: "EU-PvE", faction: "H", role: "d", key: `driver ${ch.toLowerCase()}name`, relist: false });
  }
  const r1 = await store.applySend({
    installHash: "h1",
    today: 20430,
    off: [],
    chars: chars12,
    seen: [],
    maxChars: 50,
    maxDailyWrites: 50000,
  });
  assert.equal(r1.rateLimited, false);
  assert.equal(batchCalls, 2);
  assert.ok(stmtExecs < 50, `expected < 50 D1 invocations, got ${stmtExecs}`);
  assert.equal(lists.get("EU-PvE\0H").ver, 1);

  // Repeat 5-char + 200-sighting send (first sighting new, remaining 199 for same driver deduplicated/no-op)
  batchCalls = 0;
  stmtExecs = 0;
  const seen200 = [];
  for (let i = 0; i < 200; i++) {
    seen200.push({ name: "Driver Aname", realm: "EU-PvE", faction: "H", key: "driver aname", at: 1765000000 + i, place: 1 });
  }
  const r2 = await store.applySend({
    installHash: "h1",
    today: 20430,
    off: [],
    chars: chars12.slice(0, 5),
    seen: seen200,
    maxChars: 50,
    maxDailyWrites: 50000,
  });
  assert.equal(r2.rateLimited, false);
  assert.equal(batchCalls, 2);
  assert.ok(stmtExecs < 50, `expected < 50 D1 invocations, got ${stmtExecs}`);
  assert.equal(names.get("EU-PvE\0H\0driver aname").last_open, 1765000199);

  // Repeat exact same 5-char + same sighting -> 0 name writes, 0 list dirty marks (only recordSend + daily budget)
  batchCalls = 0;
  stmtExecs = 0;
  const verBefore = lists.get("EU-PvE\0H").ver;
  await store.applySend({
    installHash: "h1",
    today: 20430,
    off: [],
    chars: chars12.slice(0, 5),
    seen: [seen200[199]],
    maxChars: 50,
    maxDailyWrites: 50000,
  });
  assert.equal(batchCalls, 2);
  assert.equal(lists.get("EU-PvE\0H").ver, verBefore);
});

test("D1 removeBothFactions keeps real owner relistable on second takeoff and marks site_final only for other install", async () => {
  const names = new Map();
  const removed = new Map();
  const db = {
    prepare(sql) {
      return {
        bind(...args) {
          const s = sql.replace(/\s+/g, " ").trim().toLowerCase();
          return {
            async first() {
              if (s.startsWith("select added_by from names")) {
                return names.get(`${args[0]}\0${args[1]}\0${args[2]}`) || null;
              }
              if (s.startsWith("select why, by_install from removed")) {
                return removed.get(`${args[0]}\0${args[1]}`) || null;
              }
              return null;
            },
            async all() { return { results: [] }; },
            async run() {
              if (s.startsWith("delete from names")) {
                const k = `${args[0]}\0${args[1]}\0${args[2]}`;
                const had = names.delete(k);
                return { success: true, meta: { changes: had ? 1 : 0 } };
              }
              if (s.startsWith("insert into lists")) return { success: true, meta: { changes: 1 } };
              if (s.startsWith("insert into removed")) {
                const [realm, key, at, byInstall] = args;
                const rk = `${realm}\0${key}`;
                const prev = removed.get(rk);
                removed.set(rk, { realm, key, why: "site", at, by_install: byInstall || prev?.by_install || "" });
                return { success: true, meta: { changes: 1 } };
              }
              if (s.startsWith("update removed set why = 'site_final'")) {
                const [at, realm, key] = args;
                removed.set(`${realm}\0${key}`, { realm, key, why: "site_final", at, by_install: "" });
                return { success: true, meta: { changes: 1 } };
              }
              if (s.startsWith("update removed set why = 'site'")) {
                const [at, byInstall, realm, key] = args;
                removed.set(`${realm}\0${key}`, { realm, key, why: "site", at, by_install: byInstall });
                return { success: true, meta: { changes: 1 } };
              }
              return { success: true, meta: { changes: 0 } };
            },
          };
        },
      };
    },
  };
  const store = createD1Store(db);

  // Owner h1 relisted -> second takeoff by owner returns to 'site' (not 'site_final')
  removed.set("EU-PvE\0mia farwalker", { realm: "EU-PvE", key: "mia farwalker", why: "site_relisted", at: 100, by_install: "h1" });
  names.set("EU-PvE\0H\0mia farwalker", { added_by: "h1" });
  await store.removeBothFactions({ realm: "EU-PvE", key: "mia farwalker", why: "site", at: 200 });
  assert.equal(removed.get("EU-PvE\0mia farwalker").why, "site");
  assert.equal(removed.get("EU-PvE\0mia farwalker").by_install, "h1");

  // Different install h2 relisted -> second takeoff marks 'site_final'
  removed.set("EU-PvE\0dan oakhollow", { realm: "EU-PvE", key: "dan oakhollow", why: "site_relisted", at: 100, by_install: "h1" });
  names.set("EU-PvE\0H\0dan oakhollow", { added_by: "h2" });
  await store.removeBothFactions({ realm: "EU-PvE", key: "dan oakhollow", why: "site", at: 200 });
  assert.equal(removed.get("EU-PvE\0dan oakhollow").why, "site_final");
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

  // Equal-time sighting with different place updates place; equal-time + same place is a no-op
  assert.equal(await store.markSeen({ realm: "EU-PvE", faction: "H", key: "mia farwalker", at: 2000, place: 7 }), true);
  assert.deepEqual(getRow("mia farwalker"), { last_open: 2000, place: 7 });
  const ver3 = getVer();
  assert.ok(ver3 > ver2);
  assert.equal(await store.markSeen({ realm: "EU-PvE", faction: "H", key: "mia farwalker", at: 2000, place: 7 }), false);
  assert.equal(getVer(), ver3);

  // Non-driver row: never touched
  assert.equal(await store.markSeen({ realm: "EU-PvE", faction: "H", key: "bob clicker", at: 3000, place: 1 }), false);
  assert.deepEqual(getRow("bob clicker"), { last_open: 0, place: 0 });
  assert.equal(getVer(), ver3);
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
  assert.equal(await store.markSeen({ realm: "EU-PvE", faction: "H", key: "mia farwalker", at: 2000, place: 7 }), true);
  assert.equal(await store.markSeen({ realm: "EU-PvE", faction: "H", key: "mia farwalker", at: 2000, place: 7 }), false);
  assert.equal(await store.markSeen({ realm: "EU-PvE", faction: "H", key: "bob clicker", at: 3000, place: 1 }), false);

  const driver = store.getName("EU-PvE", "H", "mia farwalker");
  assert.equal(driver.last_open, 2000);
  assert.equal(driver.place, 7);
  const clicker = store.getName("EU-PvE", "H", "bob clicker");
  assert.equal(clicker.last_open, 0);
  assert.equal(clicker.place, 0);
});

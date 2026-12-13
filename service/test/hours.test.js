import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import { buildListPayload, createD1ListStore, runScheduled } from "../src/lists.js";
import { foldSighting, hoursCode, EMPTY_HOURS, SESSION_GAP_SEC, LONG_SESSION_SEC } from "../src/hours.js";
import { createD1Store } from "../src/store-d1.js";
import { createFakeStore } from "../src/store-fake.js";

const DAY = 86400;
const D0 = 20430; // a UTC day number
const at = (day, hour, min = 0) => day * DAY + hour * 3600 + min * 60;

function sqliteDb(schemaText) {
  const sqlite = new DatabaseSync(":memory:");
  sqlite.exec(schemaText ?? readFileSync(new URL("../schema.sql", import.meta.url), "utf8"));
  return {
    sqlite,
    async batch(stmts) { const out = []; for (const s of stmts) out.push(await s.all()); return out; },
    prepare(sql) {
      const stmt = sqlite.prepare(sql);
      return { bind(...args) { return {
        async first() { return stmt.get(...args) ?? null; },
        async all() { return { results: stmt.all(...args) }; },
        async run() { const i = stmt.run(...args); return { success: true, meta: { changes: Number(i.changes) } }; },
      }; } };
    },
  };
}

test("hours: a sighting sets the bit of its UTC hour; the code is 6 hex digits", () => {
  let s = foldSighting(EMPTY_HOURS, 0, at(D0, 19, 10));
  s = foldSighting(s, at(D0, 19, 10), at(D0, 21, 0));
  assert.equal(hoursCode(s, at(D0, 22)), ((1 << 19) | (1 << 21)).toString(16).padStart(6, "0"));
  assert.equal(hoursCode(EMPTY_HOURS, at(D0, 22)), "");
});

test("hours: only the last two weeks count", () => {
  let s = foldSighting(EMPTY_HOURS, 0, at(D0, 5));
  s = foldSighting(s, at(D0, 5), at(D0 + 8, 7)); // a new week starts: 5h moves to the old week
  assert.equal(hoursCode(s, at(D0 + 8, 8)), ((1 << 5) | (1 << 7)).toString(16).padStart(6, "0"));
  assert.equal(hoursCode(s, at(D0 + 15, 8)), (1 << 7).toString(16).padStart(6, "0"), "the old week has gone");
  assert.equal(hoursCode(s, at(D0 + 22, 8)), "", "nothing heard for over two weeks");
});

test("hours: a session of 3 hours or more marks a bridge candidate (L) for 14 days", () => {
  let s = EMPTY_HOURS, last = 0;
  for (const t of [at(D0, 18), at(D0, 19, 20), at(D0, 20, 40), at(D0, 21, 5)]) { s = foldSighting(s, last, t); last = t; }
  assert.ok(LONG_SESSION_SEC <= 3 * 3600);
  assert.match(hoursCode(s, at(D0, 22)), /^[0-9a-f]{6}L$/);
  assert.match(hoursCode(s, at(D0 + 13, 22)), /L$/);
  assert.doesNotMatch(hoursCode(s, at(D0 + 15, 22)), /L$/);
});

test("hours: a gap longer than the session gap starts a new session (no L)", () => {
  let s = EMPTY_HOURS, last = 0;
  for (const t of [at(D0, 12), at(D0, 13), at(D0, 13) + SESSION_GAP_SEC + 60, at(D0, 16, 30)]) { s = foldSighting(s, last, t); last = t; }
  assert.doesNotMatch(hoursCode(s, at(D0, 17)), /L$/);
});

test("list: hours go in a new key beside names; names stay byte-identical; no hours = the old body exactly", () => {
  const plain = [
    { name: "Ada Driver", role: "d", last_open: at(D0, 20), place: 3 },
    { name: "Bob Rider", role: "r", last_open: 0, place: 0 },
  ];
  const old = buildListPayload("EU-PvE", "H", plain, at(D0, 21));
  assert.equal(old, JSON.stringify({ v: 1, made: at(D0, 21), realm: "EU-PvE", faction: "H", names: [["Ada Driver", "d", at(D0, 20), 3], ["Bob Rider", "r", 0, 0]] }));
  const withHours = plain.map((r) => r.role === "d" ? { ...r, ...foldSighting(EMPTY_HOURS, 0, r.last_open) } : { ...r, hours: 1 << 20, hours_day: D0 });
  const body = buildListPayload("EU-PvE", "H", withHours, at(D0, 21));
  const parsed = JSON.parse(body);
  assert.equal(parsed.v, 1);
  assert.deepEqual(parsed.names, JSON.parse(old).names);
  assert.ok(body.startsWith(old.slice(0, -1) + ","), "the v1 part of the body is unchanged, the new key comes after it");
  assert.deepEqual(parsed.hours, { "Ada Driver": (1 << 20).toString(16).padStart(6, "0") }, "drivers only");
});

test("list: hours only for drivers that are in the published names (2,000 cap)", () => {
  const rows = [];
  for (let i = 0; i < 2001; i++) rows.push({ name: "Driver " + i, role: "d", last_open: at(D0, 1) + i, place: 0, ...foldSighting(EMPTY_HOURS, 0, at(D0, 1) + i) });
  const parsed = JSON.parse(buildListPayload("EU-PvE", "H", rows, at(D0, 2)));
  const listed = new Set(parsed.names.map((n) => n[0]));
  assert.equal(Object.keys(parsed.hours).length, 2000);
  for (const n of Object.keys(parsed.hours)) assert.ok(listed.has(n));
});

test("fake store: sightings in a send build the hours a list shows", async () => {
  const store = createFakeStore();
  await store.upsertName({ realm: "EU-PvE", faction: "H", key: "ada driver", name: "Ada Driver", role: "d", confirmedDay: D0, addedBy: "h1" });
  for (const t of [at(D0, 18), at(D0, 19, 30), at(D0, 21, 15)]) {
    await store.applySend({ installHash: "h2", today: D0, off: [], chars: [], seen: [{ realm: "EU-PvE", faction: "H", key: "ada driver", at: t, place: 1 }] });
  }
  const rows = await store.getNamesForList("EU-PvE", "H");
  const parsed = JSON.parse(buildListPayload("EU-PvE", "H", rows, at(D0, 22)));
  assert.equal(parsed.hours["Ada Driver"], ((1 << 18) | (1 << 19) | (1 << 21)).toString(16).padStart(6, "0") + "L");
});

test("D1 store: sightings in a send and markSeen fold hours; the list store reads them", async () => {
  const db = sqliteDb();
  const store = createD1Store(db);
  await store.upsertName({ realm: "EU-PvE", faction: "H", key: "ada driver", name: "Ada Driver", role: "d", confirmedDay: D0, addedBy: "h1" });
  await store.applySend({ installHash: "h2", today: D0, off: [], chars: [], seen: [{ realm: "EU-PvE", faction: "H", key: "ada driver", at: at(D0, 18), place: 1 }] });
  await store.markSeen({ realm: "EU-PvE", faction: "H", key: "ada driver", at: at(D0, 19, 45), place: 2 });
  await store.markSeen({ realm: "EU-PvE", faction: "H", key: "ada driver", at: at(D0, 21, 30), place: 2 });
  const rows = await createD1ListStore(db).getNamesForList("EU-PvE", "H");
  const parsed = JSON.parse(buildListPayload("EU-PvE", "H", rows, at(D0, 22)));
  assert.deepEqual(parsed.names, [["Ada Driver", "d", at(D0, 21, 30), 2]]);
  assert.equal(parsed.hours["Ada Driver"], ((1 << 18) | (1 << 19) | (1 << 21)).toString(16).padStart(6, "0") + "L");
});

test("D1: removing a name removes its hours too (they live in the same row)", async () => {
  const db = sqliteDb();
  const store = createD1Store(db);
  await store.upsertName({ realm: "EU-PvE", faction: "H", key: "ada driver", name: "Ada Driver", role: "d", confirmedDay: D0, addedBy: "h1" });
  await store.markSeen({ realm: "EU-PvE", faction: "H", key: "ada driver", at: at(D0, 18), place: 1 });
  await store.removeName({ realm: "EU-PvE", faction: "H", key: "ada driver", addedBy: "h1" });
  await store.upsertName({ realm: "EU-PvE", faction: "H", key: "ada driver", name: "Ada Driver", role: "d", confirmedDay: D0, addedBy: "h1" });
  const rows = await createD1ListStore(db).getNamesForList("EU-PvE", "H");
  assert.equal(JSON.parse(buildListPayload("EU-PvE", "H", rows, at(D0, 22))).hours, undefined);
});

test("migration adds the hour columns to a database made with the 1.1.1 schema", () => {
  const oldSchema = readFileSync(new URL("./fixtures/schema-1.1.1.sql", import.meta.url), "utf8");
  const db = sqliteDb(oldSchema);
  db.sqlite.exec(readFileSync(new URL("../migrations/0001-hours.sql", import.meta.url), "utf8"));
  const cols = db.sqlite.prepare("PRAGMA table_info(names)").all().map((c) => c.name);
  for (const c of ["hours", "hours_old", "hours_day", "sess_start", "long_day"]) assert.ok(cols.includes(c), c);
  const fresh = sqliteDb().sqlite.prepare("PRAGMA table_info(names)").all().map((c) => c.name);
  assert.deepEqual(cols, fresh, "a migrated database has the same columns as a new one");
});

test("cron: every 5 minutes (was 15), and each list is rebuilt at least once a day so old hours fall off", async () => {
  const toml = readFileSync(new URL("../wrangler.toml", import.meta.url), "utf8");
  assert.match(toml, /crons = \["\*\/5 \* \* \* \*"\]/);
  const db = sqliteDb();
  const store = createD1Store(db);
  const listStore = createD1ListStore(db);
  await store.upsertName({ realm: "EU-PvE", faction: "H", key: "ada driver", name: "Ada Driver", role: "d", confirmedDay: D0 + 20, addedBy: "h1" });
  await store.markSeen({ realm: "EU-PvE", faction: "H", key: "ada driver", at: at(D0, 18), place: 1 });
  await runScheduled({ store, listStore, now: () => at(D0, 19) });
  assert.ok(JSON.parse((await listStore.getList("EU-PvE", "H")).body).hours);
  await runScheduled({ store, listStore, now: () => at(D0 + 20, 0, 5) });
  const later = JSON.parse((await listStore.getList("EU-PvE", "H")).body);
  assert.equal(later.made, at(D0 + 20, 0, 5));
  assert.equal(later.hours, undefined, "hours older than two weeks are gone after the daily rebuild");
  await runScheduled({ store, listStore, now: () => at(D0 + 20, 0, 10) });
  assert.equal(JSON.parse((await listStore.getList("EU-PvE", "H")).body).made, at(D0 + 20, 0, 5), "not rebuilt twice the same day");
});

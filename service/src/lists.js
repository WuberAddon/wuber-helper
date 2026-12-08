import { FACTIONS, REALMS, checkFaction, checkRealm, utcDay } from "./check.js";

export const MAX_LIST_ENTRIES = 2000;
export const LIST_CACHE_CONTROL = "public, max-age=300";

const ROLE_RANK = { d: 0, c: 1, r: 2 };
const LIST_PATH_RE = /^\/v1\/list\/([^/]+)\/([^/]+)\.json$/;
const REALM_PLACEHOLDERS = REALMS.map(() => "?").join(", ");

function compareRows(a, b) {
  const ra = ROLE_RANK[a.role] ?? 9;
  const rb = ROLE_RANK[b.role] ?? 9;
  if (ra !== rb) return ra - rb;
  const la = a.last_open || 0;
  const lb = b.last_open || 0;
  if (la !== lb) return lb - la;
  return a.name < b.name ? -1 : a.name > b.name ? 1 : 0;
}

/** Build one JSON list payload ordered by role and recency, capped at 2,000. */
export function buildListPayload(realm, faction, rows, made) {
  const sorted = rows.slice().sort(compareRows);
  const limit = Math.min(sorted.length, MAX_LIST_ENTRIES);
  const names = new Array(limit);
  for (let i = 0; i < limit; i++) {
    const r = sorted[i];
    names[i] = [r.name, r.role, r.last_open || 0, r.place || 0];
  }
  return JSON.stringify({ v: 1, made, realm, faction, names });
}

/** Build all 16 (realm, faction) list payloads from a keyed map of rows. */
export function buildAllLists(rowsByKey, made) {
  const out = new Map();
  for (let i = 0; i < REALMS.length; i++) {
    const realm = REALMS[i];
    for (let j = 0; j < FACTIONS.length; j++) {
      const faction = FACTIONS[j];
      const key = `${realm}\0${faction}`;
      const rows = rowsByKey.get(key) || [];
      out.set(key, buildListPayload(realm, faction, rows, made));
    }
  }
  return out;
}

/** Create the D1-backed list store; every query uses a primary key. */
export function createD1ListStore(db) {
  const q = (sql, ...args) => db.prepare(sql).bind(...args);
  return {
    async getDirtyLists() {
      const res = await q(
        `SELECT realm, faction, ver FROM lists WHERE realm IN (${REALM_PLACEHOLDERS}) AND dirty = 1`,
        ...REALMS,
      ).all();
      return res?.results || [];
    },
    async getNamesForList(realm, faction) {
      const res = await q(
        "SELECT name, role, last_open, place FROM names WHERE realm = ? AND faction = ?",
        realm,
        faction,
      ).all();
      return res?.results || [];
    },
    async saveList(realm, faction, body, made, expectedVer) {
      await q(
        "INSERT INTO lists (realm, faction, body, made, dirty, ver) VALUES (?, ?, ?, ?, 0, 0) " +
          "ON CONFLICT(realm, faction) DO UPDATE SET body = excluded.body, made = excluded.made, " +
          "dirty = CASE WHEN lists.ver = ? THEN 0 ELSE lists.dirty END",
        realm,
        faction,
        body,
        made,
        expectedVer,
      ).run();
    },
    async getList(realm, faction) {
      const row = await q("SELECT body, made FROM lists WHERE realm = ? AND faction = ?", realm, faction).first();
      return row ? { body: row.body, made: row.made } : null;
    },
  };
}

/** Rebuild up to maxPerRun dirty lists and clear their dirty flag. */
export async function rebuildDirtyLists({ listStore, nowSec, maxPerRun = 16 }) {
  const dirty = await listStore.getDirtyLists();
  const batch = dirty.slice(0, maxPerRun);
  const rebuilt = [];
  for (const { realm, faction, ver } of batch) {
    if (!checkRealm(realm) || !checkFaction(faction)) continue;
    const rows = await listStore.getNamesForList(realm, faction);
    const body = buildListPayload(realm, faction, rows, nowSec);
    await listStore.saveList(realm, faction, body, nowSec, ver);
    rebuilt.push({ realm, faction });
  }
  return rebuilt;
}

/** Run the scheduled 30-day expiry and dirty list rebuild. */
export async function runScheduled({
  store,
  listStore,
  now = () => Math.floor(Date.now() / 1000),
  maxPerRun = 16,
}) {
  const nowSec = now();
  const today = utcDay(nowSec);
  await store.dropOlderThan(today - 30, today);
  return rebuildDirtyLists({ listStore, nowSec, maxPerRun });
}

/** Parse and validate /v1/list/<realm>/<faction>.json; return { realm, faction } or null. */
export function parseListPath(pathname) {
  const m = LIST_PATH_RE.exec(pathname);
  if (!m) return null;
  const realm = checkRealm(m[1]);
  const faction = checkFaction(m[2]);
  if (!realm || !faction) return null;
  return { realm, faction };
}

/** Create the Worker GET handler for /v1/list/<realm>/<faction>.json. */
export function createListHandler({ listStore }) {
  return async function handleList(request) {
    if (request.method.toUpperCase() !== "GET") {
      return new Response(JSON.stringify({ ok: false, why: "not_found" }), {
        status: 404,
        headers: { "content-type": "application/json" },
      });
    }
    const parsed = parseListPath(new URL(request.url).pathname);
    if (!parsed) {
      return new Response(JSON.stringify({ ok: false, why: "not_found" }), {
        status: 404,
        headers: { "content-type": "application/json" },
      });
    }
    const row = await listStore.getList(parsed.realm, parsed.faction);
    const body = row?.body || buildListPayload(parsed.realm, parsed.faction, [], 0);
    return new Response(body, {
      status: 200,
      headers: {
        "content-type": "application/json",
        "cache-control": LIST_CACHE_CONTROL,
      },
    });
  };
}

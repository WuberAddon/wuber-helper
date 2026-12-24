import { SERVER_KEEP_SEC } from "./servers.js";
import { CHANNEL_KEEP_SEC, CHANNEL_WINDOW_SEC, MAX_REPORTS_PER_LIST, aggregateChannels } from "./channels.js";
import { FACTIONS, REALMS, checkFaction, checkRealm, utcDay } from "./check.js";

export const MAX_LIST_ENTRIES = 2000;
export const LIST_CACHE_CONTROL = "public, max-age=5";
/** How long Cloudflare's cache in front of the Worker answers for a list without running it (wrangler.toml [cache]). */
export const LIST_EDGE_CACHE_CONTROL = "public, max-age=60";
// The lists are public; any page (wuber.io's "Wuber is growing" card) may read them.
export const LIST_CORS_HEADERS = { "access-control-allow-origin": "*" };
const NOT_FOUND_HEADERS = { "content-type": "application/json", "cache-control": "no-store", ...LIST_CORS_HEADERS };
/** A list that was built less than this long ago waits before it is built again. */
export const REBUILD_GAP_MS = 5000;
/** Keeps one request well inside D1's per-request query limit; the cron picks up the rest. */
export const MAX_REBUILDS_PER_REQUEST = 8;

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
export function buildListPayload(realm, faction, rows, made, channels = null) {
  const sorted = rows.slice().sort(compareRows);
  const limit = Math.min(sorted.length, MAX_LIST_ENTRIES);
  const names = new Array(limit);
  for (let i = 0; i < limit; i++) {
    const r = sorted[i];
    names[i] = [r.name, r.role, r.last_open || 0, r.place || 0];
  }
  return JSON.stringify({ v: 1, made, realm, faction, names, ...(channels ? { channels } : {}) });
}

/** Build all 20 (realm, faction) list payloads from a keyed map of rows. */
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
        `SELECT realm, faction, ver, made FROM lists WHERE realm IN (${REALM_PLACEHOLDERS}) AND dirty = 1`,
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
    async getChannelReports(realm, faction, since) {
      const res = await q(
        "SELECT live, dead, at FROM channel_reports WHERE realm = ? AND faction = ? AND at >= ? ORDER BY at DESC LIMIT ?",
        realm,
        faction,
        since,
        MAX_REPORTS_PER_LIST,
      ).all();
      return res?.results || [];
    },
    /** Marks the lists with a report sent in [from, to) for a rebuild: it has just stopped counting. */
    async markAgedChannels(from, to) {
      const res = await q("SELECT DISTINCT realm, faction FROM channel_reports WHERE at >= ? AND at < ?", from, to).all();
      for (const r of res?.results || []) {
        await q("UPDATE lists SET dirty = 1, ver = ver + 1 WHERE realm = ? AND faction = ?", r.realm, r.faction).run();
      }
    },
    async dropChannelReports(before) {
      await q("DELETE FROM channel_reports WHERE at < ?", before).run();
    },
    /** Installs per server id and realm type, for the public server table. */
    async getServerTally() {
      const res = await q("SELECT server_id, realm, COUNT(*) AS n FROM server_claims GROUP BY server_id, realm").all();
      return res?.results || [];
    },
    async dropServerClaims(before) {
      await q("DELETE FROM server_claims WHERE at < ?", before).run();
    },
    async saveList(realm, faction, body, made, expectedVer) {
      await q(
        "INSERT INTO lists (realm, faction, body, made, dirty, ver) VALUES (?, ?, ?, ?, 0, 0) " +
          "ON CONFLICT(realm, faction) DO UPDATE SET body = excluded.body, made = excluded.made, " +
          "dirty = CASE WHEN lists.ver = ? THEN 0 ELSE 1 END",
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

async function rebuildList(listStore, { realm, faction, ver }, nowSec) {
  const rows = await listStore.getNamesForList(realm, faction);
  let channels = null;
  try {
    const reports = await listStore.getChannelReports?.(realm, faction, nowSec - CHANNEL_WINDOW_SEC);
    channels = aggregateChannels(reports || []);
  } catch {
    // The list of names matters more: it is built without (the table may not be there yet).
    console.error("channel reports not read");
  }
  const body = buildListPayload(realm, faction, rows, nowSec, channels);
  await listStore.saveList(realm, faction, body, nowSec, ver);
}

/** Rebuild up to maxPerRun dirty lists and clear their dirty flag; any left over stay dirty for the next run. */
export async function rebuildDirtyLists({ listStore, nowSec, maxPerRun = 16 }) {
  const dirty = await listStore.getDirtyLists();
  const batch = dirty.slice(0, maxPerRun);
  const rebuilt = [];
  for (const entry of batch) {
    const { realm, faction } = entry;
    if (!checkRealm(realm) || !checkFaction(faction)) continue;
    await rebuildList(listStore, entry, nowSec);
    rebuilt.push({ realm, faction });
  }
  return rebuilt;
}

/**
 * Create the function that rebuilds changed lists straight after a write.
 * A list not built in the last gapMs is rebuilt before the function returns.
 * Otherwise one delayed rebuild is queued with ctx.waitUntil, and every write
 * that arrives while it waits shares it. `pending` is per Worker isolate; the
 * stored build time spaces rebuilds across isolates. The cron stays the safety net.
 */
export function createListRebuilder({
  listStore,
  now = () => Date.now(),
  sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms)),
  gapMs = REBUILD_GAP_MS,
  pending = new Map(),
}) {
  const dirtyLists = async () =>
    (await listStore.getDirtyLists()).filter((d) => checkRealm(d.realm) && checkFaction(d.faction));
  const waitFor = (made) => Math.min(gapMs, (made || 0) * 1000 + gapMs - now());

  function queueLater(key, delayMs, ctx) {
    if (!ctx?.waitUntil) return;
    const since = pending.get(key);
    // An entry older than two gaps belongs to a request that was cut off.
    if (since !== undefined && now() - since < 2 * gapMs) return;
    pending.set(key, now());
    ctx.waitUntil(
      (async () => {
        try {
          await sleep(delayMs);
        } finally {
          // Cleared before reading, so a later write queues its own rebuild.
          pending.delete(key);
        }
        const entry = (await dirtyLists()).find((d) => `${d.realm}/${d.faction}` === key);
        if (entry) await rebuildList(listStore, entry, Math.floor(now() / 1000));
      })().catch(() => console.error("delayed list rebuild failed")),
    );
  }

  return async function rebuildAfterWrite(ctx) {
    const built = new Set();
    for (const entry of (await dirtyLists()).slice(0, MAX_REBUILDS_PER_REQUEST)) {
      const key = `${entry.realm}/${entry.faction}`;
      const wait = waitFor(entry.made);
      if (wait > 0) {
        queueLater(key, wait, ctx);
        continue;
      }
      await rebuildList(listStore, entry, Math.floor(now() / 1000));
      built.add(key);
    }
    if (built.size === 0) return;
    // A write that landed during a build leaves its list dirty: build it again shortly.
    for (const d of await dirtyLists()) {
      const key = `${d.realm}/${d.faction}`;
      if (built.has(key)) queueLater(key, gapMs, ctx);
    }
  };
}

/** Strong ETag over the exact list body. */
export async function listEtag(body) {
  const digest = await crypto.subtle.digest("SHA-1", new TextEncoder().encode(body));
  return `"${Array.from(new Uint8Array(digest), (b) => b.toString(16).padStart(2, "0")).join("")}"`;
}

/** True when If-None-Match names this ETag; a W/ prefix added in transit still matches. */
export function etagMatches(header, etag) {
  if (!header) return false;
  return header.split(",").some((part) => {
    const tag = part.trim().replace(/^W\//, "");
    return tag === etag || tag === "*";
  });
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
  try {
    // An hour of overlap covers a missed run.
    await listStore.markAgedChannels?.(nowSec - CHANNEL_WINDOW_SEC - 3600, nowSec - CHANNEL_WINDOW_SEC);
    await listStore.dropChannelReports?.(nowSec - CHANNEL_KEEP_SEC);
  } catch {
    console.error("channel reports not cleared");
  }
  try {
    await listStore.dropServerClaims?.(nowSec - SERVER_KEEP_SEC);
  } catch {
    console.error("server claims not cleared");
  }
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
        headers: NOT_FOUND_HEADERS,
      });
    }
    const url = new URL(request.url);
    if (url.search !== "") {
      return new Response(JSON.stringify({ ok: false, why: "not_found" }), {
        status: 404,
        headers: NOT_FOUND_HEADERS,
      });
    }
    const parsed = parseListPath(url.pathname);
    if (!parsed) {
      return new Response(JSON.stringify({ ok: false, why: "not_found" }), {
        status: 404,
        headers: NOT_FOUND_HEADERS,
      });
    }
    const row = await listStore.getList(parsed.realm, parsed.faction);
    const body = row?.body || buildListPayload(parsed.realm, parsed.faction, [], 0);
    const etag = await listEtag(body);
    const headers = { "cache-control": LIST_CACHE_CONTROL, "cloudflare-cdn-cache-control": LIST_EDGE_CACHE_CONTROL, etag, ...LIST_CORS_HEADERS };
    if (etagMatches(request.headers.get("if-none-match"), etag)) {
      return new Response(null, { status: 304, headers });
    }
    return new Response(body, {
      status: 200,
      headers: { "content-type": "application/json", ...headers },
    });
  };
}

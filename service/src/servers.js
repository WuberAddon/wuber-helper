import { checkRealm } from "./check.js";

export const MAX_SERVER_ENTRIES = 16;
export const MAX_SERVER_ID = 9999999;
/** A claim is deleted after this long. */
export const SERVER_KEEP_SEC = 60 * 86400;
/** A server is published when at least this many installs claim the same realm type for it. */
export const MIN_SERVER_INSTALLS = 3;
export const SERVERS_CACHE_CONTROL = "public, max-age=3600";
/** Counting reads every claim, so the finished table is kept this long in one row of `lists` (no realm has this name). */
export const SERVERS_SAVE_SEC = 3600;
const SAVED = ["__servers__", "-"];

/** Validate one { id, realm } of a send; null when it says nothing usable. */
export function checkServerEntry(entry) {
  if (!entry || typeof entry !== "object" || Array.isArray(entry)) return null;
  const id = entry.id;
  if (!Number.isInteger(id) || id < 1 || id > MAX_SERVER_ID) return null;
  const realm = checkRealm(entry.realm);
  return realm ? { id, realm } : null;
}

/** The valid entries of a send's servers list: at most 16, one realm per id (an id named with two realms is left out). */
export function checkServerEntries(list) {
  if (!Array.isArray(list)) return [];
  const byId = new Map();
  for (const raw of list.slice(0, MAX_SERVER_ENTRIES)) {
    const e = checkServerEntry(raw);
    if (!e) continue;
    const prev = byId.get(e.id);
    if (prev === undefined) byId.set(e.id, e.realm);
    else if (prev !== e.realm) byId.set(e.id, null);
  }
  return [...byId].filter(([, realm]) => realm).map(([id, realm]) => ({ id, realm }));
}

/**
 * The public table from tally rows { server_id, realm, n } (n = installs claiming that realm for that server).
 * Published: at least 3 installs for the realm, and strictly more than half of all that server's claims.
 */
export function aggregateServers(rows) {
  const byServer = new Map();
  for (const r of rows) {
    const cur = byServer.get(r.server_id) || { total: 0, best: null };
    const n = Number(r.n);
    cur.total += n;
    if (!cur.best || n > cur.best.n) cur.best = { realm: r.realm, n };
    byServer.set(r.server_id, cur);
  }
  const out = {};
  for (const id of [...byServer.keys()].sort((a, b) => a - b)) {
    const { total, best } = byServer.get(id);
    if (best.n >= MIN_SERVER_INSTALLS && best.n * 2 > total) out[String(id)] = best.realm;
  }
  return out;
}

export function buildServersPayload(rows, made) {
  return JSON.stringify({ v: 1, made, servers: aggregateServers(rows) });
}

/** The Worker GET handler for /v1/servers. saveSec: how long a counted table is answered again; 0 counts every time. */
export function createServersHandler({ listStore, now = () => Math.floor(Date.now() / 1000), saveSec = 0 }) {
  async function saved(nowSec) {
    if (!saveSec) return null;
    try {
      const row = await listStore.getList(...SAVED);
      return row?.body && row.made <= nowSec && nowSec - row.made < saveSec ? row.body : null;
    } catch {
      return null;
    }
  }
  const answer = (body) =>
    new Response(body, {
      status: 200,
      headers: { "content-type": "application/json", "cache-control": SERVERS_CACHE_CONTROL },
    });
  return async function handleServers(request) {
    const url = new URL(request.url);
    if (request.method.toUpperCase() !== "GET" || url.search !== "") {
      return new Response(JSON.stringify({ ok: false, why: "not_found" }), { status: 404, headers: { "content-type": "application/json", "cache-control": "no-store" } });
    }
    const nowSec = now();
    const kept = await saved(nowSec);
    if (kept) return answer(kept);
    let rows;
    try {
      rows = await listStore.getServerTally();
    } catch {
      console.error("server claims not read");
      return new Response(JSON.stringify({ ok: false, why: "unavailable" }), { status: 503, headers: { "content-type": "application/json", "cache-control": "no-store" } });
    }
    const body = buildServersPayload(rows, nowSec);
    if (saveSec) {
      try {
        await listStore.saveList(...SAVED, body, nowSec, 0);
      } catch {
        console.error("server table not saved");
      }
    }
    return answer(body);
  };
}

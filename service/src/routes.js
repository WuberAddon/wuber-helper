import {
  ALLOWED_TAKEOFF_ORIGIN,
  MAX_BODY_BYTES,
  MAX_CHARS_PER_INSTALL,
  MAX_SEEN_PER_DAY,
  MAX_SEEN_PER_SEND,
  MAX_SENDS_PER_DAY,
  MAX_TAKEOFF_PER_HOUR,
  checkCharEntry,
  checkInstall,
  checkName,
  checkOffEntry,
  checkRealm,
  checkSeenEntry,
  nameKey,
  utcDay,
} from "./check.js";

const enc = new TextEncoder();

async function sha256Hex(salt, value) {
  const digest = await crypto.subtle.digest("SHA-256", enc.encode(`${salt}\0${value}`));
  const bytes = new Uint8Array(digest);
  let out = "";
  for (let i = 0; i < bytes.length; i++) {
    out += bytes[i].toString(16).padStart(2, "0");
  }
  return out;
}

function constantTimeEqual(a, b) {
  if (typeof a !== "string" || typeof b !== "string" || a.length !== b.length) return false;
  let diff = 0;
  for (let i = 0; i < a.length; i++) {
    diff |= a.charCodeAt(i) ^ b.charCodeAt(i);
  }
  return diff === 0;
}

function jsonResponse(status, body, extraHeaders = {}) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { "content-type": "application/json", ...extraHeaders },
  });
}

function takeoffCorsHeaders() {
  return {
    "access-control-allow-origin": ALLOWED_TAKEOFF_ORIGIN,
    "access-control-allow-methods": "POST, OPTIONS",
    "access-control-allow-headers": "content-type",
    vary: "Origin",
  };
}

async function readJsonBody(request) {
  const lenHdr = request.headers.get("content-length");
  if (lenHdr !== null && Number(lenHdr) > MAX_BODY_BYTES) {
    return { error: 413, why: "too_large" };
  }
  const buf = await request.arrayBuffer();
  if (buf.byteLength > MAX_BODY_BYTES) {
    return { error: 413, why: "too_large" };
  }
  try {
    const data = JSON.parse(new TextDecoder().decode(buf));
    if (!data || typeof data !== "object" || Array.isArray(data)) {
      return { error: 400, why: "bad_json" };
    }
    return { data };
  } catch {
    return { error: 400, why: "bad_json" };
  }
}

function checkHourlyLimit(counters, key, nowSec) {
  const hour = Math.floor(nowSec / 3600);
  const rec = counters.get(key);
  if (!rec || rec.hour !== hour) {
    if (counters.size > 5000) counters.clear();
    counters.set(key, { hour, count: 1 });
    return true;
  }
  if (rec.count >= MAX_TAKEOFF_PER_HOUR) return false;
  rec.count += 1;
  return true;
}

/** Create the Worker fetch handler for write routes. */
export function createHandler({
  store,
  env = {},
  now = () => Math.floor(Date.now() / 1000),
  takeoffCounters = new Map(),
}) {
  const salt = typeof env.INSTALL_SALT === "string" && env.INSTALL_SALT.length >= 16 ? env.INSTALL_SALT : null;

  return async function handle(request) {
    const url = new URL(request.url);
    const path = url.pathname;
    const method = request.method.toUpperCase();
    const nowSec = now();

    if (path === "/v1/takeoff" && method === "OPTIONS") {
      if (request.headers.get("origin") !== ALLOWED_TAKEOFF_ORIGIN) {
        return jsonResponse(403, { ok: false, why: "bad_origin" });
      }
      return new Response(null, { status: 204, headers: takeoffCorsHeaders() });
    }

    if (method !== "POST") {
      return jsonResponse(404, { ok: false, why: "not_found" });
    }

    if (path === "/v1/takeoff") {
      if (request.headers.get("origin") !== ALLOWED_TAKEOFF_ORIGIN) {
        return jsonResponse(403, { ok: false, why: "bad_origin" });
      }
      const cors = takeoffCorsHeaders();
      if (!salt) return jsonResponse(503, { ok: false, why: "not_configured" }, cors);
      const addrHash = await sha256Hex(salt, request.headers.get("cf-connecting-ip") || "unknown");
      if (env.TAKEOFF_LIMITER?.limit) {
        const res = await env.TAKEOFF_LIMITER.limit({ key: addrHash });
        if (!res.success) return jsonResponse(429, { ok: false, why: "rate_limit" }, cors);
      }
      if (!checkHourlyLimit(takeoffCounters, addrHash, nowSec)) {
        return jsonResponse(429, { ok: false, why: "rate_limit" }, cors);
      }
      const parsed = await readJsonBody(request);
      if (parsed.error) return jsonResponse(parsed.error, { ok: false, why: parsed.why }, cors);
      const name = checkName(parsed.data.name);
      const realm = checkRealm(parsed.data.realm);
      if (!name || !realm) return jsonResponse(400, { ok: false, why: "bad_body" }, cors);
      await store.removeBothFactions({ realm, key: nameKey(name), why: "site", at: nowSec });
      return jsonResponse(200, { ok: true }, cors);
    }

    if (path === "/v1/strike") {
      const token = env.ADMIN_TOKEN;
      const auth = request.headers.get("authorization") || "";
      const provided = auth.startsWith("Bearer ") ? auth.slice(7) : "";
      if (!token || !constantTimeEqual(provided, token)) {
        return jsonResponse(401, { ok: false, why: "unauthorized" });
      }
      const parsed = await readJsonBody(request);
      if (parsed.error) return jsonResponse(parsed.error, { ok: false, why: parsed.why });
      const name = checkName(parsed.data.name);
      const realm = checkRealm(parsed.data.realm);
      if (!name || !realm || typeof parsed.data.undo !== "boolean") {
        return jsonResponse(400, { ok: false, why: "bad_body" });
      }
      const key = nameKey(name);
      if (parsed.data.undo) {
        await store.clearRemoved({ realm, key });
      } else {
        await store.removeBothFactions({ realm, key, why: "strike", at: nowSec });
      }
      return jsonResponse(200, { ok: true });
    }

    if (path === "/v1/forget") {
      if (!salt) return jsonResponse(503, { ok: false, why: "not_configured" });
      const parsed = await readJsonBody(request);
      if (parsed.error) return jsonResponse(parsed.error, { ok: false, why: parsed.why });
      const install = parsed.data.v === 1 ? checkInstall(parsed.data.install) : null;
      if (!install) return jsonResponse(400, { ok: false, why: "bad_body" });
      const installHash = await sha256Hex(salt, install);
      await store.forgetInstall(installHash);
      return jsonResponse(200, { ok: true });
    }

    if (path === "/v1/send") {
      if (!salt) return jsonResponse(503, { ok: false, why: "not_configured" });
      const parsed = await readJsonBody(request);
      if (parsed.error) return jsonResponse(parsed.error, { ok: false, why: parsed.why });
      const d = parsed.data;
      const install = d.v === 1 ? checkInstall(d.install) : null;
      const chars = d.chars === undefined ? [] : d.chars;
      const off = d.off === undefined ? [] : d.off;
      const seen = d.seen === undefined ? [] : d.seen;
      if (!install || !Array.isArray(chars) || !Array.isArray(off) || !Array.isArray(seen)) {
        return jsonResponse(400, { ok: false, why: "bad_body" });
      }

      const installHash = await sha256Hex(salt, install);
      const today = utcDay(nowSec);
      const counts = await store.countToday(installHash, today);
      if (counts.sends >= MAX_SENDS_PER_DAY) {
        return jsonResponse(429, { ok: false, why: "rate_limit" });
      }

      for (const raw of off) {
        const o = checkOffEntry(raw);
        if (o) {
          await store.removeName({ realm: o.realm, faction: o.faction, key: o.key, addedBy: installHash });
        }
      }

      let ownedCount = await store.countInstallNames(installHash);
      const takenOff = [];
      for (const raw of chars) {
        const c = checkCharEntry(raw);
        if (!c) continue;
        const rem = await store.isRemoved(c.realm, c.key);
        if (rem) {
          if (rem.why === "strike") continue;
          if (!c.relist || rem.by_install !== installHash) {
            if (takenOff.length < MAX_CHARS_PER_INSTALL) {
              takenOff.push({ name: c.name, realm: c.realm, faction: c.faction });
            }
            continue;
          }
          if (ownedCount >= MAX_CHARS_PER_INSTALL) continue;
          await store.clearRemoved({ realm: c.realm, key: c.key });
        }
        const res = await store.upsertName({
          realm: c.realm,
          faction: c.faction,
          key: c.key,
          name: c.name,
          role: c.role,
          confirmedDay: today,
          addedBy: installHash,
          canAdd: ownedCount < MAX_CHARS_PER_INSTALL,
        });
        if (res?.gained) ownedCount += 1;
      }

      const seenLimit = Math.min(seen.length, MAX_SEEN_PER_SEND, Math.max(0, MAX_SEEN_PER_DAY - counts.seen));
      let seenUsed = 0;
      for (let i = 0; i < seen.length && seenUsed < seenLimit; i++) {
        const s = checkSeenEntry(seen[i]);
        if (!s) continue;
        seenUsed += 1;
        await store.markSeen({ realm: s.realm, faction: s.faction, key: s.key, at: s.at, place: s.place });
      }

      await store.recordSend(installHash, today, seenUsed);
      return jsonResponse(200, takenOff.length > 0 ? { ok: true, taken_off: takenOff } : { ok: true });
    }

    return jsonResponse(404, { ok: false, why: "not_found" });
  };
}

import {
  ALLOWED_TAKEOFF_ORIGIN,
  MAX_BODY_BYTES,
  MAX_CHARS_PER_INSTALL,
  MAX_COUNTER_ENTRIES,
  MAX_DAILY_NEW_NAMES,
  MAX_DAILY_WRITES,
  MAX_FEEDBACK_PER_HOUR,
  MAX_NEW_NAMES_PER_ADDR_DAY,
  MAX_SEEN_PER_DAY,
  MAX_SEEN_PER_SEND,
  MAX_SENDS_PER_ADDR_HOUR,
  MAX_SENDS_PER_DAY,
  MAX_TAKEOFF_PER_HOUR,
  checkCharEntry,
  checkFeedback,
  checkInstall,
  checkName,
  checkOffEntry,
  checkRealm,
  checkSeenEntry,
  nameKey,
  utcDay,
} from "./check.js";
import { MAX_CHANNEL_ENTRIES, checkChannelEntry } from "./channels.js";
import { checkServerEntries } from "./servers.js";
import { isOlder, latestHelper, parseVersion } from "./version.js";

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
    // no-store: Cloudflare's cache would otherwise keep some answers by its own rules.
    headers: { "content-type": "application/json", "cache-control": "no-store", ...extraHeaders },
  });
}

// Posts one message to the private Discord channel. The webhook address is a secret: never log it,
// or an error that might quote it.
async function forwardFeedback(fetcher, webhook, { ver, text }) {
  try {
    const res = await fetcher(webhook, {
      method: "POST",
      headers: { "content-type": "application/json" },
      body: JSON.stringify({ content: `Feedback (Wuber ${ver})\n${text}`, allowed_mentions: { parse: [] } }),
      signal: AbortSignal.timeout(10000),
    });
    if (res.ok) return true;
    console.error(`feedback forward failed: ${res.status}`);
  } catch {
    console.error("feedback forward failed");
  }
  return false;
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

/** Normalize IPv4 or IPv6 address (grouping IPv6 to /64 prefix); fallback to "unknown". */
export function normalizeAddressKey(rawIp) {
  if (typeof rawIp !== "string") return "unknown";
  const s = rawIp.trim().split("%")[0];
  if (!s) return "unknown";
  if (!s.includes(":")) return s;

  const halves = s.toLowerCase().split("::");
  if (halves.length > 2) return "unknown";
  const left = halves[0] ? halves[0].split(":") : [];
  let right = halves.length === 2 && halves[1] ? halves[1].split(":") : [];

  if (right.length > 0 && right[right.length - 1].includes(".")) {
    const v4 = right[right.length - 1];
    const parts = v4.split(".");
    if (parts.length !== 4) return "unknown";
    const nums = parts.map((p) => Number(p));
    if (nums.some((n) => !Number.isInteger(n) || n < 0 || n > 255)) return "unknown";
    const h1 = ((nums[0] << 8) | nums[1]).toString(16);
    const h2 = ((nums[2] << 8) | nums[3]).toString(16);
    right = [...right.slice(0, -1), h1, h2];
  } else if (halves.length === 1 && left.length > 0 && left[left.length - 1].includes(".")) {
    const v4 = left[left.length - 1];
    const parts = v4.split(".");
    if (parts.length !== 4) return "unknown";
    const nums = parts.map((p) => Number(p));
    if (nums.some((n) => !Number.isInteger(n) || n < 0 || n > 255)) return "unknown";
    const h1 = ((nums[0] << 8) | nums[1]).toString(16);
    const h2 = ((nums[2] << 8) | nums[3]).toString(16);
    left.splice(left.length - 1, 1, h1, h2);
  }

  const missing = 8 - (left.length + right.length);
  if (halves.length === 1 && missing !== 0) return "unknown";
  if (halves.length === 2 && missing < 1) return "unknown";
  const full = [...left, ...Array(Math.max(0, missing)).fill("0"), ...right].map((h) => h.padStart(4, "0"));
  if (full.length !== 8) return "unknown";

  if (
    full[0] === "0000" &&
    full[1] === "0000" &&
    full[2] === "0000" &&
    full[3] === "0000" &&
    full[4] === "0000" &&
    full[5] === "ffff"
  ) {
    const hi = parseInt(full[6], 16);
    const lo = parseInt(full[7], 16);
    return `${(hi >> 8) & 255}.${hi & 255}.${(lo >> 8) & 255}.${lo & 255}`;
  }

  return `${full[0]}:${full[1]}:${full[2]}:${full[3]}::/64`;
}

function checkWindowLimit(counters, key, hour, max, maxEntries = MAX_COUNTER_ENTRIES) {
  if (counters.size >= maxEntries) {
    for (const [k, v] of counters) {
      if (v.hour !== hour) counters.delete(k);
    }
  }
  const rec = counters.get(key);
  if (rec) {
    if (rec.hour !== hour) {
      counters.delete(key);
      counters.set(key, { hour, count: 1 });
      return true;
    }
    if (rec.count >= max) return false;
    rec.count += 1;
    return true;
  }
  while (counters.size >= maxEntries) {
    const oldestKey = counters.keys().next().value;
    if (oldestKey === undefined) break;
    counters.delete(oldestKey);
  }
  counters.set(key, { hour, count: 1 });
  return true;
}

/** Create the Worker fetch handler for write routes. */
export function createHandler({
  store,
  env = {},
  now = () => Math.floor(Date.now() / 1000),
  takeoffCounters = new Map(),
  sendCounters = new Map(),
  feedbackCounters = new Map(),
  fetcher = (url, init) => fetch(url, init),
  maxDailyWrites = MAX_DAILY_WRITES,
  maxDailyNewNames = MAX_DAILY_NEW_NAMES,
  maxNewNamesPerAddrDay = MAX_NEW_NAMES_PER_ADDR_DAY,
  maxCounterEntries = MAX_COUNTER_ENTRIES,
  onListsChanged = null,
}) {
  const salt = typeof env.INSTALL_SALT === "string" && env.INSTALL_SALT.length >= 16 ? env.INSTALL_SALT : null;

  // The write has already succeeded: a failed rebuild is left to the cron.
  async function listsChanged(ctx) {
    if (!onListsChanged) return;
    try {
      await onListsChanged(ctx);
    } catch {
      console.error("list rebuild failed");
    }
  }

  return async function handle(request, ctx) {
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

    if (path === "/v1/helper/latest" && method === "GET") {
      const info = latestHelper(env);
      if (!info) return jsonResponse(404, { ok: false, why: "not_found" });
      return jsonResponse(200, info, { "cache-control": "public, max-age=300" });
    }

    if (method !== "POST") {
      return jsonResponse(404, { ok: false, why: "not_found" });
    }

    if (path === "/v1/takeoff") {
      if (request.headers.get("origin") !== ALLOWED_TAKEOFF_ORIGIN) {
        return jsonResponse(403, { ok: false, why: "bad_origin" });
      }
      const ct = (request.headers.get("content-type") || "").toLowerCase();
      if (!ct.startsWith("application/json")) {
        return jsonResponse(403, { ok: false, why: "bad_content_type" });
      }
      const secFetchSite = request.headers.get("sec-fetch-site");
      if (secFetchSite !== null && secFetchSite !== "same-site") {
        return jsonResponse(403, { ok: false, why: "bad_fetch_site" });
      }
      const cors = takeoffCorsHeaders();
      if (!salt) return jsonResponse(503, { ok: false, why: "not_configured" }, cors);
      const addrHash = await sha256Hex(salt, normalizeAddressKey(request.headers.get("cf-connecting-ip")));
      if (env.TAKEOFF_LIMITER?.limit) {
        const res = await env.TAKEOFF_LIMITER.limit({ key: addrHash });
        if (!res.success) return jsonResponse(429, { ok: false, why: "rate_limit" }, cors);
      }
      if (!checkWindowLimit(takeoffCounters, addrHash, Math.floor(nowSec / 3600), MAX_TAKEOFF_PER_HOUR, maxCounterEntries)) {
        return jsonResponse(429, { ok: false, why: "rate_limit" }, cors);
      }
      const parsed = await readJsonBody(request);
      if (parsed.error) return jsonResponse(parsed.error, { ok: false, why: parsed.why }, cors);
      const name = checkName(parsed.data.name);
      const realm = checkRealm(parsed.data.realm);
      if (!name || !realm) return jsonResponse(400, { ok: false, why: "bad_body" }, cors);
      await store.removeBothFactions({ realm, key: nameKey(name), why: "site", at: nowSec, today: utcDay(nowSec) });
      await listsChanged(ctx);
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
      await listsChanged(ctx);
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
      await listsChanged(ctx);
      return jsonResponse(200, { ok: true });
    }

    if (path === "/v1/feedback") {
      if (!salt || !env.FEEDBACK_WEBHOOK) return jsonResponse(503, { ok: false, why: "not_configured" });
      const addrHash = await sha256Hex(salt, normalizeAddressKey(request.headers.get("cf-connecting-ip")));
      if (!checkWindowLimit(feedbackCounters, addrHash, Math.floor(nowSec / 3600), MAX_FEEDBACK_PER_HOUR, maxCounterEntries)) {
        return jsonResponse(429, { ok: false, why: "rate_limit" });
      }
      const parsed = await readJsonBody(request);
      if (parsed.error) return jsonResponse(parsed.error, { ok: false, why: parsed.why });
      const feedback = checkFeedback(parsed.data);
      if (!feedback) return jsonResponse(400, { ok: false, why: "bad_body" });
      if (!(await forwardFeedback(fetcher, env.FEEDBACK_WEBHOOK, feedback))) {
        return jsonResponse(502, { ok: false, why: "forward_failed" });
      }
      return jsonResponse(200, { ok: true });
    }

    if (path === "/v1/send") {
      if (!salt) return jsonResponse(503, { ok: false, why: "not_configured" });
      const addrHash = await sha256Hex(salt, normalizeAddressKey(request.headers.get("cf-connecting-ip")));
      if (env.SEND_LIMITER?.limit) {
        const res = await env.SEND_LIMITER.limit({ key: addrHash });
        if (!res.success) return jsonResponse(429, { ok: false, why: "rate_limit" });
      }
      if (!checkWindowLimit(sendCounters, addrHash, Math.floor(nowSec / 3600), MAX_SENDS_PER_ADDR_HOUR, maxCounterEntries)) {
        return jsonResponse(429, { ok: false, why: "rate_limit" });
      }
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
      const offEntries = [];
      for (const raw of off) {
        const o = checkOffEntry(raw);
        if (o) offEntries.push(o);
      }
      const charEntries = [];
      for (const raw of chars) {
        const c = checkCharEntry(raw);
        if (c) charEntries.push(c);
      }
      const seenEntries = [];
      for (let i = 0; i < seen.length && seenEntries.length < MAX_SEEN_PER_SEND; i++) {
        const s = checkSeenEntry(seen[i], nowSec);
        if (s) seenEntries.push(s);
      }

      const version = parseVersion(request.headers.get("x-wuber-helper"));
      const minVersion = parseVersion(env.HELPER_MIN_VERSION);
      // Too old: the upload is answered as fine, so the app does not retry, but nothing new is stored.
      const dropped = minVersion !== null && (version === null || isOlder(version, minVersion));
      try {
        await store.countVersion({ day: today, version: version ?? "none", dropped });
      } catch {
        console.error("version count failed");
      }
      const info = latestHelper(env);
      const update = info && (version === null || isOlder(version, info.latest)) ? { update: info } : {};
      // Taking a name off always works, whatever the version.
      if (dropped && offEntries.length === 0) return jsonResponse(200, { ok: true, ...update });

      const res = await store.applySend({
        installHash,
        addrHash,
        today,
        nowSec,
        off: offEntries,
        chars: dropped ? [] : charEntries,
        seen: dropped ? [] : seenEntries,
        maxChars: MAX_CHARS_PER_INSTALL,
        maxDailyWrites,
        maxDailyNewNames,
        maxNewNamesPerAddrDay,
        maxSendsPerDay: MAX_SENDS_PER_DAY,
        maxSeenPerDay: MAX_SEEN_PER_DAY,
      });
      // Which channel names work, per world. Never worth failing the send for.
      if (!dropped && !res.rateLimited && !res.dailyBudget && Array.isArray(d.channels)) {
        const entries = d.channels.slice(0, MAX_CHANNEL_ENTRIES).map(checkChannelEntry).filter(Boolean);
        if (entries.length > 0) {
          try {
            await store.saveChannels({ installHash, entries, at: nowSec });
          } catch {
            console.error("channel report not saved");
          }
        }
      }
      // Which realm type a numeric server id is, as this install says. Never worth failing the send for.
      if (!dropped && !res.rateLimited && !res.dailyBudget && Array.isArray(d.servers)) {
        const entries = checkServerEntries(d.servers);
        if (entries.length > 0) {
          try {
            await store.saveServers({ installHash, entries, at: nowSec });
          } catch {
            console.error("server claims not saved");
          }
        }
      }
      await listsChanged(ctx);
      if (res.rateLimited) {
        return jsonResponse(429, res.offApplied ? { ok: false, why: "rate_limit", off_applied: true } : { ok: false, why: "rate_limit" });
      }
      if (res.dailyBudget) {
        return jsonResponse(429, res.offApplied ? { ok: false, why: "daily_budget", off_applied: true } : { ok: false, why: "daily_budget" });
      }
      return jsonResponse(200, {
        ok: true,
        ...(res.takenOff.length > 0 ? { taken_off: res.takenOff } : {}),
        ...(res.takeoffAsked?.length > 0 ? { takeoff_asked: res.takeoffAsked } : {}),
        ...update,
      });
    }

    return jsonResponse(404, { ok: false, why: "not_found" });
  };
}

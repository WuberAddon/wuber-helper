export const REALMS = Object.freeze([
  "EU-PvE",
  "EU-PvP",
  "EU-RP",
  "EU-RPPvP",
  "EU-HC",
  "US-PvE",
  "US-PvP",
  "US-RP",
  "US-RPPvP",
  "US-HC",
]);

export const FACTIONS = Object.freeze(["H", "A"]);
export const ROLES = Object.freeze(["d", "r", "c"]);

export const MAX_BODY_BYTES = 16384;
export const MAX_CHARS_PER_INSTALL = 50;
export const MAX_SENDS_PER_DAY = 60;
export const MAX_SENDS_PER_ADDR_HOUR = 60;
/** Rows a day for everything; after that only names already listed are refreshed, from the reserve. 46,000 in all; D1 counts about half as many again and stops at 100,000. */
export const MAX_DAILY_WRITES = 40000;
export const DAILY_REFRESH_RESERVE = 6000;
/** The same two parts for one address. */
export const MAX_WRITES_PER_ADDR_DAY = 2000;
export const ADDR_REFRESH_RESERVE = 1000;
export const MAX_DAILY_NEW_NAMES = 5000;
export const MAX_NEW_NAMES_PER_ADDR_DAY = 100;
export const MAX_COUNTER_ENTRIES = 5000;
export const MAX_SEEN_PER_DAY = 1000;
export const MAX_SEEN_PER_SEND = 200;
export const MAX_SEEN_FUTURE_SKEW_SEC = 600;
export const SEEN_WINDOW_SEC = 30 * 86400;
export const MAX_SEEN_PLACE = 100000;
export const MAX_TAKEOFF_PER_HOUR = 5;
export const MAX_TAKEOFF_PER_ADDR_DAY = 10;
export const TAKEOFF_RELIST_COOLDOWN_SEC = 86400;
export const MAX_FORGET_PER_HOUR = 10;
export const MAX_STRIKE_FAILS_PER_HOUR = 10;
export const MIN_ADMIN_TOKEN_LEN = 24;
export const MAX_FEEDBACK_PER_HOUR = 5;
export const MAX_FEEDBACK_CHARS = 500;
export const ALLOWED_TAKEOFF_ORIGIN = "https://wuber.io";

const REALM_SET = new Set(REALMS);
const FACTION_SET = new Set(FACTIONS);
const ROLE_SET = new Set(ROLES);
const NAME_RE = /^[\p{L}][\p{L}'-]* [\p{L}][\p{L}'-]*$/u;
const INSTALL_RE = /^[0-9a-f]{32}$/;
const FEEDBACK_ID_RE = /^[0-9]{1,20}-[0-9]{1,20}$/;
const FEEDBACK_VER_RE = /^(?=.{1,20}$)[0-9]+(\.[0-9]+)*$/;

/**
 * Validate a feedback body. Line breaks and tabs become spaces, other control characters are
 * removed, and the text is cut to the cap. Returns { ver, text } or null.
 */
export function checkFeedback(d) {
  if (d.v !== 1 || !checkInstall(d.install)) return null;
  if (typeof d.id !== "string" || !FEEDBACK_ID_RE.test(d.id)) return null;
  if (!Number.isInteger(d.at) || d.at < 0) return null;
  if (typeof d.ver !== "string" || !FEEDBACK_VER_RE.test(d.ver)) return null;
  if (typeof d.text !== "string") return null;
  const clean = d.text.replace(/[\r\n\t]+/g, " ").replace(/[\p{Cc}\p{Cf}]/gu, "").trim();
  const text = Array.from(clean).slice(0, MAX_FEEDBACK_CHARS).join("");
  return text ? { ver: d.ver, text } : null;
}

/** Validate a two-word character name (max 40 chars); return it or null. */
export function checkName(v) {
  if (typeof v !== "string" || v.length === 0 || v.length > 40) return null;
  return NAME_RE.test(v) ? v : null;
}

/** Lowercase comparison key for a validated character name. */
export function nameKey(name) {
  return name.toLowerCase();
}

export function checkRealm(v) {
  return typeof v === "string" && REALM_SET.has(v) ? v : null;
}

export function checkFaction(v) {
  return typeof v === "string" && FACTION_SET.has(v) ? v : null;
}

export function checkRole(v) {
  return typeof v === "string" && ROLE_SET.has(v) ? v : null;
}

export function checkInstall(v) {
  if (typeof v !== "string") return null;
  const low = v.toLowerCase();
  return INSTALL_RE.test(low) ? low : null;
}

export function checkCharEntry(entry) {
  if (!entry || typeof entry !== "object" || Array.isArray(entry)) return null;
  const name = checkName(entry.name);
  const realm = checkRealm(entry.realm);
  const faction = checkFaction(entry.faction);
  const role = checkRole(entry.role);
  if (!name || !realm || !faction || !role) return null;
  if (entry.relist !== undefined && typeof entry.relist !== "boolean") return null;
  return { name, key: nameKey(name), realm, faction, role, relist: entry.relist === true };
}

export function checkOffEntry(entry) {
  if (!entry || typeof entry !== "object" || Array.isArray(entry)) return null;
  const name = checkName(entry.name);
  const realm = checkRealm(entry.realm);
  const faction = checkFaction(entry.faction);
  if (!name || !realm || !faction) return null;
  if (entry.owner_off !== undefined && typeof entry.owner_off !== "boolean") return null;
  return { name, key: nameKey(name), realm, faction, owner_off: entry.owner_off === true };
}

export function checkSeenEntry(entry, nowSec) {
  if (!entry || typeof entry !== "object" || Array.isArray(entry)) return null;
  const name = checkName(entry.name);
  const realm = checkRealm(entry.realm);
  const faction = checkFaction(entry.faction);
  const at = entry.at;
  const place = entry.place === undefined ? 0 : entry.place;
  if (!name || !realm || !faction) return null;
  if (!Number.isInteger(at) || at < 0) return null;
  let seenAt = at;
  if (typeof nowSec === "number") {
    if (at > nowSec + MAX_SEEN_FUTURE_SKEW_SEC) return null;
    if (at < Math.max(0, nowSec - SEEN_WINDOW_SEC)) return null;
    if (seenAt > nowSec) seenAt = nowSec;
  }
  if (!Number.isInteger(place) || place < 0 || place > MAX_SEEN_PLACE) return null;
  return { name, key: nameKey(name), realm, faction, at: seenAt, place };
}

export function utcDay(epochSec) {
  return Math.floor(epochSec / 86400);
}

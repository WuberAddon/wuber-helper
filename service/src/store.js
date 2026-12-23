export const OWNERSHIP_DAYS = 7;
export const SITE_ASK_TTL_SEC = OWNERSHIP_DAYS * 86400;
/** A removal of a listing nobody confirmed lately: as long as a listing itself holds a name. */
export const SITE_UNOWNED_TTL_SEC = OWNERSHIP_DAYS * 86400;
/** A sign-off ("Remove it") by the install that listed the name. */
export const SIGN_OFF_TTL_SEC = OWNERSHIP_DAYS * 86400;
/** A removal of a name that was not on any list. */
export const UNLISTED_HOLD_SEC = 12 * 3600;
/** On a busy day a driver's "last heard" time moves in steps of this many seconds. */
export const BUSY_SEEN_STEP_SEC = 600;
export const LEGACY_SITE_WHY = Object.freeze(
  new Set(["site", "site_2", "site_final", "site_relisted", "site_relisted_1", "site_relisted_2"]),
);

/** The same character on the other side. */
export const otherSide = (faction) => (faction === "H" ? "A" : "H");

/** How long a removal keeps other installs from listing the name. */
function holdSec(rem) {
  if (rem.why === "strike" || LEGACY_SITE_WHY.has(rem.why)) return Infinity;
  if (rem.why === "site_ask") return SITE_ASK_TTL_SEC;
  if (rem.why === "site_unowned") return rem.by_install ? SITE_UNOWNED_TTL_SEC : UNLISTED_HOLD_SEC;
  return rem.why === "owner_off" ? SIGN_OFF_TTL_SEC : 0;
}

/**
 * What a removal says to an install that sends the name.
 * list: the name may be listed. ask: the player is asked whether to keep it listed.
 * row: the entry as it stands. Another install's sign-off never holds up an entry that still stands.
 */
export function removalAnswer({ rem, row, installHash, nowSec, relist }) {
  if (!rem || (rem.why === "owner_off" && row?.added_by === installHash)) return { list: true, ask: false };
  const own = rem.why !== "strike" && Boolean(rem.by_install) && rem.by_install === installHash;
  if (own) {
    if (LEGACY_SITE_WHY.has(rem.why)) return { list: relist === true, ask: relist !== true };
    return { list: true, ask: rem.why === "site_ask" };
  }
  const over = nowSec - rem.at >= holdSec(rem);
  return { list: over, ask: over && rem.why === "owner_off" };
}

/** A sign-off counts only from the install whose listing stands or was just taken off by the website. */
export function maySignOff({ row, rem, installHash }) {
  if (row?.added_by === installHash) return true;
  return Boolean(rem) && rem.by_install === installHash && rem.why !== "strike" && rem.why !== "owner_off";
}

/** The row belongs to another install that confirmed it lately. */
export const heldByOther = (row, installHash, today) =>
  Boolean(row) && row.added_by !== installHash && row.confirmed_day >= today - OWNERSHIP_DAYS;

/**
 * What the day's write counts still allow.
 * all: anything. refresh: only names this install already lists. none: only removals.
 */
export function writeShare({ dayRows, addrRows, maxDailyWrites, refreshReserve, maxWritesPerAddrDay, addrRefreshReserve }) {
  const dayFull = dayRows >= maxDailyWrites;
  const addrFull = addrRows >= maxWritesPerAddrDay;
  if (dayRows >= maxDailyWrites + refreshReserve || addrRows >= maxWritesPerAddrDay + addrRefreshReserve) {
    return { share: "none", dayFull };
  }
  return { share: dayFull || addrFull ? "refresh" : "all", dayFull };
}

const REQUIRED_METHODS = [
  "applySend",
  "upsertName",
  "markSeen",
  "removeName",
  "removeBothFactions",
  "clearRemoved",
  "forgetInstall",
  "isRemoved",
  "countToday",
  "recordSend",
  "countInstallNames",
  "hasName",
  "dropOlderThan",
  "countVersion",
  "saveChannels",
  "saveServers",
  "checkTakeoffDaily",
  "recordBudgetWrites",
];

/** Verify a store implementation provides every required method. */
export function assertStore(store) {
  if (!store || typeof store !== "object") {
    throw new Error("Store must be an object");
  }
  for (const m of REQUIRED_METHODS) {
    if (typeof store[m] !== "function") {
      throw new Error(`Store missing method: ${m}`);
    }
  }
  return store;
}

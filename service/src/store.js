export const OWNERSHIP_DAYS = 7;
export const SITE_ASK_TTL_SEC = OWNERSHIP_DAYS * 86400;
export const SITE_UNOWNED_TTL_SEC = 30 * 86400;
export const LEGACY_SITE_WHY = Object.freeze(
  new Set(["site", "site_2", "site_final", "site_relisted", "site_relisted_1", "site_relisted_2"]),
);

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

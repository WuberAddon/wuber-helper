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

export const DEFAULT_HELPER_URL = "https://wuber.io/helper/";

const VERSION_RE = /^\d{1,3}\.\d{1,3}\.\d{1,3}$/;

/** Return a plain x.y.z version string, or null for anything else. */
export function parseVersion(value) {
  const s = typeof value === "string" ? value.trim() : "";
  return VERSION_RE.test(s) ? s : null;
}

/** True when version a is lower than version b; both must come from parseVersion. */
export function isOlder(a, b) {
  const x = a.split(".").map(Number);
  const y = b.split(".").map(Number);
  for (let i = 0; i < 3; i++) {
    if (x[i] !== y[i]) return x[i] < y[i];
  }
  return false;
}

/** The latest Helper and its download page from the config vars, or null when not set. */
export function latestHelper(env) {
  const latest = parseVersion(env.HELPER_LATEST);
  return latest ? { latest, url: env.HELPER_URL || DEFAULT_HELPER_URL } : null;
}

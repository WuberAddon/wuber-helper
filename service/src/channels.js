import { checkFaction, checkRealm } from "./check.js";

/** Only names Wuber makes itself: no spaces, so never a character name, and nothing else a saved file may hold. */
const CHANNEL_RE = /^Wuber[A-Za-z0-9]{1,16}$/i;

export const MAX_CHANNEL_ENTRIES = 16;
export const MAX_DEAD_NAMES = 12;
/** A report counts towards a list this long after it was sent. */
export const CHANNEL_WINDOW_SEC = 6 * 3600;
/** A report is deleted after this long. */
export const CHANNEL_KEEP_SEC = 7 * 86400;
/** An unchanged report is written again at most this often. */
export const CHANNEL_REFRESH_SEC = 3600;
/** The newest reports read for one list. */
export const MAX_REPORTS_PER_LIST = 500;

const isName = (v) => typeof v === "string" && CHANNEL_RE.test(v);

/** Validate one { realm, faction, live?, dead? } of a send; null when it says nothing usable. */
export function checkChannelEntry(entry) {
  if (!entry || typeof entry !== "object" || Array.isArray(entry)) return null;
  const realm = checkRealm(entry.realm);
  const faction = checkFaction(entry.faction);
  if (!realm || !faction) return null;
  const live = isName(entry.live) ? entry.live : "";
  const dead = new Set();
  for (const raw of Array.isArray(entry.dead) ? entry.dead : []) {
    if (dead.size >= MAX_DEAD_NAMES) break;
    if (isName(raw) && raw.toLowerCase() !== live.toLowerCase()) dead.add(raw.toLowerCase());
  }
  return live || dead.size > 0 ? { realm, faction, live, dead: [...dead] } : null;
}

/**
 * What one list says about its world's channel, from one report per install ({ live, dead: "a,b", at }).
 * The live name needs more than half of those who name one; a dead name needs two installs, and more than call it live.
 * made is when the newest report behind what is said was sent. Null when there is nothing to say.
 */
export function aggregateChannels(rows) {
  const lives = new Map();
  const deads = new Map();
  let voters = 0;
  const vote = (map, name, at) => {
    const key = name.toLowerCase();
    const v = map.get(key) || { name, count: 0, at: 0 };
    v.count += 1;
    if (at >= v.at) Object.assign(v, { name, at });
    map.set(key, v);
  };
  for (const row of rows) {
    if (row.live) {
      voters += 1;
      vote(lives, row.live, row.at);
    }
    for (const name of row.dead ? row.dead.split(",") : []) vote(deads, name, row.at);
  }
  const dead = [...deads.entries()]
    .filter(([key, v]) => v.count >= 2 && v.count > (lives.get(key)?.count || 0))
    .sort(([a, x], [b, y]) => y.count - x.count || y.at - x.at || (a < b ? -1 : 1))
    .slice(0, MAX_DEAD_NAMES);
  const live = [...lives.entries()].find(([key, v]) => v.count * 2 > voters && !dead.some(([d]) => d === key));
  if (!live && dead.length === 0) return null;
  const made = Math.max(live ? live[1].at : 0, ...dead.map(([, v]) => v.at));
  return { ...(live ? { live: live[1].name } : {}), dead: dead.map(([key]) => key), made };
}

import { ALLOWED_TAKEOFF_ORIGIN } from "./check.js";

/** Cloudflare's cache and the browser may answer again for this long. */
export const DOWNLOADS_CACHE_CONTROL = "public, max-age=300";
/** The counts live in one row of `lists` (no realm has this name), like the server table. */
const SAVED = ["__downloads__", "-"];

export const FETCH_TIMEOUT_MS = 8000;
/** Growth believed at once: 2% (at least 500) plus 5% for each day since the last good count, 50% at most. */
const STEP_SHARE = 0.02;
const STEP_MIN = 500;
const DAY_SHARE = 0.05;
const MAX_SHARE = 0.5;
/** A bigger jump counts once this many good readings in a row agree on it, and far more when it at least doubles. */
export const JUMP_RUNS = 6;
export const DOUBLE_RUNS = 48;
const DAY_MS = 86400000;
const SLOT_MS = 900000;

const isCount = (n) => typeof n === "number" && Number.isSafeInteger(n) && n > 0;

function curseforgeCount(text) {
  return JSON.parse(text)?.downloads?.total;
}

function wagoCount(text) {
  const tag = /<script[^>]{0,200}data-page="app"[^>]{0,200}>/.exec(text);
  if (!tag) return null;
  const from = tag.index + tag[0].length;
  const to = text.indexOf("</script>", from);
  return to < 0 ? null : JSON.parse(text.slice(from, to))?.props?.metadata?.download_count;
}

/** The zips of the addon's own releases (vX.Y.Z). One count that makes no sense spoils the whole answer. */
function githubCount(text) {
  let sum = 0;
  for (const rel of JSON.parse(text)) {
    if (!/^v?\d+\.\d+\.\d+$/.test(rel.tag_name)) continue;
    for (const a of rel.assets) {
      if (!String(a.name).toLowerCase().endsWith(".zip")) continue;
      if (a.download_count !== 0 && !isCount(a.download_count)) return null;
      sum += a.download_count;
    }
  }
  return sum;
}

/** floor: the count on 2 January 2027, used until the first good answer. */
export const FLOOR_AT = Date.UTC(2027, 0, 2, 13, 30);
export const SOURCES = Object.freeze({
  curseforge: { url: "https://api.cfwidget.com/1813140", maxBytes: 1000000, floor: 1843987, count: curseforgeCount },
  wago: { url: "https://addons.wago.io/addons/wuber", maxBytes: 1000000, floor: 2992, count: wagoCount },
  github: { url: "https://api.github.com/repos/WuberAddon/wuber/releases?per_page=100", maxBytes: 4000000, floor: 2324, count: githubCount },
});

/** One source per cron run: CurseForge every 30 minutes, Wago and GitHub once an hour. */
const SLOTS = ["curseforge", "wago", "curseforge", "github"];
export const sourceFor = (nowMs) => SLOTS[Math.floor(nowMs / SLOT_MS) % SLOTS.length];

/** The saved row as { name: { n, at, jump?, runs? } }. Anything unusable in it becomes the floor. */
export function readCounts(body, sources = SOURCES, floorAt = FLOOR_AT) {
  let saved = null;
  try {
    saved = JSON.parse(body);
  } catch {
    // No row yet.
  }
  const out = {};
  for (const [name, { floor }] of Object.entries(sources)) {
    const s = saved?.[name];
    const good = isCount(s?.n) && isCount(s.at) && s.n >= floor;
    out[name] = good ? { n: s.n, at: s.at } : { n: floor, at: floorAt };
    if (good && isCount(s.jump) && isCount(s.runs)) Object.assign(out[name], { jump: s.jump, runs: s.runs });
  }
  return out;
}

const step = (n, share) => Math.max(STEP_MIN, Math.floor(n * share));

/** What one reading makes of a source's last good count. Never lower; a jump waits until enough readings agree. */
export function nextCount(last, n, nowMs) {
  const keep = { n: last.n, at: last.at };
  // A reading below the last good one is no proof of a jump either: the waiting one is dropped.
  if (n < last.n) return keep;
  const days = Math.max(0, nowMs - last.at) / DAY_MS;
  if (n - last.n <= step(last.n, Math.min(MAX_SHARE, STEP_SHARE + DAY_SHARE * days))) return { n, at: nowMs };
  const agrees = last.jump && n >= last.jump && n - last.jump <= step(last.jump, STEP_SHARE);
  const runs = agrees ? last.runs + 1 : 1;
  if (runs >= (n >= last.n * 2 ? DOUBLE_RUNS : JUMP_RUNS)) return { n, at: nowMs };
  return { ...keep, jump: n, runs };
}

/** The body as text, or null when it is longer than maxBytes. */
async function readCapped(res, maxBytes) {
  const decoder = new TextDecoder();
  const reader = res.body.getReader();
  let text = "";
  let size = 0;
  for (;;) {
    const { done, value } = await reader.read();
    if (done) return text + decoder.decode();
    size += value.byteLength;
    if (size > maxBytes) {
      await reader.cancel();
      return null;
    }
    text += decoder.decode(value, { stream: true });
  }
}

/** One source's count now, or null. Only a whole number ever leaves this function. */
export async function fetchCount(source, fetcher = (url, init) => fetch(url, init), timeoutMs = FETCH_TIMEOUT_MS) {
  const stop = new AbortController();
  let timer;
  const late = new Promise((resolve) => {
    timer = setTimeout(() => {
      stop.abort();
      resolve(null);
    }, timeoutMs);
  });
  const read = async () => {
    try {
      const res = await fetcher(source.url, { headers: { "user-agent": "download-count/1.0" }, signal: stop.signal });
      if (res.status !== 200) {
        await res.body?.cancel();
        return null;
      }
      const text = await readCapped(res, source.maxBytes);
      const n = text === null ? null : source.count(text);
      return isCount(n) ? n : null;
    } catch {
      return null;
    }
  };
  try {
    return await Promise.race([read(), late]);
  } finally {
    clearTimeout(timer);
  }
}

/** The cron's share: asks this run's source and saves what changed (one row). Never throws. */
export async function updateDownloads({ listStore, nowMs = Date.now(), fetcher, timeoutMs, sources = SOURCES }) {
  const name = sourceFor(nowMs);
  try {
    const n = await fetchCount(sources[name], fetcher, timeoutMs);
    if (n === null) {
      console.error(`download count not read: ${name}`);
      return;
    }
    // A failed read must not be taken for "no row yet", so it ends the run here.
    const counts = readCounts((await listStore.getList(...SAVED))?.body, sources);
    const last = counts[name];
    counts[name] = nextCount(last, n, nowMs);
    if (counts[name].at !== nowMs) console.error(`download count held: ${name}`);
    if (JSON.stringify(counts[name]) === JSON.stringify(last)) return;
    await listStore.saveList(...SAVED, JSON.stringify(counts), Math.floor(nowMs / 1000), 0);
  } catch {
    console.error(`download count not saved: ${name}`);
  }
}

/** The Worker GET handler for /v1/downloads. It reads nothing about the visitor. */
export function createDownloadsHandler({ listStore, sources = SOURCES }) {
  const answer = (status, body, cache = "no-store") =>
    new Response(JSON.stringify(body), {
      status,
      headers: { "content-type": "application/json", "cache-control": cache, "access-control-allow-origin": ALLOWED_TAKEOFF_ORIGIN },
    });
  return async function handleDownloads(request) {
    if (request.method.toUpperCase() !== "GET" || new URL(request.url).search !== "") {
      return answer(404, { ok: false, why: "not_found" });
    }
    let counts;
    try {
      counts = Object.values(readCounts((await listStore.getList(...SAVED))?.body, sources));
    } catch {
      console.error("download count not loaded");
      return answer(503, { error: "no count yet" });
    }
    const total = counts.reduce((sum, c) => sum + c.n, 0);
    if (!isCount(total)) return answer(503, { error: "no count yet" });
    return answer(200, { total, at: Math.max(...counts.map((c) => c.at)) }, DOWNLOADS_CACHE_CONTROL);
  };
}

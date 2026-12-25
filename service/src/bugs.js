// POST /v1/bug: a player sends a bug report from https://wuber.io/bug/. It is stored for the maintainer only and is
// never served again by this Worker. Everything in it is untrusted text.
import { ALLOWED_TAKEOFF_ORIGIN as ALLOWED_ORIGIN, utcDay } from "./check.js";
import { normalizeAddressKey, sha256Hex } from "./routes.js";

export const MAX_BUG_BODY_BYTES = 512 * 1024;
export const MAX_REPORT_CHARS = 150000;
export const MAX_NOTE_CHARS = 1000;
export const MAX_BUGS_PER_ADDR_DAY = 20;
export const MAX_BUGS_PER_DAY = 1000;
export const MAX_BUG_BYTES_PER_DAY = 40e6;
/** The free plan's database holds 500 MB. */
export const MAX_BUG_BYTES = 400e6;
export const BUG_KEEP_DAYS = 60;

const HEAD_CHARS = 2000;
const VERDICT_LINES = 3;
const VERDICT_LINE_CHARS = 180;
const TITLE_RE = /^[^\w\n]{0,10}Wuber bug report\b/im;
const VERSION_RE = /^[^\w\n]{0,10}Wuber(?: bug report)?[^\w\n]{1,10}v?(\d{1,3}(?:\.\d{1,4}){1,3}(?:-[a-z0-9.]{1,12})?)/im;
const VERDICT_HEAD_RE = /^\W{0,10}verdicts?\b[^:]*:?\s*(.*)$/i;

/** Plain text: no control or invisible format characters, line breaks as \n. */
export function cleanText(v) {
  return v
    .replace(/\r\n?/g, "\n")
    .replace(/[^\P{Cc}\n\t]|\p{Cf}/gu, "")
    .toWellFormed()
    .trim();
}

function cut(text, max) {
  const chars = Array.from(text);
  return chars.length > max ? `${chars.slice(0, max - 3).join("")}...` : text;
}

/** What the notice says about a report: { version, verdict } ("" when it is not one of Wuber's reports). */
export function readReport(report) {
  const head = report.slice(0, HEAD_CHARS);
  const version = VERSION_RE.exec(head)?.[1] ?? "";
  if (!version && !TITLE_RE.test(head)) return { version: "", verdict: "", known: false };
  const lines = head.split("\n").map((s) => s.trim());
  const at = lines.findIndex((s) => VERDICT_HEAD_RE.test(s));
  let found;
  if (at >= 0) {
    found = [VERDICT_HEAD_RE.exec(lines[at])[1]];
    for (const s of lines.slice(at + 1)) {
      if (!s && found.some(Boolean)) break;
      found.push(s);
    }
  } else {
    found = lines.filter((s) => !TITLE_RE.test(s) && !VERSION_RE.test(s));
  }
  const verdict = found
    .filter((s) => /[\p{L}\p{N}]/u.test(s))
    .slice(0, VERDICT_LINES)
    .map((s) => cut(s, VERDICT_LINE_CHARS))
    .join("\n");
  return { version, verdict, known: true };
}

/** Validate a body. Returns { report, note } or { status, why }. */
export function checkBug(d) {
  if (!d || typeof d !== "object" || Array.isArray(d) || d.v !== 1) return { status: 400, why: "bad_body" };
  if (typeof d.report !== "string" || typeof d.note !== "string") return { status: 400, why: "bad_body" };
  if (d.report.length > MAX_REPORT_CHARS || d.note.length > MAX_NOTE_CHARS) return { status: 413, why: "too_large" };
  const report = cleanText(d.report);
  const note = cleanText(d.note);
  if (!report && !note) return { status: 400, why: "empty" };
  return { report, note };
}

/** The words of a stored report as Discord may show them: nothing pings, links or changes the look. */
function harmless(text) {
  return text.replace(/`/g, "'").replace(/@/g, "@\u200b").replace(/</g, "\u2039").replace(/:\/\//g, ": //");
}

export function bugNotice({ id, version, verdict, known }) {
  const first = `Bug report ${id} (${known ? `Wuber ${harmless(version || "?")}` : "words only"})`;
  return {
    content: verdict ? `${first}\n\`\`\`text\n${harmless(verdict)}\n\`\`\`` : first,
    allowed_mentions: { parse: [] },
    flags: 4,
  };
}

// The webhook address is a secret: never log it, or an error that might quote it.
async function tellDiscord(fetcher, webhook, message) {
  try {
    const res = await fetcher(webhook, {
      method: "POST",
      headers: { "content-type": "application/json" },
      body: JSON.stringify(message),
      signal: AbortSignal.timeout(10000),
    });
    if (!res.ok) console.error(`bug notice failed: ${res.status}`);
  } catch {
    console.error("bug notice failed");
  }
}

/** The body as text, or null as soon as it is over the limit. */
async function readBody(request, max) {
  if (Number(request.headers.get("content-length")) > max) return null;
  if (!request.body) return "";
  const decoder = new TextDecoder();
  let size = 0;
  let text = "";
  for await (const chunk of request.body) {
    size += chunk.byteLength;
    if (size > max) return null;
    text += decoder.decode(chunk, { stream: true });
  }
  return text + decoder.decode();
}

/** Create the handler for /v1/bug. store: createBugStore(), or null while the database is not set up. */
export function createBugHandler({
  store,
  env = {},
  now = () => Math.floor(Date.now() / 1000),
  fetcher = (url, init) => fetch(url, init),
}) {
  const salt = typeof env.INSTALL_SALT === "string" && env.INSTALL_SALT.length >= 16 ? env.INSTALL_SALT : null;

  return async function handleBug(request, ctx) {
    const method = request.method.toUpperCase();
    const headers = {
      "access-control-allow-origin": ALLOWED_ORIGIN,
      "access-control-allow-methods": "POST, OPTIONS",
      "access-control-allow-headers": "content-type",
      "access-control-max-age": "7200",
      "cache-control": "no-store",
      vary: "Origin",
    };
    const answer = (status, body, cors = true) =>
      new Response(JSON.stringify(body), {
        status,
        headers: { ...(cors ? headers : { "cache-control": "no-store" }), "content-type": "application/json" },
      });
    const refuse = (status, why, cors) => answer(status, { ok: false, why }, cors);

    if (method !== "POST" && method !== "OPTIONS") return refuse(404, "not_found", false);
    if (request.headers.get("origin") !== ALLOWED_ORIGIN) return refuse(403, "bad_origin", false);
    if (method === "OPTIONS") return new Response(null, { status: 204, headers });
    // Older browsers do not send this header.
    const site = request.headers.get("sec-fetch-site");
    if (site !== null && site !== "same-site") return refuse(403, "bad_fetch_site", false);
    if (!(request.headers.get("content-type") || "").toLowerCase().startsWith("application/json")) {
      return refuse(403, "bad_content_type", false);
    }
    if (env.BUG_INBOX !== "on") return refuse(503, "closed");
    if (!salt || !store) return refuse(503, "not_configured");

    try {
      const at = now();
      const day = utcDay(at);
      const sender = await sha256Hex(
        salt,
        `bug\0${day}\0${normalizeAddressKey(request.headers.get("cf-connecting-ip"))}`,
      );
      if (env.BUG_LIMITER?.limit && !(await env.BUG_LIMITER.limit({ key: sender })).success) {
        return refuse(429, "wait");
      }
      const text = await readBody(request, MAX_BUG_BODY_BYTES);
      if (text === null) return refuse(413, "too_large");
      let data = null;
      try {
        data = JSON.parse(text);
      } catch {
        // checkBug answers for it
      }
      const bug = checkBug(data);
      if (bug.status) return refuse(bug.status, bug.why);
      if (!(await store.countSender(sender, day, MAX_BUGS_PER_ADDR_DAY))) return refuse(429, "tomorrow");
      const about = readReport(bug.report);
      const id = await store.save(
        {
          at,
          version: about.version,
          // Words without a report: their start is for the maintainer's own list, the notice leaves them out.
          verdict: about.known ? about.verdict : cut(bug.report.split("\n", 1)[0], VERDICT_LINE_CHARS),
          note: bug.note,
          report: bug.report,
        },
        { maxPerDay: MAX_BUGS_PER_DAY, maxBytesPerDay: MAX_BUG_BYTES_PER_DAY },
      );
      if (id === null) return refuse(503, "full");
      if (env.FEEDBACK_WEBHOOK) {
        const told = tellDiscord(fetcher, env.FEEDBACK_WEBHOOK, bugNotice({ id, ...about }));
        if (ctx?.waitUntil) ctx.waitUntil(told);
        else await told;
      }
      return answer(200, { ok: true, id });
    } catch {
      // Never the error itself: it could quote the report.
      console.error("bug report not stored");
      return refuse(503, "not_stored");
    }
  };
}

/** The scheduled job's part: delete old reports and counts. Never fails the rest of the job. */
export async function pruneBugs({ store, now = () => Math.floor(Date.now() / 1000) }) {
  if (!store) return;
  try {
    await store.prune({ nowSec: now(), keepDays: BUG_KEEP_DAYS, maxBytes: MAX_BUG_BYTES });
  } catch {
    console.error("bug reports not cleared");
  }
}

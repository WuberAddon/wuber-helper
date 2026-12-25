import { utcDay } from "./check.js";

const DAY_SEC = 86400;
/** Two characters are never mixed up when read aloud, and no vowels, so no words. */
const ID_CHARS = "23456789BCDFGHJKLMNPQRSTVWXZ";
const ID_TRIES = 8;

export const BUG_ID_RE = /^WB-[2-9B-DF-HJ-NP-TV-XZ]{4}$/;

/** A short number for one report, such as WB-4F7K. */
export function newBugId(random = (bytes) => crypto.getRandomValues(bytes)) {
  let out = "";
  while (out.length < 4) {
    for (const b of random(new Uint8Array(8))) {
      // 252 is the largest multiple of 28 in a byte: every character is as likely as the next.
      if (b < 252 && out.length < 4) out += ID_CHARS[b % ID_CHARS.length];
    }
  }
  return `WB-${out}`;
}

async function gzip(text) {
  const stream = new Blob([text]).stream().pipeThrough(new CompressionStream("gzip"));
  return new Uint8Array(await new Response(stream).arrayBuffer());
}

/** The bug report inbox on its own D1 database (schema-bugs.sql). */
export function createBugStore(db, { newId = newBugId } = {}) {
  const q = (sql, ...args) => db.prepare(sql).bind(...args);
  return {
    /** Count one report of this sender; false when the day's number is used up. */
    async countSender(key, day, max) {
      const row = await q(
        "INSERT INTO bug_counts (key, day, n) VALUES (?, ?, 1) " +
          "ON CONFLICT(key, day) DO UPDATE SET n = n + 1 WHERE n < ? RETURNING n",
        key,
        day,
        max,
      ).first();
      return row !== null;
    },

    /** Store one report. Returns its number, or null when the day's total is used up. */
    async save({ at, version, verdict, note, report }, { maxPerDay, maxBytesPerDay }) {
      const body = await gzip(report);
      // The row's text and its index entries, rounded up.
      const size = body.byteLength + 3 * (note.length + verdict.length) + 200;
      const counted = await q(
        "INSERT INTO bug_counts (key, day, n, bytes) VALUES ('all', ?, 1, ?) " +
          "ON CONFLICT(key, day) DO UPDATE SET n = n + 1, bytes = bytes + excluded.bytes " +
          "WHERE n < ? AND bytes + excluded.bytes <= ? RETURNING n",
        utcDay(at),
        size,
        maxPerDay,
        maxBytesPerDay,
      ).first();
      if (counted === null) return null;
      for (let i = 0; i < ID_TRIES; i++) {
        const id = newId();
        const row = await q(
          "INSERT INTO bug_reports (id, at, version, verdict, note, body) VALUES (?, ?, ?, ?, ?, ?) " +
            "ON CONFLICT(id) DO NOTHING RETURNING id",
          id,
          at,
          version,
          verdict,
          note,
          body,
        ).first();
        if (row !== null) return id;
      }
      throw new Error("no unused number");
    },

    /** Delete what is older than keepDays, and the oldest days before that when more than maxBytes are stored. */
    async prune({ nowSec, keepDays, maxBytes }) {
      const today = utcDay(nowSec);
      let cutoff = nowSec - keepDays * DAY_SEC;
      const { results } = await q(
        "SELECT day, bytes FROM bug_counts WHERE key = 'all' ORDER BY day DESC LIMIT ?",
        keepDays + 1,
      ).all();
      let total = 0;
      for (const { day, bytes } of results) {
        total += bytes;
        if (total > maxBytes && day < today) {
          cutoff = Math.max(cutoff, (day + 1) * DAY_SEC);
          break;
        }
      }
      await db.batch([
        q("DELETE FROM bug_reports WHERE at < ?", cutoff),
        q("DELETE FROM bug_counts WHERE day < ? AND key <> 'all'", today),
        q("DELETE FROM bug_counts WHERE day < ? AND key = 'all'", utcDay(cutoff)),
      ]);
    },
  };
}

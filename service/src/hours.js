import { utcDay } from "./check.js";

/**
 * Usual hours and long sessions of listed drivers, worked out from the sightings riders' Helpers
 * already send (name + when last heard open). Nothing new is collected: the same sightings that
 * move "last heard open" also fill these, and they are deleted with the name.
 *
 * State per driver row (all integers, 0 = none):
 *   hours      bit h set = heard during UTC hour h in the week that started on hours_day
 *   hours_old  the same for the week before it
 *   hours_day  UTC day the current week started
 *   sess_start when the session the last sighting belongs to started (unix seconds)
 *   long_day   UTC day of the last session of LONG_SESSION_SEC or more
 */
export const WEEK_DAYS = 7;
export const KEEP_DAYS = 14;
/** Riders send at logout or /reload, so two sightings of one session can be far apart. */
export const SESSION_GAP_SEC = 2 * 3600;
export const LONG_SESSION_SEC = 3 * 3600;
export const HOUR_COLUMNS = Object.freeze(["hours", "hours_old", "hours_day", "sess_start", "long_day"]);
export const EMPTY_HOURS = Object.freeze({ hours: 0, hours_old: 0, hours_day: 0, sess_start: 0, long_day: 0 });

const int = (v) => (Number.isInteger(v) && v > 0 ? v : 0);

/** The hour state of a row (missing columns count as 0). */
export function hourState(row) {
  return {
    hours: int(row?.hours) & 0xffffff,
    hours_old: int(row?.hours_old) & 0xffffff,
    hours_day: int(row?.hours_day),
    sess_start: int(row?.sess_start),
    long_day: int(row?.long_day),
  };
}

/** Fold one sighting at `at` into a driver's hour state; `lastOpen` is the previous "last heard open". */
export function foldSighting(state, lastOpen, at) {
  const s = hourState(state);
  if (!Number.isInteger(at) || at <= 0) return s;
  const day = utcDay(at);
  const bit = 1 << Math.floor((at % 86400) / 3600);
  if (s.hours_day === 0 || day - s.hours_day >= WEEK_DAYS) {
    s.hours_old = s.hours_day !== 0 && day - s.hours_day < KEEP_DAYS ? s.hours : 0;
    s.hours = 0;
    s.hours_day = day;
  }
  s.hours = (s.hours | bit) & 0xffffff;
  const last = int(lastOpen);
  if (!(s.sess_start > 0 && last > 0 && at >= last && at - last <= SESSION_GAP_SEC)) s.sess_start = at;
  if (at - s.sess_start >= LONG_SESSION_SEC) s.long_day = day;
  return s;
}

/**
 * What the public list shows for a driver: "" when nothing was heard in the last two weeks,
 * else 6 hex digits (bit h = usually on during UTC hour h), with "L" after them when the driver
 * had a session of 3 hours or more in the last two weeks (a bridge candidate).
 */
export function hoursCode(row, nowSec) {
  const s = hourState(row);
  const today = utcDay(nowSec);
  let mask = 0;
  if (s.hours_day > 0) {
    const age = today - s.hours_day;
    if (age < KEEP_DAYS) mask |= s.hours;
    if (age < WEEK_DAYS) mask |= s.hours_old;
  }
  const long = s.long_day > 0 && today - s.long_day < KEEP_DAYS;
  if (mask === 0 && !long) return "";
  return mask.toString(16).padStart(6, "0") + (long ? "L" : "");
}

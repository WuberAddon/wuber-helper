/** The only page that may talk to this service from a browser. */
export const ALLOWED_ORIGIN = "https://wuber.io";

export function utcDay(epochSec) {
  return Math.floor(epochSec / 86400);
}

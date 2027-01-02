const enc = new TextEncoder();

/** A salted hash, in hex. */
export async function sha256Hex(salt, value) {
  const digest = await crypto.subtle.digest("SHA-256", enc.encode(`${salt}\0${value}`));
  const bytes = new Uint8Array(digest);
  let out = "";
  for (let i = 0; i < bytes.length; i++) {
    out += bytes[i].toString(16).padStart(2, "0");
  }
  return out;
}

/** Normalize IPv4 or IPv6 address (grouping IPv6 to its /56, what one home line gets); fallback to "unknown". */
export function normalizeAddressKey(rawIp) {
  if (typeof rawIp !== "string") return "unknown";
  const s = rawIp.trim().split("%")[0];
  if (!s) return "unknown";
  if (!s.includes(":")) return s;

  const halves = s.toLowerCase().split("::");
  if (halves.length > 2) return "unknown";
  const left = halves[0] ? halves[0].split(":") : [];
  let right = halves.length === 2 && halves[1] ? halves[1].split(":") : [];

  if (right.length > 0 && right[right.length - 1].includes(".")) {
    const v4 = right[right.length - 1];
    const parts = v4.split(".");
    if (parts.length !== 4) return "unknown";
    const nums = parts.map((p) => Number(p));
    if (nums.some((n) => !Number.isInteger(n) || n < 0 || n > 255)) return "unknown";
    const h1 = ((nums[0] << 8) | nums[1]).toString(16);
    const h2 = ((nums[2] << 8) | nums[3]).toString(16);
    right = [...right.slice(0, -1), h1, h2];
  } else if (halves.length === 1 && left.length > 0 && left[left.length - 1].includes(".")) {
    const v4 = left[left.length - 1];
    const parts = v4.split(".");
    if (parts.length !== 4) return "unknown";
    const nums = parts.map((p) => Number(p));
    if (nums.some((n) => !Number.isInteger(n) || n < 0 || n > 255)) return "unknown";
    const h1 = ((nums[0] << 8) | nums[1]).toString(16);
    const h2 = ((nums[2] << 8) | nums[3]).toString(16);
    left.splice(left.length - 1, 1, h1, h2);
  }

  const missing = 8 - (left.length + right.length);
  if (halves.length === 1 && missing !== 0) return "unknown";
  if (halves.length === 2 && missing < 1) return "unknown";
  const full = [...left, ...Array(Math.max(0, missing)).fill("0"), ...right].map((h) => h.padStart(4, "0"));
  if (full.length !== 8) return "unknown";

  if (
    full[0] === "0000" &&
    full[1] === "0000" &&
    full[2] === "0000" &&
    full[3] === "0000" &&
    full[4] === "0000" &&
    full[5] === "ffff"
  ) {
    const hi = parseInt(full[6], 16);
    const lo = parseInt(full[7], 16);
    return `${(hi >> 8) & 255}.${hi & 255}.${(lo >> 8) & 255}.${lo & 255}`;
  }

  return `${full[0]}:${full[1]}:${full[2]}:${full[3].slice(0, 2)}00::/56`;
}

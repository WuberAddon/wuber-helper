import { ALLOWED_ORIGIN } from "./site.js";

const answer = (status, body, headers) =>
  new Response(JSON.stringify(body), { status, headers: { "content-type": "application/json", "cache-control": "no-store", ...headers } });

const CORS = {
  "access-control-allow-origin": ALLOWED_ORIGIN,
  "access-control-allow-methods": "POST, OPTIONS",
  "access-control-allow-headers": "content-type",
};

/**
 * The Wuber Helper is retired. Copies that still run are answered without reading what they send, and nothing is kept.
 * They get "ok" so that they do not try again at once; the removal form is told that the name is on no list.
 */
export function answerRetired(request) {
  const { pathname } = new URL(request.url);
  const method = request.method.toUpperCase();
  if (pathname === "/v1/takeoff" && request.headers.get("origin") === ALLOWED_ORIGIN) {
    if (method === "OPTIONS") return new Response(null, { status: 204, headers: CORS });
    if (method === "POST") return answer(200, { ok: true, removed: false }, CORS);
  }
  if (method === "POST" && (pathname === "/v1/send" || pathname === "/v1/forget")) return answer(200, { ok: true });
  return answer(404, { ok: false, why: "not_found" });
}

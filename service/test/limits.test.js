import test from "node:test";
import assert from "node:assert/strict";
import { createHandler } from "../src/routes.js";
import { createFakeStore } from "../src/store-fake.js";

const INSTALL_A = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
const ENV = { ADMIN_TOKEN: "test-admin-token-24-chars-ok", INSTALL_SALT: "test-salt-16-chars-ok" };

function makeChars(count, prefix = "Alpha") {
  const out = [];
  for (let i = 0; i < count; i++) {
    const letters = String.fromCharCode(65 + Math.floor(i / 26)) + String.fromCharCode(65 + (i % 26));
    out.push({ name: `${prefix} ${letters}name`, realm: "EU-PvE", faction: "H", role: "r" });
  }
  return out;
}

function post(path, body, headers = {}) {
  return new Request(`https://example.workers.dev${path}`, {
    method: "POST",
    headers: { "content-type": "application/json", ...headers },
    body: JSON.stringify(body),
  });
}

test("enforces 50 chars per install, 200 seen per send, 60 sends per day, and 16 KB body limit", async () => {
  const store = createFakeStore();
  const handler = createHandler({ store, env: ENV, now: () => 1765091400 });

  // 51st character dropped
  const chars51 = makeChars(51);
  const res51 = await handler(post("/v1/send", { v: 1, install: INSTALL_A, chars: chars51 }));
  assert.equal(res51.status, 200);
  assert.equal(store.countNamesSync(), 50);

  // 17 KB body -> 413
  const huge = { v: 1, install: INSTALL_A, pad: "x".repeat(17 * 1024) };
  const res413 = await handler(post("/v1/send", huge, { "cf-connecting-ip": "198.51.100.3" }));
  assert.equal(res413.status, 413);

  // 201st sighting in a send dropped
  await handler(
    post("/v1/send", {
      v: 1,
      install: "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
      chars: [{ name: "Driver One", realm: "EU-PvE", faction: "H", role: "d" }],
    }, { "cf-connecting-ip": "198.51.100.2" }),
  );
  const seen201 = [];
  for (let i = 1; i <= 201; i++) {
    seen201.push({ name: "Driver One", realm: "EU-PvE", faction: "H", at: 1765000000 + i, place: 0 });
  }
  await handler(post("/v1/send", { v: 1, install: INSTALL_A, seen: seen201 }));
  assert.equal(store.getName("EU-PvE", "H", "driver one").last_open, 1765000200);

  // 61st send of the day -> 429 (we already did 2 valid sends for INSTALL_A: chars51 and seen201)
  for (let i = 3; i <= 60; i++) {
    const r = await handler(post("/v1/send", { v: 1, install: INSTALL_A, chars: [] }));
    assert.equal(r.status, 200);
  }
  const res61 = await handler(post("/v1/send", { v: 1, install: INSTALL_A, chars: [] }));
  assert.equal(res61.status, 429);
});

test("takeoff rate limits 5 per hour per hashed address and never stores raw IP or install id", async () => {
  const store = createFakeStore();
  let nowSec = 1765091400;
  const handler = createHandler({ store, env: ENV, now: () => nowSec });
  const ip = "203.0.113.42";

  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
    }, { "cf-connecting-ip": ip }),
  );

  for (let i = 1; i <= 5; i++) {
    const r = await handler(
      post("/v1/takeoff", { name: "Mia Farwalker", realm: "EU-PvE" }, { origin: "https://wuber.io", "sec-fetch-site": "same-site", "cf-connecting-ip": ip }),
    );
    assert.equal(r.status, 200);
  }
  const r6 = await handler(
    post("/v1/takeoff", { name: "Mia Farwalker", realm: "EU-PvE" }, { origin: "https://wuber.io", "sec-fetch-site": "same-site", "cf-connecting-ip": ip }),
  );
  assert.equal(r6.status, 429);

  // Resets in next hour
  nowSec += 3600;
  const rNextHour = await handler(
    post("/v1/takeoff", { name: "Mia Farwalker", realm: "EU-PvE" }, { origin: "https://wuber.io", "sec-fetch-site": "same-site", "cf-connecting-ip": ip }),
  );
  assert.equal(rNextHour.status, 200);

  // Privacy invariant: no raw IP and no raw install ID in any store write
  const serializedWrites = JSON.stringify(store.writes);
  assert.equal(serializedWrites.includes(ip), false);
  assert.equal(serializedWrites.includes(INSTALL_A), false);
});

test("stale takeover respects 50-char per-install cap", async () => {
  const store = createFakeStore();
  let nowSec = 1765000000;
  const handler = createHandler({ store, env: ENV, now: () => nowSec });
  const installB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Stale Name", realm: "EU-PvE", faction: "H", role: "d" }],
    }),
  );
  const ownerA = store.getName("EU-PvE", "H", "stale name").added_by;

  // Fill install B to 50 names
  await handler(
    post("/v1/send", {
      v: 1,
      install: installB,
      chars: makeChars(50, "Bravo"),
    }),
  );

  // 31 days later, install B cannot take over Stale Name because B is at the 50-char cap
  nowSec += 31 * 86400;
  await handler(
    post("/v1/send", {
      v: 1,
      install: installB,
      chars: [{ name: "Stale Name", realm: "EU-PvE", faction: "H", role: "r" }],
    }),
  );
  assert.equal(store.getName("EU-PvE", "H", "stale name").added_by, ownerA);
});

test("missing or short INSTALL_SALT returns 503 not_configured and writes nothing", async () => {
  for (const badEnv of [{}, { INSTALL_SALT: "short-15-chars!" }]) {
    const store = createFakeStore();
    const handler = createHandler({ store, env: badEnv, now: () => 1765091400 });

    const rSend = await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_A,
        chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
      }),
    );
    assert.equal(rSend.status, 503);
    assert.deepEqual(await rSend.json(), { ok: false, why: "not_configured" });

    const rForget = await handler(post("/v1/forget", { v: 1, install: INSTALL_A }));
    assert.equal(rForget.status, 503);
    assert.deepEqual(await rForget.json(), { ok: false, why: "not_configured" });

    const rTakeoff = await handler(
      post("/v1/takeoff", { name: "Mia Farwalker", realm: "EU-PvE" }, { origin: "https://wuber.io", "sec-fetch-site": "same-site" }),
    );
    assert.equal(rTakeoff.status, 503);
    assert.deepEqual(await rTakeoff.json(), { ok: false, why: "not_configured" });

    assert.equal(store.writes.length, 0);
  }

  // 16-char salt works normally
  const storeOk = createFakeStore();
  const handlerOk = createHandler({ store: storeOk, env: { INSTALL_SALT: "0123456789abcdef" }, now: () => 1765091400 });
  assert.equal(
    (
      await handlerOk(
        post("/v1/send", {
          v: 1,
          install: INSTALL_A,
          chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
        }),
      )
    ).status,
    200,
  );
  assert.equal(
    (await handlerOk(post("/v1/takeoff", { name: "Mia Farwalker", realm: "EU-PvE" }, { origin: "https://wuber.io", "sec-fetch-site": "same-site" }))).status,
    200,
  );
  assert.equal((await handlerOk(post("/v1/forget", { v: 1, install: INSTALL_A }))).status, 200);
});

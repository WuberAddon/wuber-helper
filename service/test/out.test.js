import test from "node:test";
import assert from "node:assert/strict";
import { createHandler } from "../src/routes.js";
import { createFakeStore } from "../src/store-fake.js";

const INSTALL_A = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
const INSTALL_B = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
const ENV = { ADMIN_TOKEN: "test-admin-token-24-chars-ok", INSTALL_SALT: "test-salt-16-chars-ok" };

function post(path, body, headers = {}) {
  return new Request(`https://helper.wuber.io${path}`, {
    method: "POST",
    headers: { "content-type": "application/json", ...headers },
    body: JSON.stringify(body),
  });
}

test("forget removes only that install's names", async () => {
  const store = createFakeStore();
  const handler = createHandler({ store, env: ENV, now: () => 1765091400 });

  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
    }),
  );
  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_B,
      chars: [{ name: "Tia Stonepath", realm: "EU-PvE", faction: "H", role: "d" }],
    }),
  );
  store.clearDirty("EU-PvE", "H");

  const res = await handler(post("/v1/forget", { v: 1, install: INSTALL_A }));
  assert.equal(res.status, 200);
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker"), null);
  assert.ok(store.getName("EU-PvE", "H", "tia stonepath"));
  assert.equal(store.isDirty("EU-PvE", "H"), true);
});

test("takeoff checks origin, deletes both factions, and blocks other installs only", async () => {
  const store = createFakeStore();
  const handler = createHandler({ store, env: ENV, now: () => 1765091400 });

  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [
        { name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" },
        { name: "Mia Farwalker", realm: "EU-PvE", faction: "A", role: "r" },
      ],
    }),
  );

  const badOrigin = await handler(
    post("/v1/takeoff", { name: "Mia Farwalker", realm: "EU-PvE" }, { origin: "https://evil.example" }),
  );
  assert.equal(badOrigin.status, 403);
  assert.equal(badOrigin.headers.get("access-control-allow-origin"), null);

  const okTakeoff = await handler(
    post("/v1/takeoff", { name: "Mia Farwalker", realm: "EU-PvE" }, { origin: "https://wuber.io", "sec-fetch-site": "same-site" }),
  );
  assert.equal(okTakeoff.status, 200);
  assert.equal(okTakeoff.headers.get("access-control-allow-origin"), "https://wuber.io");
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker"), null);
  assert.equal(store.getName("EU-PvE", "A", "mia farwalker"), null);

  // Another install cannot re-list the taken-off name (even with relist:true)
  const resB = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_B,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d", relist: true }],
    }),
  );
  assert.equal(resB.status, 200);
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker"), null);

  // Ordinary send from the original install does NOT re-list and reports taken_off
  const resOrd = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
    }),
  );
  assert.equal(resOrd.status, 200);
  assert.deepEqual(await resOrd.json(), {
    ok: true,
    taken_off: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H" }],
  });
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker"), null);

  // Non-boolean relist is dropped by checkCharEntry
  const resBadRelist = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d", relist: "yes" }],
    }),
  );
  assert.deepEqual(await resBadRelist.json(), { ok: true });
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker"), null);

  // The install that originally added it CAN re-list it with explicit relist: true
  const resRelist = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d", relist: true }],
    }),
  );
  assert.deepEqual(await resRelist.json(), { ok: true });
  assert.ok(store.getName("EU-PvE", "H", "mia farwalker"));
});

test("strike requires token, blocks all installs, and undo lifts it", async () => {
  const store = createFakeStore();
  const handler = createHandler({ store, env: ENV, now: () => 1765091400 });

  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
    }),
  );

  const noAuth = await handler(post("/v1/strike", { name: "Mia Farwalker", realm: "EU-PvE", undo: false }));
  assert.equal(noAuth.status, 401);

  const badAuth = await handler(
    post(
      "/v1/strike",
      { name: "Mia Farwalker", realm: "EU-PvE", undo: false },
      { authorization: "Bearer wrong" },
    ),
  );
  assert.equal(badAuth.status, 401);

  const strikeRes = await handler(
    post(
      "/v1/strike",
      { name: "Mia Farwalker", realm: "EU-PvE", undo: false },
      { authorization: `Bearer ${ENV.ADMIN_TOKEN}` },
    ),
  );
  assert.equal(strikeRes.status, 200);
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker"), null);

  // Takeoff must not downgrade strike to site
  await handler(
    post("/v1/takeoff", { name: "Mia Farwalker", realm: "EU-PvE" }, { origin: "https://wuber.io", "sec-fetch-site": "same-site" }),
  );

  // Even the original install with relist:true cannot re-list a struck name, and strike is NOT reported in taken_off
  const resAfterStrike = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d", relist: true }],
    }),
  );
  assert.deepEqual(await resAfterStrike.json(), { ok: true });
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker"), null);

  // Undo lifts the strike
  const undoRes = await handler(
    post(
      "/v1/strike",
      { name: "Mia Farwalker", realm: "EU-PvE", undo: true },
      { authorization: `Bearer ${ENV.ADMIN_TOKEN}` },
    ),
  );
  assert.equal(undoRes.status, 200);

  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
    }),
  );
  assert.ok(store.getName("EU-PvE", "H", "mia farwalker"));
});

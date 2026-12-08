import test from "node:test";
import assert from "node:assert/strict";
import { createHandler } from "../src/routes.js";
import { createFakeStore } from "../src/store-fake.js";

const INSTALL_A = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
const INSTALL_B = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
const ENV = { ADMIN_TOKEN: "secret-admin", INSTALL_SALT: "test-salt-16-chars-ok" };

function post(path, body, headers = {}) {
  return new Request(`https://example.workers.dev${path}`, {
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
    post("/v1/takeoff", { name: "Mia Farwalker", realm: "EU-PvE" }, { origin: "https://wuber.io" }),
  );
  assert.equal(okTakeoff.status, 200);
  assert.equal(okTakeoff.headers.get("access-control-allow-origin"), "https://wuber.io");
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker"), null);
  assert.equal(store.getName("EU-PvE", "A", "mia farwalker"), null);

  // Another install cannot re-list the taken-off name
  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_B,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
    }),
  );
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker"), null);

  // The install that originally added it CAN re-list it
  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
    }),
  );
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
      { authorization: "Bearer secret-admin" },
    ),
  );
  assert.equal(strikeRes.status, 200);
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker"), null);

  // Takeoff must not downgrade strike to site
  await handler(
    post("/v1/takeoff", { name: "Mia Farwalker", realm: "EU-PvE" }, { origin: "https://wuber.io" }),
  );

  // Even the original install cannot re-list a struck name
  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
    }),
  );
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker"), null);

  // Undo lifts the strike
  const undoRes = await handler(
    post(
      "/v1/strike",
      { name: "Mia Farwalker", realm: "EU-PvE", undo: true },
      { authorization: "Bearer secret-admin" },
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

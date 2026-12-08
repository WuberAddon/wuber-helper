import test from "node:test";
import assert from "node:assert/strict";
import { createHandler } from "../src/routes.js";
import { createFakeStore } from "../src/store-fake.js";

const INSTALL_A = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
const ENV = { ADMIN_TOKEN: "secret-admin", INSTALL_SALT: "test-salt" };

function post(path, body) {
  return new Request(`https://example.workers.dev${path}`, {
    method: "POST",
    headers: { "content-type": "application/json" },
    body: typeof body === "string" ? body : JSON.stringify(body),
  });
}

test("send lists ticked char, confirms on repeat, and deletes on off", async () => {
  const store = createFakeStore();
  let day = 1765000000;
  const handler = createHandler({ store, env: ENV, now: () => day });

  const res1 = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
      off: [],
      seen: [],
    }),
  );
  assert.equal(res1.status, 200);
  assert.deepEqual(await res1.json(), { ok: true });
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker").role, "d");
  assert.equal(store.isDirty("EU-PvE", "H"), true);

  store.clearDirty("EU-PvE", "H");
  day += 86400;
  const res2 = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
      off: [],
      seen: [],
    }),
  );
  assert.equal(res2.status, 200);
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker").confirmed_day, Math.floor(day / 86400));

  const res3 = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [],
      off: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H" }],
      seen: [],
    }),
  );
  assert.equal(res3.status, 200);
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker"), null);
  assert.equal(store.isDirty("EU-PvE", "H"), true);
});

test("seen updates last_open of listed driver only, ignores unlisted and riders", async () => {
  const store = createFakeStore();
  const nowSec = 1765091400;
  const handler = createHandler({ store, env: ENV, now: () => nowSec });

  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [
        { name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" },
        { name: "Dan Oakhollow", realm: "EU-PvE", faction: "H", role: "r" },
      ],
      off: [],
      seen: [],
    }),
  );
  store.clearDirty("EU-PvE", "H");

  const res = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [],
      off: [],
      seen: [
        { name: "Mia Farwalker", realm: "EU-PvE", faction: "H", at: 1765091000, place: 3 },
        { name: "Dan Oakhollow", realm: "EU-PvE", faction: "H", at: 1765091000, place: 0 },
        { name: "Ghost Nobody", realm: "EU-PvE", faction: "H", at: 1765091000, place: 0 },
      ],
    }),
  );
  assert.equal(res.status, 200);
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker").last_open, 1765091000);
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker").place, 3);
  assert.equal(store.isDirty("EU-PvE", "H"), true);

  const rider = store.getName("EU-PvE", "H", "dan oakhollow");
  assert.equal(rider.role, "r");
  assert.equal(rider.last_open, 0);
  assert.equal(store.getName("EU-PvE", "H", "ghost nobody"), null);
});

test("bad entries are dropped while bad envelope returns 400 and unknown route 404", async () => {
  const store = createFakeStore();
  const handler = createHandler({ store, env: ENV, now: () => 1765091400 });

  const resGood = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [
        { name: "BadName", realm: "EU-PvE", faction: "H", role: "d" },
        { name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" },
      ],
      off: [],
      seen: [],
    }),
  );
  assert.equal(resGood.status, 200);
  assert.equal(store.getName("EU-PvE", "H", "badname"), null);
  assert.ok(store.getName("EU-PvE", "H", "mia farwalker"));

  const resBad = await handler(post("/v1/send", { v: 2, install: "SecretMarker123" }));
  assert.equal(resBad.status, 400);
  const textBad = await resBad.text();
  assert.equal(textBad.includes("SecretMarker123"), false);

  const res404 = await handler(new Request("https://example.workers.dev/v1/nope", { method: "GET" }));
  assert.equal(res404.status, 404);
});

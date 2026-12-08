import test from "node:test";
import assert from "node:assert/strict";
import { createHandler } from "../src/routes.js";
import { createFakeStore } from "../src/store-fake.js";

const INSTALL_A = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
const INSTALL_B = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
const ENV = { ADMIN_TOKEN: "secret-admin", INSTALL_SALT: "test-salt-16-chars-ok" };

function post(path, body) {
  return new Request(`https://helper.wuber.io${path}`, {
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

  const res404 = await handler(new Request("https://helper.wuber.io/v1/nope", { method: "GET" }));
  assert.equal(res404.status, 404);
});

test("repeat send on same day skips write and dirty; role change or new day writes and marks dirty", async () => {
  const store = createFakeStore();
  let nowSec = 1765000000;
  const handler = createHandler({ store, env: ENV, now: () => nowSec });

  const payload = {
    v: 1,
    install: INSTALL_A,
    chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
    off: [],
    seen: [],
  };

  const r1 = await handler(post("/v1/send", payload));
  assert.equal(r1.status, 200);
  assert.equal(store.isDirty("EU-PvE", "H"), true);

  store.clearDirty("EU-PvE", "H");
  const writesBefore = store.writes.filter((w) => w.op === "upsertName").length;

  const r2 = await handler(post("/v1/send", payload));
  assert.equal(r2.status, 200);
  const writesAfterRepeat = store.writes.filter((w) => w.op === "upsertName").length;
  assert.equal(writesAfterRepeat, writesBefore);
  assert.equal(store.isDirty("EU-PvE", "H"), false);

  // Role change on the same day -> writes and marks dirty
  const r3 = await handler(
    post("/v1/send", {
      ...payload,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "c" }],
    }),
  );
  assert.equal(r3.status, 200);
  assert.equal(store.writes.filter((w) => w.op === "upsertName").length, writesBefore + 1);
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker").role, "c");
  assert.equal(store.isDirty("EU-PvE", "H"), true);

  // New day with same role -> writes and marks dirty
  store.clearDirty("EU-PvE", "H");
  nowSec += 86400;
  const r4 = await handler(
    post("/v1/send", {
      ...payload,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "c" }],
    }),
  );
  assert.equal(r4.status, 200);
  assert.equal(store.writes.filter((w) => w.op === "upsertName").length, writesBefore + 2);
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker").confirmed_day, Math.floor(nowSec / 86400));
  assert.equal(store.isDirty("EU-PvE", "H"), true);
});

test("existing name keeps first owner until 30 days unconfirmed", async () => {
  const store = createFakeStore();
  let nowSec = 1765000000;
  const handler = createHandler({ store, env: ENV, now: () => nowSec });

  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
    }),
  );
  const ownerHashA = store.getName("EU-PvE", "H", "mia farwalker").added_by;
  const day0 = Math.floor(nowSec / 86400);

  // Day + 5: install B sends same name -> still owned by A, not refreshed, not dirty
  nowSec += 5 * 86400;
  store.clearDirty("EU-PvE", "H");
  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_B,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "r" }],
    }),
  );
  const afterB = store.getName("EU-PvE", "H", "mia farwalker");
  assert.equal(afterB.added_by, ownerHashA);
  assert.equal(afterB.role, "d");
  assert.equal(afterB.confirmed_day, day0);
  assert.equal(store.isDirty("EU-PvE", "H"), false);

  // Day + 5: owner A sends -> refreshes confirmed_day and marks dirty
  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
    }),
  );
  const afterA = store.getName("EU-PvE", "H", "mia farwalker");
  assert.equal(afterA.added_by, ownerHashA);
  assert.equal(afterA.confirmed_day, day0 + 5);
  assert.equal(store.isDirty("EU-PvE", "H"), true);

  // Install B sends again, then A's off removes it
  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_B,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
    }),
  );
  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      off: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H" }],
    }),
  );
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker"), null);

  // Re-list by A, install B sends, then A's forget removes it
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
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
    }),
  );
  await handler(post("/v1/forget", { v: 1, install: INSTALL_A }));
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker"), null);

  // Stale takeover: A lists Old Char at day0_old; at +30 days B cannot take over; at +31 days B can
  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Old Char", realm: "EU-PvE", faction: "H", role: "d" }],
    }),
  );
  const oldDay = Math.floor(nowSec / 86400);

  nowSec += 30 * 86400;
  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_B,
      chars: [{ name: "Old Char", realm: "EU-PvE", faction: "H", role: "r" }],
    }),
  );
  assert.equal(store.getName("EU-PvE", "H", "old char").added_by, ownerHashA);
  assert.equal(store.getName("EU-PvE", "H", "old char").confirmed_day, oldDay);

  nowSec += 1 * 86400;
  store.clearDirty("EU-PvE", "H");
  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_B,
      chars: [{ name: "Old Char", realm: "EU-PvE", faction: "H", role: "r" }],
    }),
  );
  const taken = store.getName("EU-PvE", "H", "old char");
  assert.notEqual(taken.added_by, ownerHashA);
  assert.equal(taken.confirmed_day, oldDay + 31);
  assert.equal(store.isDirty("EU-PvE", "H"), true);

  // New owner B can now remove it via off
  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_B,
      off: [{ name: "Old Char", realm: "EU-PvE", faction: "H" }],
    }),
  );
  assert.equal(store.getName("EU-PvE", "H", "old char"), null);
});

test("off from another install removes nothing", async () => {
  const store = createFakeStore();
  const handler = createHandler({ store, env: ENV, now: () => 1765091400 });

  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
    }),
  );
  store.clearDirty("EU-PvE", "H");

  const resB = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_B,
      off: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H" }],
    }),
  );
  assert.equal(resB.status, 200);
  assert.ok(store.getName("EU-PvE", "H", "mia farwalker"));
  assert.equal(store.isDirty("EU-PvE", "H"), false);

  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      off: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H" }],
    }),
  );
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker"), null);
  assert.equal(store.isDirty("EU-PvE", "H"), true);
});

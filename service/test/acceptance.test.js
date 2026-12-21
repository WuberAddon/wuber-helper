import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { createHandler } from "../src/routes.js";
import { createListHandler, rebuildDirtyLists } from "../src/lists.js";
import { createFakeStore } from "../src/store-fake.js";

const INSTALL_A = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
const INSTALL_B = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
const ENV = { ADMIN_TOKEN: "test-admin-token-24-chars-ok", INSTALL_SALT: "test-salt-16-chars-ok" };

function post(p, body, headers = {}) {
  return new Request(`https://helper.wuber.io${p}`, {
    method: "POST",
    headers: { "content-type": "application/json", ...headers },
    body: JSON.stringify(body),
  });
}

test("stage A: listed, taken off on the website, ordinary send, rebuild: stays off; explicit re-tick lists it again", async () => {
  const store = createFakeStore();
  let nowSec = 1765091400;
  const handler = createHandler({ store, env: ENV, now: () => nowSec });
  const listHandler = createListHandler({ listStore: store });

  // 1. Install A sends Mia (driver) -> rebuild -> Mia on EU-PvE/H.json
  const r1 = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
    }),
  );
  assert.equal(r1.status, 200);
  await rebuildDirtyLists({ listStore: store, nowSec });
  const list1 = await (await listHandler(new Request("https://helper.wuber.io/v1/list/EU-PvE/H.json"))).json();
  assert.deepEqual(list1.names, [["Mia Farwalker", "d", 0, 0]]);

  // 2. Takeoff from wuber.io -> rebuild -> not on the list
  nowSec += 60;
  const rTakeoff = await handler(
    post("/v1/takeoff", { name: "Mia Farwalker", realm: "EU-PvE" }, { origin: "https://wuber.io", "sec-fetch-site": "same-site" }),
  );
  assert.equal(rTakeoff.status, 200);
  await rebuildDirtyLists({ listStore: store, nowSec });
  const list2 = await (await listHandler(new Request("https://helper.wuber.io/v1/list/EU-PvE/H.json"))).json();
  assert.deepEqual(list2.names, []);

  // 3. Install A ordinary send with Mia in chars -> taken_off names Mia, rebuild, still not on the list
  nowSec += 60;
  const rOrd = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
    }),
  );
  assert.equal(rOrd.status, 200);
  assert.deepEqual(await rOrd.json(), {
    ok: true,
    taken_off: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H" }],
  });
  await rebuildDirtyLists({ listStore: store, nowSec });
  const list3Text = await (await listHandler(new Request("https://helper.wuber.io/v1/list/EU-PvE/H.json"))).text();
  assert.deepEqual(JSON.parse(list3Text).names, []);

  // 4. Install B sends with relist: true -> still off
  nowSec += 60;
  const rB = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_B,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d", relist: true }],
    }),
  );
  assert.equal(rB.status, 200);
  await rebuildDirtyLists({ listStore: store, nowSec });
  const list4 = await (await listHandler(new Request("https://helper.wuber.io/v1/list/EU-PvE/H.json"))).json();
  assert.deepEqual(list4.names, []);

  // 5. Install A sends with relist: true -> rebuild -> on the list again
  nowSec += 60;
  const rRelist = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d", relist: true }],
    }),
  );
  assert.equal(rRelist.status, 200);
  assert.deepEqual(await rRelist.json(), { ok: true });
  await rebuildDirtyLists({ listStore: store, nowSec });
  const list5Text = await (await listHandler(new Request("https://helper.wuber.io/v1/list/EU-PvE/H.json"))).text();
  assert.deepEqual(JSON.parse(list5Text).names, [["Mia Farwalker", "d", 0, 0]]);

  // 6. Strike -> Install A relist: true -> stays off (and not in taken_off)
  nowSec += 60;
  const rStrike = await handler(
    post(
      "/v1/strike",
      { name: "Mia Farwalker", realm: "EU-PvE", undo: false },
      { authorization: `Bearer ${ENV.ADMIN_TOKEN}` },
    ),
  );
  assert.equal(rStrike.status, 200);
  const rAfterStrike = await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d", relist: true }],
    }),
  );
  assert.deepEqual(await rAfterStrike.json(), { ok: true });
  await rebuildDirtyLists({ listStore: store, nowSec });
  const list6 = await (await listHandler(new Request("https://helper.wuber.io/v1/list/EU-PvE/H.json"))).json();
  assert.deepEqual(list6.names, []);

  if (process.env.WRITE_FIXTURE === "1") {
    const dir = path.join(path.dirname(fileURLToPath(import.meta.url)), "fixtures");
    fs.mkdirSync(dir, { recursive: true });
    fs.writeFileSync(path.join(dir, "accept-EU-PvE-H.json"), list3Text + "\n", "utf8");
    fs.writeFileSync(path.join(dir, "accept-EU-PvE-H-relisted.json"), list5Text + "\n", "utf8");
  }
});

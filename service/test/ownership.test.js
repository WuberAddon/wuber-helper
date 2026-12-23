import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import { createHandler } from "../src/routes.js";
import { createD1Store } from "../src/store-d1.js";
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

function createSqliteD1Db() {
  const sqlite = new DatabaseSync(":memory:");
  const schema = readFileSync(new URL("../schema.sql", import.meta.url), "utf8");
  sqlite.exec(schema);
  return {
    sqlite,
    async batch(stmts) {
      const out = [];
      for (const s of stmts) out.push(await s.all());
      return out;
    },
    prepare(sql) {
      const stmt = sqlite.prepare(sql);
      return {
        bind(...args) {
          return {
            async first() {
              const row = stmt.get(...args);
              return row ?? null;
            },
            async all() {
              return { results: stmt.all(...args) };
            },
            async run() {
              const info = stmt.run(...args);
              return { success: true, meta: { changes: Number(info.changes) } };
            },
          };
        },
      };
    },
  };
}

for (const [label, makeStore] of [
  ["D1", () => { const db = createSqliteD1Db(); return { store: createD1Store(db), db }; }],
  ["Fake", () => ({ store: createFakeStore(), db: null })],
]) {
  test(`[${label}] 1. website removal of active owner re-lists on next owner send and returns takeoff_asked`, async () => {
    const { store } = makeStore();
    let nowSec = 1765091400;
    const handler = createHandler({ store, env: ENV, now: () => nowSec });

    await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_A,
        chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
      }),
    );
    assert.equal(await store.hasName("EU-PvE", "H", "mia farwalker"), true);

    // Website removal hides the name and records site_ask for the active owner
    const rTakeoff = await handler(
      post("/v1/takeoff", { name: "Mia Farwalker", realm: "EU-PvE" }, { origin: "https://wuber.io", "sec-fetch-site": "same-site" }),
    );
    assert.equal(rTakeoff.status, 200);
    assert.equal(await store.hasName("EU-PvE", "H", "mia farwalker"), false);
    assert.equal((await store.isRemoved("EU-PvE", "mia farwalker"))?.why, "site_ask");

    // Another install cannot claim the name while site_ask is pending
    const rOther = await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_B,
        chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "r" }],
      }),
    );
    assert.equal(rOther.status, 200);
    assert.deepEqual(await rOther.json(), {
      ok: true,
      refused: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", why: "taken_off" }],
    });
    assert.equal(await store.hasName("EU-PvE", "H", "mia farwalker"), false);

    // Next normal send from the owning install re-lists immediately, clears site_ask, and returns takeoff_asked
    const rOwner = await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_A,
        chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
      }),
    );
    assert.equal(rOwner.status, 200);
    assert.deepEqual(await rOwner.json(), {
      ok: true,
      takeoff_asked: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H" }],
    });
    assert.equal(await store.hasName("EU-PvE", "H", "mia farwalker"), true);
    assert.equal(await store.isRemoved("EU-PvE", "mia farwalker"), null);
  });

  test(`[${label}] 2. three website removals never create site_final`, async () => {
    const { store } = makeStore();
    let nowSec = 1765091400;
    const handler = createHandler({ store, env: ENV, now: () => nowSec });

    await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_A,
        chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
      }),
    );

    for (let i = 1; i <= 3; i++) {
      nowSec += 60;
      const rTakeoff = await handler(
        post(
          "/v1/takeoff",
          { name: "Mia Farwalker", realm: "EU-PvE" },
          { origin: "https://wuber.io", "sec-fetch-site": "same-site", "cf-connecting-ip": `198.51.100.${i}` },
        ),
      );
      assert.equal(rTakeoff.status, 200);
      const rem = await store.isRemoved("EU-PvE", "mia farwalker");
      assert.equal(rem?.why, "site_ask");
      assert.notEqual(rem?.why, "site_final");

      nowSec += 60;
      const rSend = await handler(
        post("/v1/send", {
          v: 1,
          install: INSTALL_A,
          chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
        }),
      );
      assert.equal(rSend.status, 200);
      assert.deepEqual(await rSend.json(), {
        ok: true,
        takeoff_asked: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H" }],
      });
      assert.equal(await store.hasName("EU-PvE", "H", "mia farwalker"), true);
    }
  });

  test(`[${label}] 3. second install cannot claim active name within 7 days and can after 7 days of silence`, async () => {
    const { store } = makeStore();
    let nowSec = 1765000000;
    const handler = createHandler({ store, env: ENV, now: () => nowSec });

    await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_A,
        chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
      }),
    );

    // Day +7: still within 7-day window -> not listed, and the answer says so
    nowSec += 7 * 86400;
    const rWithin = await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_B,
        chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "r" }],
      }),
    );
    assert.equal(rWithin.status, 200);
    assert.deepEqual(await rWithin.json(), {
      ok: true,
      refused: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", why: "other_helper" }],
    });

    // Confirm install B still does not own it (cannot remove it via off)
    await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_B,
        off: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H" }],
      }),
    );
    assert.equal(await store.hasName("EU-PvE", "H", "mia farwalker"), true);

    // Day +8: past 7 days of silence -> install B can claim it
    nowSec += 1 * 86400;
    const rAfter = await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_B,
        chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "r" }],
      }),
    );
    assert.equal(rAfter.status, 200);
    assert.deepEqual(await rAfter.json(), { ok: true });

    // Install B now owns it and can take it off
    await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_B,
        off: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H" }],
      }),
    );
    assert.equal(await store.hasName("EU-PvE", "H", "mia farwalker"), false);
  });

  test(`[${label}] 4. owner_off holds the name for other installs; its own install may list it again; non-owner cannot set owner_off`, async () => {
    const { store } = makeStore();
    const nowSec = 1765091400;
    const handler = createHandler({ store, env: ENV, now: () => nowSec });

    await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_A,
        chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
      }),
    );

    // Non-owner cannot set owner_off
    const rNonOwner = await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_B,
        off: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", owner_off: true }],
      }),
    );
    assert.equal(rNonOwner.status, 200);
    assert.equal(await store.hasName("EU-PvE", "H", "mia farwalker"), true);
    assert.equal(await store.isRemoved("EU-PvE", "mia farwalker"), null);

    // Owner sends off with owner_off: true -> deletes from names and sets removed.why = 'owner_off'
    const rOwnerOff = await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_A,
        off: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", owner_off: true }],
      }),
    );
    assert.equal(rOwnerOff.status, 200);
    assert.equal(await store.hasName("EU-PvE", "H", "mia farwalker"), false);
    assert.equal((await store.isRemoved("EU-PvE", "mia farwalker"))?.why, "owner_off");

    // Website removal must not downgrade owner_off
    await handler(
      post("/v1/takeoff", { name: "Mia Farwalker", realm: "EU-PvE" }, { origin: "https://wuber.io", "sec-fetch-site": "same-site" }),
    );
    assert.equal((await store.isRemoved("EU-PvE", "mia farwalker"))?.why, "owner_off");

    // Another install cannot list the name now
    const rOtherRetry = await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_B,
        chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d", relist: true }],
      }),
    );
    assert.deepEqual(await rOtherRetry.json(), {
      ok: true,
      refused: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", why: "taken_off" }],
    });
    assert.equal(await store.hasName("EU-PvE", "H", "mia farwalker"), false);

    // Admin undo lifts owner_off
    const rUndo = await handler(
      post(
        "/v1/strike",
        { name: "Mia Farwalker", realm: "EU-PvE", undo: true },
        { authorization: `Bearer ${ENV.ADMIN_TOKEN}` },
      ),
    );
    assert.equal(rUndo.status, 200);
    assert.equal(await store.isRemoved("EU-PvE", "mia farwalker"), null);

    // Signed off again, then ticked again in the same Helper: listed at once
    for (const body of [
      { chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }] },
      { off: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", owner_off: true }] },
      { chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }] },
    ]) {
      const r = await handler(post("/v1/send", { v: 1, install: INSTALL_A, ...body }));
      assert.deepEqual(await r.json(), { ok: true });
    }
    assert.equal(await store.hasName("EU-PvE", "H", "mia farwalker"), true);
    assert.equal(await store.isRemoved("EU-PvE", "mia farwalker"), null);
  });

  test(`[${label}] 5. a stale (>7d) name taken off stays off 7 days for others, an unlisted one 12 hours, while original owner can reclaim`, async () => {
    const { store } = makeStore();
    let nowSec = 1765000000;
    const handler = createHandler({ store, env: ENV, now: () => nowSec });

    // Case A: completely unlisted name taken off via /v1/takeoff -> site_unowned holds for 12 hours
    await handler(
      post("/v1/takeoff", { name: "Unlisted Char", realm: "EU-PvE" }, { origin: "https://wuber.io", "sec-fetch-site": "same-site" }),
    );
    assert.equal((await store.isRemoved("EU-PvE", "unlisted char"))?.why, "site_unowned");

    await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_B,
        chars: [{ name: "Unlisted Char", realm: "EU-PvE", faction: "H", role: "d" }],
      }),
    );
    assert.equal(await store.hasName("EU-PvE", "H", "unlisted char"), false);

    // Case B: stale (>7d) listed name taken off via /v1/takeoff -> site_unowned with staleOwner
    await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_A,
        chars: [{ name: "Stale Owner", realm: "EU-PvE", faction: "H", role: "d" }],
      }),
    );
    nowSec += 8 * 86400;
    await handler(
      post("/v1/takeoff", { name: "Stale Owner", realm: "EU-PvE" }, { origin: "https://wuber.io", "sec-fetch-site": "same-site" }),
    );
    assert.equal(await store.hasName("EU-PvE", "H", "stale owner"), false);
    assert.equal((await store.isRemoved("EU-PvE", "stale owner"))?.why, "site_unowned");

    // Another install is held off within 7 days
    nowSec += 6 * 86400;
    await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_B,
        chars: [{ name: "Stale Owner", realm: "EU-PvE", faction: "H", role: "d" }],
      }),
    );
    assert.equal(await store.hasName("EU-PvE", "H", "stale owner"), false);

    // Original owner A can reclaim meanwhile, clearing the site_unowned row
    await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_A,
        chars: [{ name: "Stale Owner", realm: "EU-PvE", faction: "H", role: "d" }],
      }),
    );
    assert.equal(await store.hasName("EU-PvE", "H", "stale owner"), true);
    assert.equal(await store.isRemoved("EU-PvE", "stale owner"), null);

    // The hold on the unlisted name is long over: it can be listed
    await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_B,
        chars: [{ name: "Unlisted Char", realm: "EU-PvE", faction: "H", role: "d" }],
      }),
    );
    assert.equal(await store.hasName("EU-PvE", "H", "unlisted char"), true);
    assert.equal(await store.isRemoved("EU-PvE", "unlisted char"), null);
  });
}

test("[D1] 6. admin strike unchanged and legacy removed rows stay off until original owner sends relist: true", async () => {
  const db = createSqliteD1Db();
  const store = createD1Store(db);
  const nowSec = 1765091400;
  const handler = createHandler({ store, env: ENV, now: () => nowSec });

  // Discover installHash for INSTALL_A by listing a helper character first
  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Anchor Name", realm: "EU-PvE", faction: "H", role: "d" }],
    }),
  );
  const hashA = db.sqlite
    .prepare("SELECT added_by FROM names WHERE realm = 'EU-PvE' AND faction = 'H' AND key = 'anchor name'")
    .get().added_by;

  // Admin strike blocks and undo lifts
  const rStrike = await handler(
    post(
      "/v1/strike",
      { name: "Anchor Name", realm: "EU-PvE", undo: false },
      { authorization: `Bearer ${ENV.ADMIN_TOKEN}` },
    ),
  );
  assert.equal(rStrike.status, 200);
  assert.equal((await store.isRemoved("EU-PvE", "anchor name"))?.why, "strike");
  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Anchor Name", realm: "EU-PvE", faction: "H", role: "d", relist: true }],
    }),
  );
  assert.equal(await store.hasName("EU-PvE", "H", "anchor name"), false);

  await handler(
    post(
      "/v1/strike",
      { name: "Anchor Name", realm: "EU-PvE", undo: true },
      { authorization: `Bearer ${ENV.ADMIN_TOKEN}` },
    ),
  );
  assert.equal(await store.isRemoved("EU-PvE", "anchor name"), null);

  // Seed legacy removed rows for all 6 legacy why values
  const legacyStates = ["site", "site_2", "site_final", "site_relisted", "site_relisted_1", "site_relisted_2"];
  for (let i = 0; i < legacyStates.length; i++) {
    const why = legacyStates[i];
    const ch = String.fromCharCode(65 + i);
    const name = `Legacy ${ch}name`;
    const key = name.toLowerCase();
    db.sqlite
      .prepare("INSERT INTO removed (realm, key, why, at, by_install) VALUES (?, ?, ?, ?, ?)")
      .run("EU-PvE", key, why, nowSec - 100, hashA);

    // Other install cannot relist even with relist: true, and does not receive takeoff_asked
    const rOther = await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_B,
        chars: [{ name, realm: "EU-PvE", faction: "H", role: "d", relist: true }],
      }),
    );
    assert.deepEqual(await rOther.json(), {
      ok: true,
      refused: [{ name, realm: "EU-PvE", faction: "H", why: "taken_off" }],
    });
    assert.equal(await store.hasName("EU-PvE", "H", key), false);

    // Owner normal send keeps off and returns takeoff_asked
    const rNormal = await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_A,
        chars: [{ name, realm: "EU-PvE", faction: "H", role: "d" }],
      }),
    );
    assert.deepEqual(await rNormal.json(), {
      ok: true,
      takeoff_asked: [{ name, realm: "EU-PvE", faction: "H" }],
    });
    assert.equal(await store.hasName("EU-PvE", "H", key), false);

    // Owner send with relist: true deletes removed row and re-lists
    const rRelist = await handler(
      post("/v1/send", {
        v: 1,
        install: INSTALL_A,
        chars: [{ name, realm: "EU-PvE", faction: "H", role: "d", relist: true }],
      }),
    );
    assert.deepEqual(await rRelist.json(), { ok: true });
    assert.equal(await store.hasName("EU-PvE", "H", key), true);
    assert.equal(await store.isRemoved("EU-PvE", key), null);
  }
});

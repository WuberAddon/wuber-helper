import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import {
  MAX_CHARS_PER_INSTALL,
  MAX_SEEN_FUTURE_SKEW_SEC,
  MAX_TAKEOFF_PER_HOUR,
  checkFeedback,
  checkSeenEntry,
} from "../src/check.js";
import { createHandler } from "../src/routes.js";
import { createFakeStore } from "../src/store-fake.js";
import { createD1Store } from "../src/store-d1.js";
import { createD1ListStore, createListHandler, runScheduled } from "../src/lists.js";
import { createServersHandler } from "../src/servers.js";

const INSTALL_A = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
const INSTALL_B = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
const ADMIN_TOKEN = "test-admin-token-24-chars-ok";
const ENV = {
  ADMIN_TOKEN,
  INSTALL_SALT: "test-salt-16-chars-ok",
  FEEDBACK_WEBHOOK: "https://hook.example.test/fb",
  HELPER_LATEST: "1.1.5",
};
const NOW = 1765600000;

function post(path, body, headers = {}) {
  return new Request(`https://helper.wuber.io${path}`, {
    method: "POST",
    headers: { "content-type": "application/json", ...headers },
    body: JSON.stringify(body),
  });
}

function sqliteD1() {
  const db = new DatabaseSync(":memory:");
  db.exec(readFileSync(new URL("../schema.sql", import.meta.url), "utf8"));
  const wrap = (sql, args = []) => ({
    sql,
    args,
    bind: (...a) => wrap(sql, a),
    async first() {
      return db.prepare(sql).get(...args) ?? null;
    },
    async all() {
      return { results: db.prepare(sql).all(...args) };
    },
    async run() {
      const r = db.prepare(sql).run(...args);
      return { success: true, meta: { changes: Number(r.changes) } };
    },
  });
  return {
    raw: db,
    prepare: (sql) => wrap(sql),
    async batch(stmts) {
      const out = [];
      for (const s of stmts) out.push(/^\s*select/i.test(s.sql) ? await s.all() : await s.run());
      return out;
    },
  };
}

test("takeoff requires sec-fetch-site same-site, enforces tighter hourly and daily limits, and applies relist cooldown", async () => {
  assert.ok(MAX_TAKEOFF_PER_HOUR <= 5, `expected MAX_TAKEOFF_PER_HOUR <= 5, got ${MAX_TAKEOFF_PER_HOUR}`);

  const store = createFakeStore();
  let nowSec = NOW;
  const handler = createHandler({ store, env: ENV, now: () => nowSec });

  // Missing sec-fetch-site header is rejected
  const missingHeader = await handler(
    post("/v1/takeoff", { name: "Mia Farwalker", realm: "EU-PvE" }, { origin: "https://wuber.io" }),
  );
  assert.equal(missingHeader.status, 403);

  // List character, take off once -> site_ask, owner send re-lists with takeoff_asked (#56 behaviour)
  await handler(
    post(
      "/v1/send",
      {
        v: 1,
        install: INSTALL_A,
        chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
      },
      { "cf-connecting-ip": "198.51.100.1" },
    ),
  );

  const t1 = await handler(
    post(
      "/v1/takeoff",
      { name: "Mia Farwalker", realm: "EU-PvE" },
      { origin: "https://wuber.io", "sec-fetch-site": "same-site", "cf-connecting-ip": "198.51.100.2" },
    ),
  );
  assert.equal(t1.status, 200);
  assert.equal(store.getName("EU-PvE", "H", "mia farwalker"), null);
  assert.equal((await store.isRemoved("EU-PvE", "mia farwalker"))?.why, "site_ask");

  nowSec += 60;
  const relist = await handler(
    post(
      "/v1/send",
      {
        v: 1,
        install: INSTALL_A,
        chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
      },
      { "cf-connecting-ip": "198.51.100.1" },
    ),
  );
  assert.equal(relist.status, 200);
  assert.ok(store.getName("EU-PvE", "H", "mia farwalker"));

  // Legacy site_relisted_1 row still enforces 24-hour relist cooldown on /v1/takeoff
  const db = sqliteD1();
  const d1Store = createD1Store(db);
  const hD1 = createHandler({ store: d1Store, env: ENV, now: () => nowSec });
  const today = Math.floor(nowSec / 86400);
  await d1Store.upsertName({
    realm: "EU-PvE",
    faction: "H",
    key: "legacy relist",
    name: "Legacy Relist",
    role: "d",
    confirmedDay: today,
    addedBy: "h1",
  });
  db.raw
    .prepare("INSERT INTO removed (realm, key, why, at, by_install) VALUES (?, ?, 'site_relisted_1', ?, 'h1')")
    .run("EU-PvE", "legacy relist", nowSec - 60);
  const tLegacyEarly = await hD1(
    post(
      "/v1/takeoff",
      { name: "Legacy Relist", realm: "EU-PvE" },
      { origin: "https://wuber.io", "sec-fetch-site": "same-site", "cf-connecting-ip": "198.51.100.3" },
    ),
  );
  assert.equal(tLegacyEarly.status, 429);
  assert.equal(await d1Store.hasName("EU-PvE", "H", "legacy relist"), true);

  // Daily per-IP cap across multiple hours
  const ipDaily = "198.51.100.50";
  let dailyLimited = false;
  for (let h = 0; h < 4 && !dailyLimited; h++) {
    for (let i = 0; i < MAX_TAKEOFF_PER_HOUR; i++) {
      const r = await handler(
        post(
          "/v1/takeoff",
          { name: "Ghost Nobody", realm: "EU-PvE" },
          { origin: "https://wuber.io", "sec-fetch-site": "same-site", "cf-connecting-ip": ipDaily },
        ),
      );
      if (r.status === 429) {
        dailyLimited = true;
        break;
      }
    }
    nowSec += 3600;
  }
  assert.equal(dailyLimited, true, "expected daily per-address takeoff cap to trigger");
});

test("forget enforces limiter binding, hourly cap, and skips list rebuild when nothing was deleted", async () => {
  let rebuilds = 0;
  const store = createFakeStore();
  const handler = createHandler({
    store,
    env: ENV,
    now: () => NOW,
    onListsChanged: async () => {
      rebuilds += 1;
    },
  });

  // Unknown install: 0 rows deleted -> onListsChanged not called
  const rEmpty = await handler(post("/v1/forget", { v: 1, install: INSTALL_A }, { "cf-connecting-ip": "198.51.100.10" }));
  assert.equal(rEmpty.status, 200);
  assert.equal(rebuilds, 0);

  // Hourly limit on /v1/forget
  let limited = false;
  for (let i = 0; i < 25; i++) {
    const r = await handler(post("/v1/forget", { v: 1, install: INSTALL_A }, { "cf-connecting-ip": "198.51.100.10" }));
    if (r.status === 429) {
      limited = true;
      break;
    }
  }
  assert.equal(limited, true, "expected /v1/forget hourly rate limit");

  // FORGET_LIMITER binding honored when present
  const hBound = createHandler({
    store,
    env: { ...ENV, FORGET_LIMITER: { limit: async () => ({ success: false }) } },
    now: () => NOW,
  });
  const rBound = await hBound(post("/v1/forget", { v: 1, install: INSTALL_A }, { "cf-connecting-ip": "198.51.100.11" }));
  assert.equal(rBound.status, 429);
});

test("feedback sets flags 4, strips format characters, and honors FEEDBACK_LIMITER binding", async () => {
  const cleaned = checkFeedback({
    v: 1,
    install: INSTALL_A,
    id: "1765600000-1",
    at: NOW,
    ver: "2.6.5",
    text: "hello\u202Eworld\u200B!",
  });
  assert.deepEqual(cleaned, { ver: "2.6.5", text: "helloworld!" });

  const posted = [];
  const handler = createHandler({
    store: createFakeStore(),
    env: ENV,
    now: () => NOW,
    fetcher: async (_url, init) => {
      posted.push(JSON.parse(init.body));
      return new Response(null, { status: 204 });
    },
  });
  const res = await handler(
    post(
      "/v1/feedback",
      { v: 1, install: INSTALL_A, id: "1765600000-2", at: NOW, ver: "2.6.5", text: "Check https://example.test" },
      { "cf-connecting-ip": "198.51.100.12" },
    ),
  );
  assert.equal(res.status, 200);
  assert.equal(posted[0].flags, 4);

  const hBound = createHandler({
    store: createFakeStore(),
    env: { ...ENV, FEEDBACK_LIMITER: { limit: async () => ({ success: false }) } },
    now: () => NOW,
    fetcher: async () => new Response(null, { status: 204 }),
  });
  const rBound = await hBound(
    post(
      "/v1/feedback",
      { v: 1, install: INSTALL_A, id: "1765600000-3", at: NOW, ver: "2.6.5", text: "hello" },
      { "cf-connecting-ip": "198.51.100.13" },
    ),
  );
  assert.equal(rBound.status, 429);
});

test("saveServers requires owned character, seen clamps future skew up to 600s, and non-owner seen preserves driver place", async () => {
  assert.equal(MAX_SEEN_FUTURE_SKEW_SEC, 600);
  const clampedMid = checkSeenEntry({ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", at: NOW + 180, place: 1 }, NOW);
  assert.equal(clampedMid?.at, NOW);
  const clampedEdge = checkSeenEntry({ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", at: NOW + 600, place: 1 }, NOW);
  assert.equal(clampedEdge?.at, NOW);
  assert.equal(
    checkSeenEntry({ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", at: NOW + 601, place: 1 }, NOW),
    null,
  );
  const pastEntry = checkSeenEntry({ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", at: NOW - 30, place: 1 }, NOW);
  assert.equal(pastEntry?.at, NOW - 30);

  // D1 store: install with no characters cannot save server claims
  const db = sqliteD1();
  const d1Store = createD1Store(db);
  const handler = createHandler({ store: d1Store, env: ENV, now: () => NOW });

  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_B,
      chars: [],
      servers: [{ id: 6939, realm: "EU-PvE" }],
    }),
  );
  assert.equal(db.raw.prepare("SELECT COUNT(*) AS n FROM server_claims").get().n, 0);

  // Install A lists Mia with place 5
  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_A,
      chars: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", role: "d" }],
      seen: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", at: NOW - 100, place: 5 }],
      servers: [{ id: 6939, realm: "EU-PvE" }],
    }),
  );
  assert.equal(db.raw.prepare("SELECT COUNT(*) AS n FROM server_claims").get().n, 1);

  // Install B sends newer sighting with different place: last_open updates, place stays 5
  await handler(
    post("/v1/send", {
      v: 1,
      install: INSTALL_B,
      chars: [],
      seen: [{ name: "Mia Farwalker", realm: "EU-PvE", faction: "H", at: NOW - 10, place: 999 }],
    }),
  );
  const row = db.raw
    .prepare("SELECT last_open, place FROM names WHERE realm = 'EU-PvE' AND faction = 'H' AND key = 'mia farwalker'")
    .get();
  assert.equal(row.last_open, NOW - 10);
  assert.equal(row.place, 5);
});

test("send caps chars and off at 50, checks limits before entity reads, and budgets auxiliary writes", async () => {
  const db = sqliteD1();
  const executed = [];
  const origBatch = db.batch.bind(db);
  db.batch = async (stmts) => {
    for (const s of stmts) executed.push(s.sql);
    return origBatch(stmts);
  };
  const d1Store = createD1Store(db);
  const handler = createHandler({ store: d1Store, env: ENV, now: () => NOW });

  // Send 70 chars in one request: only 50 should be queried/processed
  const chars70 = [];
  for (let i = 0; i < 70; i++) {
    const a = String.fromCharCode(65 + Math.floor(i / 26));
    const b = String.fromCharCode(65 + (i % 26));
    chars70.push({ name: `Alpha ${a}${b}name`, realm: "EU-PvE", faction: "H", role: "r" });
  }
  const r1 = await handler(post("/v1/send", { v: 1, install: INSTALL_A, chars: chars70 }));
  assert.equal(r1.status, 200);
  const nameSelects = executed.filter((s) => s.startsWith("SELECT") && s.includes("FROM names WHERE realm = ?")).length;
  assert.ok(nameSelects <= MAX_CHARS_PER_INSTALL, `expected <= 50 name SELECTs, got ${nameSelects}`);

  // Exhaust daily sends for INSTALL_A, then send 50 chars: should not read names/removed at all
  const today = Math.floor(NOW / 86400);
  db.raw.prepare("UPDATE installs SET sends = 60 WHERE day = ? AND hash != '__daily_budget__'").run(today);
  executed.length = 0;
  const rLimited = await handler(post("/v1/send", { v: 1, install: INSTALL_A, chars: chars70.slice(0, 50) }));
  assert.equal(rLimited.status, 429);
  const afterLimitNameSelects = executed.filter((s) => s.includes("FROM names WHERE realm = ?")).length;
  assert.equal(afterLimitNameSelects, 0);
});

test("strike enforces minimum token length and rate-limits failed attempts", async () => {
  const store = createFakeStore();
  const shortEnv = { ADMIN_TOKEN: "too-short", INSTALL_SALT: ENV.INSTALL_SALT };
  const hShort = createHandler({ store, env: shortEnv, now: () => NOW });
  const rShort = await hShort(
    post(
      "/v1/strike",
      { name: "Mia Farwalker", realm: "EU-PvE", undo: false },
      { authorization: "Bearer too-short", "cf-connecting-ip": "198.51.100.20" },
    ),
  );
  assert.equal(rShort.status, 401);

  const handler = createHandler({ store, env: ENV, now: () => NOW });
  let limited = false;
  for (let i = 0; i < 20; i++) {
    const r = await handler(
      post(
        "/v1/strike",
        { name: "Mia Farwalker", realm: "EU-PvE", undo: false },
        { authorization: `Bearer ${"x".repeat(24)}`, "cf-connecting-ip": "198.51.100.21" },
      ),
    );
    if (r.status === 429) {
      limited = true;
      break;
    }
  }
  assert.equal(limited, true, "expected /v1/strike failed-attempt rate limit");
});

test("GET routes reject unexpected query strings with 404", async () => {
  const store = createFakeStore();
  const listHandler = createListHandler({ listStore: store });
  const serversHandler = createServersHandler({ listStore: store, now: () => NOW });
  const handler = createHandler({ store, env: ENV, now: () => NOW });

  const rList = await listHandler(new Request("https://helper.wuber.io/v1/list/EU-PvE/H.json?cb=1"));
  assert.equal(rList.status, 404);

  const rServers = await serversHandler(new Request("https://helper.wuber.io/v1/servers?cb=1"));
  assert.equal(rServers.status, 404);

  const rLatest = await handler(new Request("https://helper.wuber.io/v1/helper/latest?cb=1"));
  assert.equal(rLatest.status, 404);
});

test("scheduled cleanup prunes helper_versions older than 365 days", async () => {
  const db = sqliteD1();
  const store = createD1Store(db);
  const listStore = createD1ListStore(db);
  const today = Math.floor(NOW / 86400);

  await store.countVersion({ day: today - 366, version: "1.0.0", dropped: false });
  await store.countVersion({ day: today - 10, version: "1.1.5", dropped: false });

  await runScheduled({ store, listStore, now: () => NOW });
  const rows = db.raw.prepare("SELECT day, version FROM helper_versions ORDER BY day").all();
  assert.deepEqual(
    rows.map((r) => ({ day: r.day, version: r.version })),
    [{ day: today - 10, version: "1.1.5" }],
  );
});

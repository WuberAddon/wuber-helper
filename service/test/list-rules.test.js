import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import { createHandler, normalizeAddressKey } from "../src/routes.js";
import { createD1Store } from "../src/store-d1.js";
import { createFakeStore } from "../src/store-fake.js";

const ENV = { ADMIN_TOKEN: "test-admin-token-24-chars-ok", INSTALL_SALT: "test-salt-16-chars-ok" };
const T0 = 1765091400;
const HOUR = 3600;
const DAY = 86400;
const A = "a".repeat(32);
const B = "b".repeat(32);
const C = "c".repeat(32);
const install = (n) => n.toString(16).padStart(32, "0");
const LETTERS = "abcdefghijklmnopqrstuvwxyz";
const nameNo = (n) => `Name${LETTERS[n % 26]}${LETTERS[Math.floor(n / 26) % 26]}${LETTERS[Math.floor(n / 676) % 26]} Walker`;
const MIA = { name: "Mia Farwalker", realm: "EU-PvE" };
const on = (faction, role = "d") => ({ ...MIA, faction, role });

function sqliteDb() {
  const sqlite = new DatabaseSync(":memory:");
  sqlite.exec(readFileSync(new URL("../schema.sql", import.meta.url), "utf8"));
  const db = {
    sqlite,
    rows: 0,
    prepare(sql) {
      const st = sqlite.prepare(sql);
      const isRead = /^\s*select/i.test(sql);
      const run = (args) => {
        const changes = Number(st.run(...args).changes);
        db.rows += changes;
        return { success: true, meta: { changes } };
      };
      return {
        bind: (...args) => ({
          async first() { return st.get(...args) ?? null; },
          async all() { return isRead ? { results: st.all(...args) } : run(args); },
          async run() { return run(args); },
        }),
      };
    },
    async batch(stmts) {
      const out = [];
      for (const s of stmts) out.push(await s.all());
      return out;
    },
  };
  return db;
}

function setup(kind, options = {}) {
  const db = kind === "D1" ? sqliteDb() : null;
  const store = db ? createD1Store(db) : createFakeStore();
  const clock = { sec: T0 };
  const handler = createHandler({ store, env: ENV, now: () => clock.sec, sendCounters: new Map(), ...options });
  const post = async (path, body, ip = "198.51.100.1", headers = {}) => {
    const r = await handler(new Request(`https://helper.wuber.io${path}`, {
      method: "POST",
      headers: { "content-type": "application/json", "cf-connecting-ip": ip, ...headers },
      body: JSON.stringify(body),
    }));
    return { status: r.status, body: await r.json() };
  };
  const send = (who, body, ip) => post("/v1/send", { v: 1, install: who, ...body }, ip);
  const signOff = (who, faction, ip) => send(who, { off: [{ ...MIA, faction, owner_off: true }] }, ip);
  const takeOff = (ip = "198.51.100.9", name = MIA.name) =>
    post("/v1/takeoff", { name, realm: MIA.realm }, ip, { origin: "https://wuber.io", "sec-fetch-site": "same-site" });
  const strike = (undo) => post("/v1/strike", { ...MIA, undo }, "198.51.100.8", { authorization: `Bearer ${ENV.ADMIN_TOKEN}` });
  const listed = (faction, name = MIA.name) => store.hasName(MIA.realm, faction, name.toLowerCase());
  const removal = async () => (await store.isRemoved(MIA.realm, MIA.name.toLowerCase()))?.why ?? null;
  return { db, store, clock, post, send, signOff, takeOff, strike, listed, removal };
}
const day = (t) => Math.floor(t.clock.sec / DAY);
/** A row as an earlier version may have left it. */
const oldRow = (t, faction, addedBy, confirmedDay = day(t)) =>
  t.store.upsertName({ ...MIA, faction, key: MIA.name.toLowerCase(), role: "d", confirmedDay, addedBy });

for (const kind of ["D1", "Fake"]) {
  const rule = (title, fn) => test(`[${kind}] ${title}`, fn);

  rule("a character has one holder for both sides", async () => {
    const t = setup(kind);
    await t.send(A, { chars: [on("H")] });
    const other = await t.send(B, { chars: [on("A", "r")] });
    assert.deepEqual(other.body, { ok: true, refused: [{ ...MIA, faction: "A", why: "other_helper" }] });
    assert.equal(await t.listed("A"), false);
    // The holder itself may list both sides, or move.
    assert.deepEqual((await t.send(A, { chars: [on("A")], off: [{ ...MIA, faction: "H" }] })).body, { ok: true });
    assert.equal(await t.listed("A"), true);
    assert.equal(await t.listed("H"), false);
  });

  rule("the other side is free again after 7 days without a word from its holder", async () => {
    const t = setup(kind);
    await t.send(A, { chars: [on("H")] });
    t.clock.sec += 8 * DAY;
    assert.deepEqual((await t.send(B, { chars: [on("A")] })).body, { ok: true });
    assert.equal(await t.listed("A"), true);
  });

  rule("a sign-off on one side leaves another install's listing on the other side alone", async () => {
    const t = setup(kind);
    await t.send(A, { chars: [on("H")] });
    // Two holders at once can only come from before one holder was the rule.
    await t.send(B, { chars: [{ ...on("H"), name: "Dan Oakhollow" }] });
    const hashB = kind === "D1"
      ? t.db.sqlite.prepare("SELECT added_by FROM names WHERE key = 'dan oakhollow'").get().added_by
      : t.store.getName("EU-PvE", "H", "dan oakhollow").added_by;
    await oldRow(t, "A", hashB);
    await t.signOff(B, "A");
    assert.equal(await t.listed("A"), false);
    assert.equal(await t.removal(), null);
    for (let d = 1; d <= 32; d++) {
      t.clock.sec = T0 + d * DAY;
      assert.deepEqual((await t.send(A, { chars: [on("H")] })).body, { ok: true });
      await t.store.dropOlderThan(day(t) - 30, day(t));
    }
    assert.equal(await t.listed("H"), true);
  });

  rule("a sign-off holds a name for 7 days; then another Helper may list it and its player is asked", async () => {
    const t = setup(kind);
    await t.send(A, { chars: [on("H")] });
    await t.signOff(A, "H");
    t.clock.sec += 7 * DAY - 1;
    assert.deepEqual((await t.send(B, { chars: [on("H")] })).body, { ok: true, refused: [{ ...MIA, faction: "H", why: "taken_off" }] });
    t.clock.sec += 1;
    assert.deepEqual((await t.send(B, { chars: [on("H")] })).body, { ok: true, takeoff_asked: [{ ...MIA, faction: "H" }] });
    assert.equal(await t.listed("H"), true);
    assert.equal(await t.removal(), null);
    assert.deepEqual((await t.send(B, { chars: [on("H")] })).body, { ok: true }); // asked once
  });

  rule("a sign-off is not made longer by saying it again, and one without a listing does nothing", async () => {
    const t = setup(kind);
    await t.signOff(A, "H");
    assert.equal(await t.removal(), null);
    await t.send(A, { chars: [on("H")] });
    await t.signOff(A, "H");
    t.clock.sec += 6 * DAY;
    await t.signOff(A, "H");
    t.clock.sec += DAY;
    assert.equal((await t.send(B, { chars: [on("H")] })).body.refused, undefined);
    assert.equal(await t.listed("H"), true);
  });

  rule("a sign-off by another install never holds up a listing that still stands", async () => {
    const t = setup(kind);
    await t.send(A, { chars: [on("H")] });
    t.clock.sec += 8 * DAY;
    await t.send(B, { chars: [on("A")] });
    await t.signOff(B, "A");
    assert.equal(await t.removal(), "owner_off");
    assert.deepEqual((await t.send(A, { chars: [on("H")] })).body, { ok: true });
    assert.equal(await t.removal(), null);
    // It holds the name again, on both sides.
    assert.deepEqual((await t.send(B, { chars: [on("A")] })).body, { ok: true, refused: [{ ...MIA, faction: "A", why: "other_helper" }] });
  });

  rule("a sign-off and the same name in one send: the sign-off counts", async () => {
    const t = setup(kind);
    await t.send(A, { chars: [on("H")] });
    await t.send(A, { chars: [on("H")], off: [{ ...MIA, faction: "H", owner_off: true }] });
    assert.equal(await t.listed("H"), false);
    assert.equal(await t.removal(), "owner_off");
  });

  rule("after the question from the website, Remove it still keeps the name off", async () => {
    const t = setup(kind);
    await t.send(A, { chars: [on("H")] });
    await t.takeOff();
    assert.deepEqual((await t.send(A, { chars: [on("H")] })).body, { ok: true, takeoff_asked: [{ ...MIA, faction: "H" }] });
    await t.signOff(A, "H");
    assert.equal(await t.listed("H"), false);
    assert.equal(await t.removal(), "owner_off");
    // The same answer when the name was taken off a second time in between.
    await t.send(A, { chars: [on("H")] });
    await t.takeOff();
    await t.signOff(A, "H");
    assert.equal(await t.removal(), "owner_off");
  });

  rule("a website removal of a name on no list says so, holds it 12 hours at most, and only once", async () => {
    const t = setup(kind);
    assert.deepEqual(await t.takeOff(), { status: 200, body: { ok: true, removed: false } });
    t.clock.sec += 11 * HOUR;
    assert.deepEqual((await t.takeOff()).body, { ok: true, removed: false });
    t.clock.sec += HOUR;
    assert.deepEqual((await t.takeOff()).body, { ok: true, removed: false });
    assert.deepEqual((await t.send(A, { chars: [on("H")] })).body, { ok: true });
    assert.equal(await t.listed("H"), true);
  });

  rule("a website removal takes a name off both sides, whoever listed it and whatever stands from before", async () => {
    const t = setup(kind);
    await t.send(A, { chars: [on("H")] });
    await t.signOff(A, "H");
    await oldRow(t, "H", "someone");
    await oldRow(t, "A", "someone else");
    assert.deepEqual((await t.takeOff()).body, { ok: true, removed: true });
    assert.equal(await t.listed("H"), false);
    assert.equal(await t.listed("A"), false);

    await t.strike(false);
    await oldRow(t, "H", "someone");
    assert.deepEqual((await t.takeOff()).body, { ok: true, removed: true });
    assert.equal(await t.listed("H"), false);
    assert.equal(await t.removal(), "strike");
  });

  rule("the answer names what was not listed and why, except a removal by the team", async () => {
    const t = setup(kind);
    const own = Array.from({ length: 49 }, (_, i) => ({ name: nameNo(i), realm: "EU-PvE", faction: "H", role: "r" }));
    await t.send(A, { chars: own });
    await t.send(B, { chars: [on("H")] });
    const last = { name: nameNo(60), realm: "EU-PvE", faction: "H", role: "r" };
    const r = await t.send(A, { chars: [on("H"), last, { ...last, name: nameNo(61) }] });
    assert.deepEqual(r.body, {
      ok: true,
      refused: [
        { ...MIA, faction: "H", why: "other_helper" },
        { name: nameNo(61), realm: "EU-PvE", faction: "H", why: "too_many" },
      ],
    });
    await t.strike(false);
    assert.deepEqual((await t.send(B, { chars: [on("H")] })).body, { ok: true });
  });

  rule("one address has its own share of the day's writes; everybody else goes on", async () => {
    const t = setup(kind);
    const names = Array.from({ length: 100 }, (_, i) => ({ name: nameNo(i), realm: "EU-PvE", faction: "H" }));
    for (const part of [0, 50]) await t.send(install(1 + part), { chars: names.slice(part, part + 50).map((n) => ({ ...n, role: "d" })) }, "203.0.113.5");
    let last;
    let stored = 0;
    for (let i = 0; i < 300; i++) {
      t.clock.sec += 61;
      last = await t.send(install(1000 + i), { seen: names.map((n) => ({ ...n, at: t.clock.sec })) }, "203.0.113.5");
      if (last.status === 200) stored += 1;
    }
    assert.deepEqual(last, { status: 429, body: { ok: false, why: "rate_limit" } });
    assert.ok(stored < 25, `${stored} sends stored`);
    const spent = (await t.store.countToday("__daily_budget__", day(t))).sends;
    assert.ok(spent <= 2200, `${spent} rows`);
    assert.deepEqual((await t.send(C, { chars: [on("H")] })).body, { ok: true });
  });

  rule("an address over its share still refreshes the names it lists, once a day, and takes names off", async () => {
    const t = setup(kind, { maxWritesPerAddrDay: 10, addrRefreshReserve: 100 });
    await t.send(A, { chars: [on("H")] });
    t.clock.sec += DAY;
    const spend = Array.from({ length: 6 }, (_, i) => ({ name: nameNo(i), realm: "EU-PvE", faction: "H", role: "r" }));
    await t.send(B, { chars: spend });
    const addrBefore = (await t.store.countToday("__daily_budget__", day(t))).sends;
    assert.ok(addrBefore >= 10);
    assert.deepEqual((await t.send(A, { chars: [on("H")], seen: [{ name: nameNo(1), realm: "EU-PvE", faction: "H", at: t.clock.sec }] })).body, { ok: true });
    const after = (await t.store.countToday("__daily_budget__", day(t))).sends;
    // The name, the install, the day and the address; the fake store counts the list too.
    assert.equal(after - addrBefore, kind === "D1" ? 4 : 5);
    // Nothing left to refresh today: answered, nothing written.
    assert.deepEqual((await t.send(A, { chars: [on("H")] })).body, { ok: true });
    assert.deepEqual(await t.send(A, { chars: [on("H", "r")] }), { status: 429, body: { ok: false, why: "rate_limit" } });
    assert.deepEqual(await t.send(A, { chars: [on("H"), { ...on("H"), name: "Dan Oakhollow" }] }), { status: 429, body: { ok: false, why: "rate_limit" } });
    assert.equal((await t.store.countToday("__daily_budget__", day(t))).sends, after);
    assert.deepEqual((await t.send(A, { off: [{ ...MIA, faction: "H" }] })).body, { ok: true });
    assert.equal(await t.listed("H"), false);
  });

  rule("when the day's writes are used up, listed drivers are still refreshed from the reserve", async () => {
    const t = setup(kind, { maxDailyWrites: 20, refreshReserve: 5 });
    await t.send(A, { chars: [on("H")] }, "198.51.100.1");
    await t.send(B, { chars: [{ ...on("H"), name: "Dan Oakhollow" }] }, "198.51.100.2");
    t.clock.sec += 6 * DAY;
    const spend = Array.from({ length: 20 }, (_, i) => ({ name: nameNo(i), realm: "EU-PvE", faction: "H", role: "r" }));
    await t.send(C, { chars: spend }, "198.51.100.3");
    assert.deepEqual(await t.send(install(9), { chars: [{ ...on("H"), name: "Eve Stonepath" }] }, "198.51.100.4"), { status: 429, body: { ok: false, why: "daily_budget" } });
    // This day has used up its reserve of 5 as well: only removals are left...
    assert.equal((await t.send(A, { chars: [on("H")] }, "198.51.100.1")).status, 429);
    assert.equal((await t.send(A, { off: [{ ...MIA, faction: "H" }] }, "198.51.100.1")).status, 200);
    assert.equal(await t.listed("H"), false);

    // ...with rows left in the reserve the driver keeps the place past the 7 days.
    const u = setup(kind, { maxDailyWrites: 20, refreshReserve: 100 });
    await u.send(A, { chars: [on("H")] }, "198.51.100.1");
    u.clock.sec += 6 * DAY;
    await u.send(C, { chars: spend }, "198.51.100.3");
    assert.deepEqual((await u.send(A, { chars: [on("H")] }, "198.51.100.1")).body, { ok: true });
    u.clock.sec += 5 * DAY;
    assert.deepEqual((await u.send(B, { chars: [on("H")] }, "198.51.100.2")).body.refused, [{ ...MIA, faction: "H", why: "other_helper" }]);
  });

  rule("a driver the website took off comes back from the reserve too", async () => {
    const t = setup(kind, { maxDailyWrites: 5, refreshReserve: 100 });
    await t.send(A, { chars: [on("H")] });
    await t.takeOff();
    assert.deepEqual((await t.send(A, { chars: [on("H")] })).body, { ok: true, takeoff_asked: [{ ...MIA, faction: "H" }] });
    assert.equal(await t.listed("H"), true);
  });

  rule("past half of the day's writes a last-heard time moves in steps of 10 minutes", async () => {
    const heard = async (options) => {
      const t = setup(kind, options);
      await t.send(A, { chars: [on("H")], seen: [{ ...MIA, faction: "H", at: T0 }] });
      const times = [];
      for (const step of [599, 600]) {
        t.clock.sec = T0 + step;
        await t.send(B, { seen: [{ ...MIA, faction: "H", at: t.clock.sec }] });
        times.push((kind === "D1" ? t.db.sqlite.prepare("SELECT last_open FROM names").get() : t.store.getName("EU-PvE", "H", "mia farwalker")).last_open - T0);
      }
      return times;
    };
    assert.deepEqual(await heard({}), [599, 600]);
    assert.deepEqual(await heard({ maxDailyWrites: 14, refreshReserve: 0 }), [0, 600]);
  });
}

test("one home line's IPv6 addresses count as one address", () => {
  assert.equal(normalizeAddressKey("2001:db8:0:1ab::1"), normalizeAddressKey("2001:db8:0:1ff::1"));
  assert.notEqual(normalizeAddressKey("2001:db8:0:1ab::1"), normalizeAddressKey("2001:db8:0:2ab::1"));
});

test("[D1] a repeat send writes no more rows than its counts say, and an unchanged server claim once a day", async () => {
  const t = setup("D1");
  const body = {
    chars: [on("H"), { ...on("H", "r"), name: "Dan Oakhollow" }],
    channels: [{ realm: "EU-PvE", faction: "H", live: "WuberNet", dead: [] }],
    servers: [{ id: 6939, realm: "EU-PvE" }],
  };
  const spent = async () => (await t.store.countToday("__daily_budget__", day(t))).sends;
  await t.send(A, body);
  assert.equal(t.db.rows, await spent());
  const rows = t.db.rows;
  t.clock.sec += 600;
  await t.send(A, body);
  assert.equal(t.db.rows - rows, 4); // install, day, address, version
  t.clock.sec += DAY;
  await t.send(A, body);
  assert.equal(t.db.sqlite.prepare("SELECT at FROM server_claims").get().at, t.clock.sec);
});

test("[D1] rows left by earlier versions keep working", async () => {
  const t = setup("D1");
  await t.send(A, { chars: [on("H")] });
  await t.send(B, { chars: [{ ...on("H"), name: "Dan Oakhollow" }] });
  const hash = (key) => t.db.sqlite.prepare("SELECT added_by FROM names WHERE key = ?").get(key).added_by;
  const [hashA, hashB] = [hash("mia farwalker"), hash("dan oakhollow")];
  // One name on both sides from two installs: both stay and both may be refreshed.
  await oldRow(t, "A", hashB);
  t.clock.sec += DAY;
  assert.deepEqual((await t.send(A, { chars: [on("H")] })).body, { ok: true });
  assert.deepEqual((await t.send(B, { chars: [on("A")] })).body, { ok: true });
  assert.equal(await t.listed("H"), true);
  assert.equal(await t.listed("A"), true);
  // An old sign-off or website removal by somebody else is over; the listing's own install is never held up.
  const add = (name, why, at, by) => t.db.sqlite.prepare("INSERT INTO removed (realm, key, why, at, by_install) VALUES ('EU-PvE', ?, ?, ?, ?)").run(name.toLowerCase(), why, at, by);
  add("Old Signoff", "owner_off", T0 - 40 * DAY, hashB);
  add("Old Removal", "site_unowned", T0 - 10 * DAY, hashB);
  add("Old Nobody", "site_unowned", T0 - DAY, "");
  add("Own Signoff", "owner_off", t.clock.sec - 60, hashA);
  const names = ["Old Signoff", "Old Removal", "Old Nobody", "Own Signoff"].map((name) => ({ name, realm: "EU-PvE", faction: "H", role: "d" }));
  const r = await t.send(A, { chars: names });
  assert.deepEqual(r.body, { ok: true, takeoff_asked: [{ name: "Old Signoff", realm: "EU-PvE", faction: "H" }] });
  for (const n of names) assert.equal(await t.listed("H", n.name), true, n.name);
});

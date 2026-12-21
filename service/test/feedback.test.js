import test from "node:test";
import assert from "node:assert/strict";
import { createHandler } from "../src/routes.js";
import { createFakeStore } from "../src/store-fake.js";

const ENV = { INSTALL_SALT: "test-salt-16-chars-ok", FEEDBACK_WEBHOOK: "https://hook.example.test/x" };
const NOW = 1765000000;
const GOOD = { v: 1, install: "a".repeat(32), id: "1765000000-123456", at: NOW, ver: "2.6.4", text: "More portals please" };

function setup({ env = ENV, status = 204, fail = false } = {}) {
  const posted = [];
  const clock = { now: NOW };
  const fetcher = async (url, init) => {
    posted.push({ url, body: JSON.parse(init.body) });
    if (fail) throw new Error("offline");
    return new Response(null, { status });
  };
  const handler = createHandler({ store: createFakeStore(), env, now: () => clock.now, fetcher });
  return { handler, posted, clock };
}

function post(body, ip = "198.51.100.7") {
  return new Request("https://helper.wuber.io/v1/feedback", {
    method: "POST",
    headers: { "content-type": "application/json", "cf-connecting-ip": ip },
    body: JSON.stringify(body),
  });
}

test("forwards the words and version only, and nothing can ping", async () => {
  const { handler, posted } = setup();
  const res = await handler(post({ ...GOOD, text: "@everyone hello" }));
  assert.equal(res.status, 200);
  assert.deepEqual(await res.json(), { ok: true });
  assert.deepEqual(posted, [
    { url: ENV.FEEDBACK_WEBHOOK, body: { content: "Feedback (Wuber 2.6.4)\n@everyone hello", allowed_mentions: { parse: [] }, flags: 4 } },
  ]);
});

test("removes control characters and cuts to 500", async () => {
  const { handler, posted } = setup();
  await handler(post({ ...GOOD, text: "a\u0000b\u001b\u007fc\u0085\r\nd\te" }));
  await handler(post({ ...GOOD, text: "x".repeat(600) }));
  assert.equal(posted[0].body.content, "Feedback (Wuber 2.6.4)\nabc d e");
  assert.equal(posted[1].body.content, "Feedback (Wuber 2.6.4)\n" + "x".repeat(500));
});

test("refuses a bad body and forwards nothing", async () => {
  const bad = [
    { v: 2 }, { install: "nope" }, { id: "abc" }, { id: "1-2-3" }, { at: "now" }, { at: -1 },
    { ver: "2.6.4 @here" }, { text: 5 }, { text: "" }, { text: " \n\u0001 " },
  ];
  for (const [i, change] of bad.entries()) {
    const { handler, posted } = setup();
    const res = await handler(post({ ...GOOD, ...change }));
    assert.equal(res.status, 400, String(i));
    assert.equal(posted.length, 0, String(i));
  }
});

test("allows 5 an hour per address, then again the next hour", async () => {
  const { handler, posted, clock } = setup();
  for (let i = 0; i < 5; i++) assert.equal((await handler(post(GOOD))).status, 200);
  assert.equal((await handler(post(GOOD))).status, 429);
  assert.equal(posted.length, 5);
  assert.equal((await handler(post(GOOD, "198.51.100.8"))).status, 200);
  clock.now += 3600;
  assert.equal((await handler(post(GOOD))).status, 200);
});

test("without the webhook secret or the salt it answers 503", async () => {
  for (const env of [{ INSTALL_SALT: ENV.INSTALL_SALT }, { FEEDBACK_WEBHOOK: ENV.FEEDBACK_WEBHOOK }]) {
    const { handler, posted } = setup({ env });
    assert.equal((await handler(post(GOOD))).status, 503);
    assert.equal(posted.length, 0);
  }
});

test("a failed forward is not reported as sent, and the webhook is never logged", async (t) => {
  const logged = t.mock.method(console, "error", () => {});
  for (const options of [{ status: 404 }, { fail: true }]) {
    const { handler } = setup(options);
    const res = await handler(post(GOOD));
    assert.equal(res.status, 502);
    assert.deepEqual(await res.json(), { ok: false, why: "forward_failed" });
  }
  assert.equal(logged.mock.callCount(), 2);
  for (const call of logged.mock.calls) assert.ok(!call.arguments.join(" ").includes("hook.example"));
});

import test from "node:test";
import assert from "node:assert/strict";
import { createFakeStore } from "../src/store-fake.js";

test("dropOlderThan drops names confirmed 31 days ago and keeps 29 days ago", async () => {
  const store = createFakeStore();
  const today = 20430;
  const cutoff = today - 30;

  await store.upsertName({
    realm: "EU-PvE",
    faction: "H",
    key: "old driver",
    name: "Old Driver",
    role: "d",
    confirmedDay: today - 31,
    addedBy: "hash1",
  });
  await store.upsertName({
    realm: "EU-PvE",
    faction: "H",
    key: "fresh driver",
    name: "Fresh Driver",
    role: "d",
    confirmedDay: today - 29,
    addedBy: "hash1",
  });
  await store.recordSend("hash1", today - 1, 1);
  await store.recordSend("hash1", today, 1);
  store.clearDirty("EU-PvE", "H");

  await store.dropOlderThan(cutoff, today);

  assert.equal(store.getName("EU-PvE", "H", "old driver"), null);
  assert.ok(store.getName("EU-PvE", "H", "fresh driver"));
  assert.equal(store.isDirty("EU-PvE", "H"), true);
  assert.deepEqual(await store.countToday("hash1", today - 1), { sends: 0, seen: 0 });
  assert.deepEqual(await store.countToday("hash1", today), { sends: 1, seen: 1 });
});

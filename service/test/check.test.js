import test from "node:test";
import assert from "node:assert/strict";
import {
  REALMS,
  FACTIONS,
  ROLES,
  checkName,
  nameKey,
  checkRealm,
  checkFaction,
  checkRole,
  checkInstall,
} from "../src/check.js";

test("checkName accepts valid two-word names and rejects invalid shapes", () => {
  const valid = [
    "Mia Farwalker",
    "O'Brien-Test Stone",
    "Jean-Luc Picard",
    "Åsa Lindqvist",
    "Élodie D'Arc",
  ];
  for (const name of valid) {
    assert.equal(checkName(name), name);
  }
  assert.equal(nameKey("Mia Farwalker"), "mia farwalker");

  const invalid = [
    "",
    "Mia",
    "Mia Far Walker",
    "Mia1 Farwalker",
    'Mia "Farwalker"',
    "Mia Far\\walker",
    "Mia|Farwalker",
    "Mia\nFarwalker",
    "Mia\x00 Farwalker",
    "A".repeat(20) + " " + "B".repeat(20), // 41 chars
    "-Mia Farwalker",
    "Mia -Farwalker",
    null,
    123,
  ];
  for (const name of invalid) {
    assert.equal(checkName(name), null, `expected null for ${String(name)}`);
  }
});

test("checkRole accepts d, r, c and rejects others", () => {
  assert.deepEqual(ROLES, ["d", "r", "c"]);
  for (const r of ROLES) {
    assert.equal(checkRole(r), r);
  }
  for (const bad of ["x", "D", "driver", "", null]) {
    assert.equal(checkRole(bad), null);
  }
});

test("checkRealm accepts the 10 realm types and nothing else", () => {
  assert.equal(REALMS.length, 10);
  for (const realm of [
    "EU-PvE",
    "EU-PvP",
    "EU-RP",
    "EU-RPPvP",
    "EU-HC",
    "US-PvE",
    "US-PvP",
    "US-RP",
    "US-RPPvP",
    "US-HC",
  ]) {
    assert.equal(checkRealm(realm), realm);
  }
  for (const bad of ["EU-RP-PvP", "eu-rppvp", "RPPvP", "KR-RPPvP", "eu-pve", "", null]) {
    assert.equal(checkRealm(bad), null);
  }
});

test("checkFaction accepts H and A and rejects others", () => {
  assert.deepEqual(FACTIONS, ["H", "A"]);
  assert.equal(checkFaction("H"), "H");
  assert.equal(checkFaction("A"), "A");
  assert.equal(checkFaction("N"), null);
});

test("checkInstall accepts 32 hex chars and rejects others", () => {
  const id = "9f2c1a0b3d4e5f60718293a4b5c6d7e8";
  assert.equal(checkInstall(id), id);
  assert.equal(checkInstall(id.toUpperCase()), id);
  assert.equal(checkInstall("9f2c"), null);
  assert.equal(checkInstall("g".repeat(32)), null);
  assert.equal(checkInstall(null), null);
});

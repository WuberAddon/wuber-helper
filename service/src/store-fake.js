import { TAKEOFF_RELIST_COOLDOWN_SEC } from "./check.js";
import { LEGACY_SITE_WHY, OWNERSHIP_DAYS, SITE_ASK_TTL_SEC, SITE_UNOWNED_TTL_SEC, assertStore } from "./store.js";

const nk = (r, f, k) => `${r}\0${f}\0${k}`;
const pk = (r, f) => `${r}\0${f}`;
const rk = (r, k) => `${r}\0${k}`;
const ik = (h, d) => `${h}\0${d}`;

/** Create an in-memory store for unit tests, recording all written values. */
export function createFakeStore() {
  const names = new Map();
  const removed = new Map();
  const installs = new Map();
  const lists = new Map();
  const writes = [];
  const versions = new Map();
  const serverClaims = new Map();

  function markDirty(realm, faction) {
    const key = pk(realm, faction);
    const cur = lists.get(key) || { realm, faction, body: "", made: 0, dirty: 1, ver: 0 };
    cur.dirty = 1;
    cur.ver += 1;
    lists.set(key, cur);
  }

  return assertStore({
    writes,
    async applySend({
      installHash,
      addrHash = "",
      today,
      nowSec = today * 86400,
      off,
      chars,
      seen,
      maxChars = 50,
      maxDailyWrites = 30000,
      maxDailyNewNames = 5000,
      maxNewNamesPerAddrDay = 100,
      maxSendsPerDay = 60,
      maxSeenPerDay = 1000,
    }) {
      const counts = installs.get(ik(installHash, today)) || { sends: 0, seen: 0 };
      if (counts.sends >= maxSendsPerDay) {
        return { rateLimited: true, dailyBudget: false, takenOff: [], takeoffAsked: [] };
      }
      const budget = installs.get(ik("__daily_budget__", today)) || { sends: 0, seen: 0 };

      let rowsWritten = 0;
      const dirtySeen = new Set();
      for (const o of off) {
        if (o.owner_off) {
          const prev = names.get(nk(o.realm, o.faction, o.key));
          const rem = removed.get(rk(o.realm, o.key));
          const ownsName = Boolean(prev && prev.added_by === installHash);
          const ownsRemoved = Boolean(rem && rem.by_install === installHash);
          if (!ownsName && !ownsRemoved) continue;
          if (ownsName) {
            const removedOk = await this.removeName({ realm: o.realm, faction: o.faction, key: o.key, addedBy: installHash });
            if (removedOk) {
              rowsWritten += 1;
              dirtySeen.add(pk(o.realm, o.faction));
            }
          }
          if (rem?.why !== "strike") {
            const rec = { realm: o.realm, key: o.key, why: "owner_off", at: nowSec, by_install: installHash };
            removed.set(rk(o.realm, o.key), rec);
            rowsWritten += 1;
            writes.push({ op: "ownerOff", ...rec });
          }
          continue;
        }
        const removedOk = await this.removeName({ realm: o.realm, faction: o.faction, key: o.key, addedBy: installHash });
        if (removedOk) {
          rowsWritten += 1;
          dirtySeen.add(pk(o.realm, o.faction));
        }
      }

      if (budget.sends >= maxDailyWrites) {
        return {
          rateLimited: false,
          dailyBudget: chars.length > 0 || seen.length > 0 || off.length === 0,
          offApplied: off.length > 0,
          takenOff: [],
          takeoffAsked: [],
        };
      }

      const addrRec = addrHash ? (installs.get(ik(`__addr_new__:${addrHash}`, today)) || { sends: 0, seen: 0 }) : { sends: 0, seen: 0 };
      let ownedCount = await this.countInstallNames(installHash);
      const takenOff = [];
      const takeoffAsked = [];
      let newNamesAdded = 0;
      let newNameBudgetExceeded = false;
      let addrNewLimitExceeded = false;
      for (const c of chars) {
        const rKey = rk(c.realm, c.key);
        const rem = removed.get(rKey);
        if (rem) {
          if (rem.why === "strike" || rem.why === "owner_off") continue;
          if (rem.why === "site_ask") {
            if (rem.by_install === installHash) {
              if (ownedCount >= maxChars) continue;
              removed.delete(rKey);
              rowsWritten += 1;
              writes.push({ op: "clearSiteAsk", realm: c.realm, key: c.key });
              if (takeoffAsked.length < maxChars) {
                takeoffAsked.push({ name: c.name, realm: c.realm, faction: c.faction });
              }
            } else if (nowSec - rem.at < SITE_ASK_TTL_SEC) {
              continue;
            } else {
              if (ownedCount >= maxChars) continue;
              removed.delete(rKey);
              rowsWritten += 1;
            }
          } else if (rem.why === "site_unowned") {
            if (rem.by_install && rem.by_install === installHash) {
              if (ownedCount >= maxChars) continue;
              removed.delete(rKey);
              rowsWritten += 1;
            } else if (nowSec - rem.at < SITE_UNOWNED_TTL_SEC) {
              continue;
            } else {
              if (ownedCount >= maxChars) continue;
              removed.delete(rKey);
              rowsWritten += 1;
            }
          } else if (LEGACY_SITE_WHY.has(rem.why)) {
            if (rem.by_install === installHash) {
              if (!c.relist) {
                if (takeoffAsked.length < maxChars) {
                  takeoffAsked.push({ name: c.name, realm: c.realm, faction: c.faction });
                }
                continue;
              }
              if (ownedCount >= maxChars) continue;
              removed.delete(rKey);
              rowsWritten += 1;
              writes.push({ op: "relistRemoved", realm: c.realm, key: c.key });
            } else {
              continue;
            }
          }
        }
        const existing = names.get(nk(c.realm, c.faction, c.key));
        const isNewOrTakeover = !existing || (existing.added_by !== installHash && existing.confirmed_day < today - OWNERSHIP_DAYS);
        if (isNewOrTakeover && ownedCount < maxChars) {
          if (budget.seen + newNamesAdded >= maxDailyNewNames) {
            newNameBudgetExceeded = true;
            continue;
          }
          if (addrHash && addrRec.sends + newNamesAdded >= maxNewNamesPerAddrDay) {
            addrNewLimitExceeded = true;
            continue;
          }
        }
        const res = await this.upsertName({
          realm: c.realm,
          faction: c.faction,
          key: c.key,
          name: c.name,
          role: c.role,
          confirmedDay: today,
          addedBy: installHash,
          canAdd: ownedCount < maxChars,
        });
        if (res?.changed) {
          rowsWritten += 1;
          dirtySeen.add(pk(c.realm, c.faction));
        }
        if (res?.gained) {
          ownedCount += 1;
          newNamesAdded += 1;
        }
      }

      const seenLimit = Math.max(0, maxSeenPerDay - counts.seen);
      const acceptedSeen = seen.slice(0, seenLimit);
      const dedupedSeen = new Map();
      for (const s of acceptedSeen) {
        const k = nk(s.realm, s.faction, s.key);
        const prev = dedupedSeen.get(k);
        if (!prev || s.at >= prev.at) dedupedSeen.set(k, s);
      }
      for (const s of dedupedSeen.values()) {
        const existing = names.get(nk(s.realm, s.faction, s.key));
        if (!existing || existing.role !== "d") continue;
        const nextPlace = existing.added_by === installHash ? s.place : existing.place;
        const updated = await this.markSeen({ realm: s.realm, faction: s.faction, key: s.key, at: s.at, place: nextPlace });
        if (updated) {
          rowsWritten += 1;
          dirtySeen.add(pk(s.realm, s.faction));
        }
      }

      rowsWritten += dirtySeen.size + (addrHash && newNamesAdded > 0 ? 3 : 2);
      await this.recordSend(installHash, today, acceptedSeen.length);
      const bk = ik("__daily_budget__", today);
      const bCur = installs.get(bk) || { hash: "__daily_budget__", day: today, sends: 0, seen: 0 };
      bCur.sends += rowsWritten;
      bCur.seen += newNamesAdded;
      installs.set(bk, bCur);
      if (addrHash && newNamesAdded > 0) {
        const ak = ik(`__addr_new__:${addrHash}`, today);
        const aCur = installs.get(ak) || { hash: `__addr_new__:${addrHash}`, day: today, sends: 0, seen: 0 };
        aCur.sends += newNamesAdded;
        installs.set(ak, aCur);
      }

      return {
        rateLimited: addrNewLimitExceeded,
        dailyBudget: !addrNewLimitExceeded && newNameBudgetExceeded,
        offApplied: off.length > 0,
        takenOff,
        takeoffAsked,
      };
    },
    async upsertName({ realm, faction, key, name, role, confirmedDay, addedBy, canAdd = true }) {
      const k = nk(realm, faction, key);
      const prev = names.get(k);
      if (!prev) {
        if (!canAdd) return { changed: false, gained: false };
        const row = {
          realm, faction, key, name, role,
          last_open: 0,
          place: 0,
          confirmed_day: confirmedDay,
          added_by: addedBy,
        };
        names.set(k, row);
        writes.push({ op: "upsertName", ...row });
        markDirty(realm, faction);
        return { changed: true, gained: true };
      }
      if (prev.added_by !== addedBy) {
        if (prev.confirmed_day >= confirmedDay - OWNERSHIP_DAYS) {
          return { changed: false, gained: false };
        }
        if (!canAdd) return { changed: false, gained: false };
        const row = {
          realm, faction, key, name, role,
          last_open: prev.last_open,
          place: prev.place,
          confirmed_day: confirmedDay,
          added_by: addedBy,
        };
        names.set(k, row);
        writes.push({ op: "upsertName", ...row });
        markDirty(realm, faction);
        return { changed: true, gained: true };
      }
      if (prev.name === name && prev.role === role && prev.confirmed_day === confirmedDay) {
        return { changed: false, gained: false };
      }
      const row = {
        realm, faction, key, name, role,
        last_open: prev.last_open,
        place: prev.place,
        confirmed_day: confirmedDay,
        added_by: prev.added_by,
      };
      names.set(k, row);
      writes.push({ op: "upsertName", ...row });
      markDirty(realm, faction);
      return { changed: true, gained: false };
    },
    async markSeen({ realm, faction, key, at, place }) {
      const row = names.get(nk(realm, faction, key));
      if (!row || row.role !== "d") return false;
      if (at < row.last_open || (at === row.last_open && place === row.place)) return false;
      row.last_open = at;
      row.place = place;
      writes.push({ op: "markSeen", realm, faction, key, at, place });
      markDirty(realm, faction);
      return true;
    },
    async removeName({ realm, faction, key, addedBy }) {
      const k = nk(realm, faction, key);
      const row = names.get(k);
      if (!row || row.added_by !== addedBy) return false;
      names.delete(k);
      writes.push({ op: "removeName", realm, faction, key, addedBy });
      markDirty(realm, faction);
      return true;
    },
    async removeBothFactions({
      realm,
      key,
      why,
      at,
      today = Math.floor(at / 86400),
      byInstall = "",
      relistCooldownSec = TAKEOFF_RELIST_COOLDOWN_SEC,
    }) {
      const prev = removed.get(rk(realm, key));
      if (why === "site") {
        if (prev?.why === "strike" || prev?.why === "owner_off") return { ok: true, deleted: false };
        if (
          (prev?.why === "site_relisted_1" || prev?.why === "site_relisted_2" || prev?.why === "site_relisted") &&
          relistCooldownSec > 0 &&
          at - prev.at < relistCooldownSec
        ) {
          return { ok: false, cooldown: true };
        }
      }
      let activeOwner = "";
      let staleOwner = "";
      let deletedAny = false;
      for (const faction of ["H", "A"]) {
        const k = nk(realm, faction, key);
        const row = names.get(k);
        if (row) {
          if (why !== "strike") {
            if (row.confirmed_day >= today - OWNERSHIP_DAYS) {
              if (!activeOwner) activeOwner = row.added_by;
            } else if (!staleOwner) {
              staleOwner = row.added_by;
            }
          }
          names.delete(k);
          markDirty(realm, faction);
          deletedAny = true;
        }
      }
      if (why === "strike") {
        const rec = { realm, key, why: "strike", at, by_install: "" };
        removed.set(rk(realm, key), rec);
        writes.push({ op: "removeBothFactions", ...rec });
        return { ok: true, deleted: deletedAny };
      }
      if (prev?.why === "strike" || prev?.why === "owner_off") return { ok: true, deleted: false };
      if (activeOwner) {
        const rec = { realm, key, why: "site_ask", at, by_install: activeOwner };
        removed.set(rk(realm, key), rec);
        writes.push({ op: "removeBothFactions", ...rec });
        return { ok: true, deleted: deletedAny };
      }
      if (!deletedAny && prev?.why === "site_ask" && at - prev.at < SITE_ASK_TTL_SEC) {
        return { ok: true, deleted: false };
      }
      const unownedOwner = staleOwner || byInstall || (prev?.why === "site_ask" ? prev.by_install : "") || "";
      const rec = { realm, key, why: "site_unowned", at, by_install: unownedOwner };
      removed.set(rk(realm, key), rec);
      writes.push({ op: "removeBothFactions", ...rec });
      return { ok: true, deleted: deletedAny };
    },
    async clearRemoved({ realm, key }) {
      removed.delete(rk(realm, key));
      writes.push({ op: "clearRemoved", realm, key });
    },
    // The fake lists are built without channels; test/channels.test.js runs those on the real schema.
    async saveChannels({ installHash, entries, at }) {
      writes.push({ op: "saveChannels", hash: installHash, entries, at });
      return entries.length * 2;
    },
    async saveServers({ installHash, entries, at }) {
      if ((await this.countInstallNames(installHash)) === 0) return 0;
      for (const { id, realm } of entries) serverClaims.set(`${id}\0${installHash}`, { server_id: id, install_hash: installHash, realm, at });
      writes.push({ op: "saveServers", hash: installHash, entries, at });
      return entries.length;
    },
    async checkTakeoffDaily(addrHash, today, maxPerDay) {
      const k = ik(`__addr_takeoff__:${addrHash}`, today);
      const cur = installs.get(k) || { hash: `__addr_takeoff__:${addrHash}`, day: today, sends: 0, seen: 0 };
      if (cur.sends >= maxPerDay) return false;
      cur.sends += 1;
      installs.set(k, cur);
      return true;
    },
    async recordBudgetWrites(today, count) {
      if (!count || count <= 0) return;
      const bk = ik("__daily_budget__", today);
      const bCur = installs.get(bk) || { hash: "__daily_budget__", day: today, sends: 0, seen: 0 };
      bCur.sends += count;
      installs.set(bk, bCur);
    },
    getServerTally() {
      const tally = new Map();
      for (const c of serverClaims.values()) {
        const k = `${c.server_id}\0${c.realm}`;
        tally.set(k, { server_id: c.server_id, realm: c.realm, n: (tally.get(k)?.n || 0) + 1 });
      }
      return [...tally.values()];
    },
    async forgetInstall(hash) {
      for (const [k, c] of serverClaims.entries()) if (c.install_hash === hash) serverClaims.delete(k);
      let deleted = 0;
      for (const [k, row] of names.entries()) {
        if (row.added_by === hash) {
          names.delete(k);
          markDirty(row.realm, row.faction);
          deleted++;
        }
      }
      writes.push({ op: "forgetInstall", hash, deleted });
      return deleted;
    },
    async isRemoved(realm, key) {
      const rec = removed.get(rk(realm, key));
      return rec ? { why: rec.why, by_install: rec.by_install } : null;
    },
    async countToday(hash, day) {
      const rec = installs.get(ik(hash, day));
      return rec ? { sends: rec.sends, seen: rec.seen } : { sends: 0, seen: 0 };
    },
    async recordSend(hash, day, seenCount) {
      const k = ik(hash, day);
      const cur = installs.get(k) || { hash, day, sends: 0, seen: 0 };
      cur.sends += 1;
      cur.seen += seenCount;
      installs.set(k, cur);
      writes.push({ op: "recordSend", ...cur });
    },
    async countInstallNames(hash) {
      let n = 0;
      for (const row of names.values()) if (row.added_by === hash) n++;
      return n;
    },
    async hasName(realm, faction, key) {
      return names.has(nk(realm, faction, key));
    },
    async dropOlderThan(cutoffDay, today) {
      for (const [k, row] of names.entries()) {
        if (row.confirmed_day < cutoffDay) {
          names.delete(k);
          markDirty(row.realm, row.faction);
        }
      }
      for (const [k, row] of installs.entries()) {
        if (row.day < today) installs.delete(k);
      }
      for (const [k, row] of versions.entries()) {
        if (row.day < today - 365) versions.delete(k);
      }
      writes.push({ op: "dropOlderThan", cutoffDay, today });
    },
    async countVersion({ day, version, dropped }) {
      const key = ik(version, day);
      const cur = versions.get(key) || { day, version, sends: 0, dropped: 0 };
      cur.sends += 1;
      if (dropped) cur.dropped += 1;
      versions.set(key, cur);
    },
    versionCounts() {
      return [...versions.values()].sort((a, b) => a.day - b.day || (a.version < b.version ? -1 : 1));
    },
    getName(realm, faction, key) {
      return names.get(nk(realm, faction, key)) || null;
    },
    isDirty(realm, faction) {
      const rec = lists.get(pk(realm, faction));
      return rec ? rec.dirty === 1 : false;
    },
    clearDirty(realm, faction) {
      const rec = lists.get(pk(realm, faction));
      if (rec) rec.dirty = 0;
    },
    markDirty(realm, faction) {
      markDirty(realm, faction);
    },
    async getDirtyLists() {
      const out = [];
      for (const cur of lists.values()) {
        if (cur.dirty === 1) out.push({ realm: cur.realm, faction: cur.faction, ver: cur.ver, made: cur.made });
      }
      return out;
    },
    async getNamesForList(realm, faction) {
      const out = [];
      for (const row of names.values()) {
        if (row.realm === realm && row.faction === faction) out.push(row);
      }
      return out;
    },
    async saveList(realm, faction, body, made, expectedVer) {
      const key = pk(realm, faction);
      const cur = lists.get(key);
      const stillSameVer = !cur || expectedVer === undefined || cur.ver === expectedVer;
      lists.set(key, {
        realm,
        faction,
        body,
        made,
        dirty: stillSameVer ? 0 : 1,
        ver: cur?.ver || 0,
      });
    },
    async getList(realm, faction) {
      const cur = lists.get(pk(realm, faction));
      return cur ? { body: cur.body, made: cur.made } : null;
    },
    countNamesSync() {
      return names.size;
    },
  });
}

import { CHANNEL_REFRESH_SEC } from "./channels.js";
import { TAKEOFF_RELIST_COOLDOWN_SEC } from "./check.js";
import { LEGACY_SITE_WHY, OWNERSHIP_DAYS, SITE_ASK_TTL_SEC, SITE_UNOWNED_TTL_SEC, assertStore } from "./store.js";

/** Create a Cloudflare D1-backed store; every query uses a primary key or index. */
export function createD1Store(db) {
  const q = (sql, ...args) => db.prepare(sql).bind(...args);
  const markDirtyStmt = (realm, faction) =>
    q(
      "INSERT INTO lists (realm, faction, body, made, dirty, ver) VALUES (?, ?, '', 0, 1, 1) " +
        "ON CONFLICT(realm, faction) DO UPDATE SET dirty = 1, ver = ver + 1",
      realm,
      faction,
    );
  const markDirty = (realm, faction) => markDirtyStmt(realm, faction).run();

  return assertStore({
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
      const nk = (r, f, k) => `${r}\0${f}\0${k}`;
      const rk = (r, k) => `${r}\0${k}`;
      const pk = (r, f) => `${r}\0${f}`;

      const limitStmts = [
        q("SELECT sends, seen FROM installs WHERE hash = ? AND day = ?", installHash, today),
        q("SELECT sends, seen FROM installs WHERE hash = ? AND day = ?", "__daily_budget__", today),
        q("SELECT COUNT(*) AS cnt FROM names WHERE added_by = ?", installHash),
      ];
      if (addrHash) {
        limitStmts.push(q("SELECT sends, seen FROM installs WHERE hash = ? AND day = ?", `__addr_new__:${addrHash}`, today));
      }

      const limitRes = await db.batch(limitStmts);
      const countRow = limitRes[0]?.results?.[0];
      const counts = countRow ? { sends: countRow.sends, seen: countRow.seen } : { sends: 0, seen: 0 };
      if (counts.sends >= maxSendsPerDay) {
        return { rateLimited: true, dailyBudget: false, takenOff: [], takeoffAsked: [] };
      }
      const budgetRow = limitRes[1]?.results?.[0];
      const budgetRows = budgetRow ? budgetRow.sends : 0;
      const budgetNewNames = budgetRow ? budgetRow.seen : 0;
      if (budgetRows >= maxDailyWrites && off.length === 0) {
        return {
          rateLimited: false,
          dailyBudget: true,
          offApplied: false,
          takenOff: [],
          takeoffAsked: [],
        };
      }

      let ownedCount = limitRes[2]?.results?.[0] ? Number(limitRes[2].results[0].cnt) : 0;
      const addrNewRow = addrHash ? limitRes[3]?.results?.[0] : null;
      const addrNewNames = addrNewRow ? addrNewRow.sends : 0;

      const nameKeysToRead = new Map();
      const remKeysToRead = new Map();
      for (const o of off) {
        const k = nk(o.realm, o.faction, o.key);
        if (!nameKeysToRead.has(k)) nameKeysToRead.set(k, { realm: o.realm, faction: o.faction, key: o.key });
        if (o.owner_off) {
          const rKey = rk(o.realm, o.key);
          if (!remKeysToRead.has(rKey)) remKeysToRead.set(rKey, { realm: o.realm, key: o.key });
        }
      }
      if (budgetRows < maxDailyWrites) {
        for (const c of chars) {
          const rKey = rk(c.realm, c.key);
          if (!remKeysToRead.has(rKey)) remKeysToRead.set(rKey, { realm: c.realm, key: c.key });
          const nKey = nk(c.realm, c.faction, c.key);
          if (!nameKeysToRead.has(nKey)) nameKeysToRead.set(nKey, { realm: c.realm, faction: c.faction, key: c.key });
        }
        for (const s of seen) {
          const nKey = nk(s.realm, s.faction, s.key);
          if (!nameKeysToRead.has(nKey)) nameKeysToRead.set(nKey, { realm: s.realm, faction: s.faction, key: s.key });
        }
      }

      const nameList = [...nameKeysToRead.values()];
      const remList = [...remKeysToRead.values()];
      const entityReadStmts = [];
      for (const n of nameList) {
        entityReadStmts.push(
          q(
            "SELECT realm, faction, key, name, role, last_open, place, confirmed_day, added_by " +
              "FROM names WHERE realm = ? AND faction = ? AND key = ?",
            n.realm,
            n.faction,
            n.key,
          ),
        );
      }
      for (const r of remList) {
        entityReadStmts.push(q("SELECT realm, key, why, at, by_install FROM removed WHERE realm = ? AND key = ?", r.realm, r.key));
      }
      const nameMap = new Map();
      const remMap = new Map();
      if (entityReadStmts.length > 0) {
        const readRes = await db.batch(entityReadStmts);
        let idx = 0;
        for (let i = 0; i < nameList.length; i++) {
          const row = readRes[idx++]?.results?.[0];
          if (row) nameMap.set(nk(row.realm, row.faction, row.key), row);
        }
        for (let i = 0; i < remList.length; i++) {
          const row = readRes[idx++]?.results?.[0];
          if (row) remMap.set(rk(row.realm, row.key), row);
        }
      }

      const writeStmts = [];
      const dirtyLists = new Set();

      for (const o of off) {
        const k = nk(o.realm, o.faction, o.key);
        const prev = nameMap.get(k);
        const rKey = rk(o.realm, o.key);
        const rem = remMap.get(rKey);
        if (o.owner_off) {
          const ownsName = Boolean(prev && prev.added_by === installHash);
          const ownsRemoved = Boolean(rem && rem.by_install === installHash);
          if (!ownsName && !ownsRemoved) continue;
          if (ownsName) {
            writeStmts.push(
              q("DELETE FROM names WHERE realm = ? AND faction = ? AND key = ? AND added_by = ?", o.realm, o.faction, o.key, installHash),
            );
            nameMap.delete(k);
            ownedCount = Math.max(0, ownedCount - 1);
            dirtyLists.add(pk(o.realm, o.faction));
          }
          if (rem?.why !== "strike") {
            writeStmts.push(
              q(
                "INSERT INTO removed (realm, key, why, at, by_install) VALUES (?, ?, 'owner_off', ?, ?) " +
                  "ON CONFLICT(realm, key) DO UPDATE SET why = 'owner_off', at = excluded.at, by_install = excluded.by_install " +
                  "WHERE removed.why != 'strike'",
                o.realm, o.key, nowSec, installHash,
              ),
            );
            remMap.set(rKey, { realm: o.realm, key: o.key, why: "owner_off", at: nowSec, by_install: installHash });
          }
          continue;
        }
        if (!prev || prev.added_by !== installHash) continue;
        writeStmts.push(
          q("DELETE FROM names WHERE realm = ? AND faction = ? AND key = ? AND added_by = ?", o.realm, o.faction, o.key, installHash),
        );
        nameMap.delete(k);
        ownedCount = Math.max(0, ownedCount - 1);
        dirtyLists.add(pk(o.realm, o.faction));
      }

      if (budgetRows >= maxDailyWrites) {
        for (const rf of dirtyLists) {
          const sep = rf.indexOf("\0");
          writeStmts.push(markDirtyStmt(rf.slice(0, sep), rf.slice(sep + 1)));
        }
        if (writeStmts.length > 0) await db.batch(writeStmts);
        return {
          rateLimited: false,
          dailyBudget: chars.length > 0 || seen.length > 0 || off.length === 0,
          offApplied: off.length > 0,
          takenOff: [],
          takeoffAsked: [],
        };
      }

      const takenOff = [];
      const takeoffAsked = [];
      let newNamesAdded = 0;
      let newNameBudgetExceeded = false;
      let addrNewLimitExceeded = false;
      for (const c of chars) {
        const rKey = rk(c.realm, c.key);
        const rem = remMap.get(rKey);
        if (rem) {
          if (rem.why === "strike" || rem.why === "owner_off") continue;
          if (rem.why === "site_ask") {
            if (rem.by_install === installHash) {
              if (ownedCount >= maxChars) continue;
              writeStmts.push(
                q("DELETE FROM removed WHERE realm = ? AND key = ? AND why = 'site_ask'", c.realm, c.key),
              );
              remMap.delete(rKey);
              if (takeoffAsked.length < maxChars) {
                takeoffAsked.push({ name: c.name, realm: c.realm, faction: c.faction });
              }
            } else if (nowSec - rem.at < SITE_ASK_TTL_SEC) {
              continue;
            } else {
              if (ownedCount >= maxChars) continue;
              writeStmts.push(
                q("DELETE FROM removed WHERE realm = ? AND key = ? AND why = 'site_ask'", c.realm, c.key),
              );
              remMap.delete(rKey);
            }
          } else if (rem.why === "site_unowned") {
            if (rem.by_install && rem.by_install === installHash) {
              if (ownedCount >= maxChars) continue;
              writeStmts.push(
                q("DELETE FROM removed WHERE realm = ? AND key = ? AND why = 'site_unowned'", c.realm, c.key),
              );
              remMap.delete(rKey);
            } else if (nowSec - rem.at < SITE_UNOWNED_TTL_SEC) {
              continue;
            } else {
              if (ownedCount >= maxChars) continue;
              writeStmts.push(
                q("DELETE FROM removed WHERE realm = ? AND key = ? AND why = 'site_unowned'", c.realm, c.key),
              );
              remMap.delete(rKey);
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
              writeStmts.push(
                q("DELETE FROM removed WHERE realm = ? AND key = ? AND why = ?", c.realm, c.key, rem.why),
              );
              remMap.delete(rKey);
            } else {
              continue;
            }
          }
        }

        const k = nk(c.realm, c.faction, c.key);
        const prev = nameMap.get(k);
        if (!prev) {
          if (ownedCount >= maxChars) continue;
          if (budgetNewNames + newNamesAdded >= maxDailyNewNames) {
            newNameBudgetExceeded = true;
            continue;
          }
          if (addrHash && addrNewNames + newNamesAdded >= maxNewNamesPerAddrDay) {
            addrNewLimitExceeded = true;
            continue;
          }
          writeStmts.push(
            q(
              "INSERT INTO names (realm, faction, key, name, role, last_open, place, confirmed_day, added_by) " +
                "VALUES (?, ?, ?, ?, ?, 0, 0, ?, ?) ON CONFLICT(realm, faction, key) DO UPDATE SET " +
                "name = excluded.name, role = excluded.role, confirmed_day = excluded.confirmed_day, " +
                `added_by = CASE WHEN names.confirmed_day < excluded.confirmed_day - ${OWNERSHIP_DAYS} THEN excluded.added_by ELSE names.added_by END ` +
                `WHERE names.added_by = excluded.added_by OR names.confirmed_day < excluded.confirmed_day - ${OWNERSHIP_DAYS}`,
              c.realm, c.faction, c.key, c.name, c.role, today, installHash,
            ),
          );
          nameMap.set(k, {
            realm: c.realm, faction: c.faction, key: c.key, name: c.name, role: c.role,
            last_open: 0, place: 0, confirmed_day: today, added_by: installHash,
          });
          ownedCount += 1;
          newNamesAdded += 1;
          dirtyLists.add(pk(c.realm, c.faction));
        } else if (prev.added_by !== installHash) {
          if (prev.confirmed_day >= today - OWNERSHIP_DAYS || ownedCount >= maxChars) continue;
          if (budgetNewNames + newNamesAdded >= maxDailyNewNames) {
            newNameBudgetExceeded = true;
            continue;
          }
          if (addrHash && addrNewNames + newNamesAdded >= maxNewNamesPerAddrDay) {
            addrNewLimitExceeded = true;
            continue;
          }
          writeStmts.push(
            q(
              "UPDATE names SET name = ?, role = ?, confirmed_day = ?, added_by = ? " +
                "WHERE realm = ? AND faction = ? AND key = ? AND confirmed_day < ?",
              c.name, c.role, today, installHash, c.realm, c.faction, c.key, today - OWNERSHIP_DAYS,
            ),
          );
          prev.name = c.name;
          prev.role = c.role;
          prev.confirmed_day = today;
          prev.added_by = installHash;
          ownedCount += 1;
          newNamesAdded += 1;
          dirtyLists.add(pk(c.realm, c.faction));
        } else {
          if (prev.name === c.name && prev.role === c.role && prev.confirmed_day === today) continue;
          writeStmts.push(
            q(
              "UPDATE names SET name = ?, role = ?, confirmed_day = ? " +
                "WHERE realm = ? AND faction = ? AND key = ? AND added_by = ?",
              c.name, c.role, today, c.realm, c.faction, c.key, installHash,
            ),
          );
          if (prev.name !== c.name || prev.role !== c.role) {
            dirtyLists.add(pk(c.realm, c.faction));
          }
          prev.name = c.name;
          prev.role = c.role;
          prev.confirmed_day = today;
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
        const prev = nameMap.get(nk(s.realm, s.faction, s.key));
        if (!prev || prev.role !== "d") continue;
        const nextPlace = prev.added_by === installHash ? s.place : prev.place;
        if (s.at < prev.last_open || (s.at === prev.last_open && nextPlace === prev.place)) {
          continue;
        }
        writeStmts.push(
          q(
            "UPDATE names SET last_open = ?, place = ? WHERE realm = ? AND faction = ? AND key = ? AND role = 'd' " +
              "AND (last_open < ? OR (last_open = ? AND place != ?))",
            s.at, nextPlace, s.realm, s.faction, s.key, s.at, s.at, nextPlace,
          ),
        );
        prev.last_open = s.at;
        prev.place = nextPlace;
        dirtyLists.add(pk(s.realm, s.faction));
      }

      for (const rf of dirtyLists) {
        const sep = rf.indexOf("\0");
        writeStmts.push(markDirtyStmt(rf.slice(0, sep), rf.slice(sep + 1)));
      }

      const extraInstallRows = addrHash && newNamesAdded > 0 ? 3 : 2;
      const rowsWritten = writeStmts.length + extraInstallRows;
      writeStmts.push(
        q(
          "INSERT INTO installs (hash, day, sends, seen) VALUES (?, ?, 1, ?) " +
            "ON CONFLICT(hash, day) DO UPDATE SET sends = sends + 1, seen = seen + excluded.seen",
          installHash, today, acceptedSeen.length,
        ),
        q(
          "INSERT INTO installs (hash, day, sends, seen) VALUES ('__daily_budget__', ?, ?, ?) " +
            "ON CONFLICT(hash, day) DO UPDATE SET sends = sends + excluded.sends, seen = seen + excluded.seen",
          today, rowsWritten, newNamesAdded,
        ),
      );
      if (addrHash && newNamesAdded > 0) {
        writeStmts.push(
          q(
            "INSERT INTO installs (hash, day, sends, seen) VALUES (?, ?, ?, 0) " +
              "ON CONFLICT(hash, day) DO UPDATE SET sends = sends + excluded.sends",
            `__addr_new__:${addrHash}`, today, newNamesAdded,
          ),
        );
      }

      await db.batch(writeStmts);
      return {
        rateLimited: addrNewLimitExceeded,
        dailyBudget: !addrNewLimitExceeded && newNameBudgetExceeded,
        offApplied: off.length > 0,
        takenOff,
        takeoffAsked,
      };
    },
    async upsertName({ realm, faction, key, name, role, confirmedDay, addedBy, canAdd = true }) {
      const prev = await q(
        "SELECT name, role, confirmed_day, added_by FROM names WHERE realm = ? AND faction = ? AND key = ?",
        realm, faction, key,
      ).first();
      if (!prev) {
        if (!canAdd) return { changed: false, gained: false };
        const res = await q(
          "INSERT INTO names (realm, faction, key, name, role, last_open, place, confirmed_day, added_by) " +
            "VALUES (?, ?, ?, ?, ?, 0, 0, ?, ?) ON CONFLICT(realm, faction, key) DO UPDATE SET " +
            "name = excluded.name, role = excluded.role, confirmed_day = excluded.confirmed_day, " +
            `added_by = CASE WHEN names.confirmed_day < excluded.confirmed_day - ${OWNERSHIP_DAYS} THEN excluded.added_by ELSE names.added_by END ` +
            `WHERE names.added_by = excluded.added_by OR names.confirmed_day < excluded.confirmed_day - ${OWNERSHIP_DAYS}`,
          realm, faction, key, name, role, confirmedDay, addedBy,
        ).run();
        if (res?.meta?.changes > 0) {
          await markDirty(realm, faction);
          return { changed: true, gained: true };
        }
        return { changed: false, gained: false };
      }
      if (prev.added_by !== addedBy) {
        if (prev.confirmed_day >= confirmedDay - OWNERSHIP_DAYS) {
          return { changed: false, gained: false };
        }
        if (!canAdd) return { changed: false, gained: false };
        const res = await q(
          "UPDATE names SET name = ?, role = ?, confirmed_day = ?, added_by = ? " +
            "WHERE realm = ? AND faction = ? AND key = ? AND confirmed_day < ?",
          name, role, confirmedDay, addedBy, realm, faction, key, confirmedDay - OWNERSHIP_DAYS,
        ).run();
        if (res?.meta?.changes > 0) {
          await markDirty(realm, faction);
          return { changed: true, gained: true };
        }
        return { changed: false, gained: false };
      }
      if (prev.name === name && prev.role === role && prev.confirmed_day === confirmedDay) {
        return { changed: false, gained: false };
      }
      const res = await q(
        "UPDATE names SET name = ?, role = ?, confirmed_day = ? " +
          "WHERE realm = ? AND faction = ? AND key = ? AND added_by = ?",
        name, role, confirmedDay, realm, faction, key, addedBy,
      ).run();
      if (res?.meta?.changes > 0) {
        await markDirty(realm, faction);
        return { changed: true, gained: false };
      }
      return { changed: false, gained: false };
    },
    async markSeen({ realm, faction, key, at, place }) {
      const res = await q(
        "UPDATE names SET last_open = ?, place = ? WHERE realm = ? AND faction = ? AND key = ? AND role = 'd' " +
          "AND (last_open < ? OR (last_open = ? AND place != ?))",
        at, place, realm, faction, key, at, at, place,
      ).run();
      if (res?.meta?.changes > 0) {
        await markDirty(realm, faction);
        return true;
      }
      return false;
    },
    async removeName({ realm, faction, key, addedBy }) {
      const res = await q(
        "DELETE FROM names WHERE realm = ? AND faction = ? AND key = ? AND added_by = ?",
        realm, faction, key, addedBy,
      ).run();
      if (res?.meta?.changes > 0) {
        await markDirty(realm, faction);
        return true;
      }
      return false;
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
      const prev = why === "site"
        ? await q("SELECT why, at, by_install FROM removed WHERE realm = ? AND key = ?", realm, key).first()
        : null;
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
      if (why !== "strike") {
        for (const f of ["H", "A"]) {
          const r = await q(
            "SELECT added_by, confirmed_day FROM names WHERE realm = ? AND faction = ? AND key = ?",
            realm, f, key,
          ).first();
          if (r?.added_by) {
            if (r.confirmed_day >= today - OWNERSHIP_DAYS) {
              if (!activeOwner) activeOwner = r.added_by;
            } else if (!staleOwner) {
              staleOwner = r.added_by;
            }
          }
        }
      }
      let deletedAny = false;
      for (const f of ["H", "A"]) {
        const res = await q("DELETE FROM names WHERE realm = ? AND faction = ? AND key = ?", realm, f, key).run();
        if (res?.meta?.changes > 0) {
          await markDirty(realm, f);
          deletedAny = true;
        }
      }
      if (why === "strike") {
        await q(
          "INSERT INTO removed (realm, key, why, at, by_install) VALUES (?, ?, 'strike', ?, '') " +
            "ON CONFLICT(realm, key) DO UPDATE SET why = 'strike', at = excluded.at, by_install = ''",
          realm, key, at,
        ).run();
        return { ok: true, deleted: deletedAny };
      }
      if (activeOwner) {
        await q(
          "INSERT INTO removed (realm, key, why, at, by_install) VALUES (?, ?, 'site_ask', ?, ?) " +
            "ON CONFLICT(realm, key) DO UPDATE SET why = 'site_ask', at = excluded.at, by_install = excluded.by_install " +
            "WHERE removed.why NOT IN ('strike', 'owner_off')",
          realm, key, at, activeOwner,
        ).run();
        return { ok: true, deleted: deletedAny };
      }
      if (!deletedAny && prev?.why === "site_ask" && at - prev.at < SITE_ASK_TTL_SEC) {
        return { ok: true, deleted: false };
      }
      const unownedOwner = staleOwner || byInstall || (prev?.why === "site_ask" ? prev.by_install : "") || "";
      await q(
        "INSERT INTO removed (realm, key, why, at, by_install) VALUES (?, ?, 'site_unowned', ?, ?) " +
          "ON CONFLICT(realm, key) DO UPDATE SET why = 'site_unowned', at = excluded.at, by_install = excluded.by_install " +
          "WHERE removed.why NOT IN ('strike', 'owner_off')",
        realm, key, at, unownedOwner,
      ).run();
      return { ok: true, deleted: deletedAny };
    },
    async clearRemoved({ realm, key }) {
      await q("DELETE FROM removed WHERE realm = ? AND key = ?", realm, key).run();
    },
    /** One report per install and world. Only from an install with a name on that list: the same limits then hold. */
    async saveChannels({ installHash, entries, at }) {
      let written = 0;
      for (const { realm, faction, live, dead } of entries) {
        const own = await q("SELECT 1 AS ok FROM names WHERE added_by = ? AND realm = ? AND faction = ? LIMIT 1", installHash, realm, faction).first();
        if (!own) continue;
        const csv = dead.join(",");
        const prev = await q(
          "SELECT at, live, dead FROM channel_reports WHERE realm = ? AND faction = ? AND hash = ?",
          realm, faction, installHash,
        ).first();
        if (prev && prev.live === live && prev.dead === csv && at - prev.at < CHANNEL_REFRESH_SEC) continue;
        await q(
          "INSERT INTO channel_reports (realm, faction, hash, at, live, dead) VALUES (?, ?, ?, ?, ?, ?) " +
            "ON CONFLICT(realm, faction, hash) DO UPDATE SET at = excluded.at, live = excluded.live, dead = excluded.dead",
          realm, faction, installHash, at, live, csv,
        ).run();
        await markDirty(realm, faction);
        written += 2;
      }
      return written;
    },
    /** One claim per server id and install; requires an owned character in names. */
    async saveServers({ installHash, entries, at }) {
      const own = await q("SELECT 1 AS ok FROM names WHERE added_by = ? LIMIT 1", installHash).first();
      if (!own) return 0;
      let written = 0;
      for (const { id, realm } of entries) {
        await q(
          "INSERT INTO server_claims (server_id, install_hash, realm, at) VALUES (?, ?, ?, ?) " +
            "ON CONFLICT(server_id, install_hash) DO UPDATE SET realm = excluded.realm, at = excluded.at",
          id, installHash, realm, at,
        ).run();
        written += 1;
      }
      return written;
    },
    async checkTakeoffDaily(addrHash, today, maxPerDay) {
      const key = `__addr_takeoff__:${addrHash}`;
      const row = await q("SELECT sends FROM installs WHERE hash = ? AND day = ?", key, today).first();
      if ((row?.sends || 0) >= maxPerDay) return false;
      await q(
        "INSERT INTO installs (hash, day, sends, seen) VALUES (?, ?, 1, 0) " +
          "ON CONFLICT(hash, day) DO UPDATE SET sends = sends + 1",
        key, today,
      ).run();
      return true;
    },
    async recordBudgetWrites(today, count) {
      if (!count || count <= 0) return;
      await q(
        "INSERT INTO installs (hash, day, sends, seen) VALUES ('__daily_budget__', ?, ?, 0) " +
          "ON CONFLICT(hash, day) DO UPDATE SET sends = sends + excluded.sends",
        today, count,
      ).run();
    },
    async forgetInstall(hash) {
      let dirtyCount = 0;
      try {
        await q("DELETE FROM server_claims WHERE install_hash = ?", hash).run();
      } catch {
        console.error("server claims not cleared");
      }
      try {
        const worlds = await q("SELECT realm, faction FROM channel_reports WHERE hash = ?", hash).all();
        const cr = await q("DELETE FROM channel_reports WHERE hash = ?", hash).run();
        for (const r of worlds?.results || []) await markDirty(r.realm, r.faction);
        dirtyCount += cr?.meta?.changes || 0;
      } catch {
        console.error("channel reports not cleared");
      }
      const pairs = await q("SELECT DISTINCT realm, faction FROM names WHERE added_by = ?", hash).all();
      const res = await q("DELETE FROM names WHERE added_by = ?", hash).run();
      for (const r of pairs?.results || []) await markDirty(r.realm, r.faction);
      return (res?.meta?.changes || 0) + dirtyCount;
    },
    async isRemoved(realm, key) {
      const r = await q("SELECT why, by_install FROM removed WHERE realm = ? AND key = ?", realm, key).first();
      return r ? { why: r.why, by_install: r.by_install } : null;
    },
    async countToday(hash, day) {
      const r = await q("SELECT sends, seen FROM installs WHERE hash = ? AND day = ?", hash, day).first();
      return r ? { sends: r.sends, seen: r.seen } : { sends: 0, seen: 0 };
    },
    async recordSend(hash, day, seenCount) {
      await q(
        "INSERT INTO installs (hash, day, sends, seen) VALUES (?, ?, 1, ?) " +
          "ON CONFLICT(hash, day) DO UPDATE SET sends = sends + 1, seen = seen + excluded.seen",
        hash, day, seenCount,
      ).run();
    },
    async countInstallNames(hash) {
      const r = await q("SELECT COUNT(*) AS cnt FROM names WHERE added_by = ?", hash).first();
      return r ? Number(r.cnt) : 0;
    },
    async hasName(realm, faction, key) {
      return Boolean(await q("SELECT 1 AS ok FROM names WHERE realm = ? AND faction = ? AND key = ?", realm, faction, key).first());
    },
    async countVersion({ day, version, dropped }) {
      await q(
        "INSERT INTO helper_versions (day, version, sends, dropped) VALUES (?, ?, 1, ?) " +
          "ON CONFLICT(day, version) DO UPDATE SET sends = sends + 1, dropped = dropped + excluded.dropped",
        day, version, dropped ? 1 : 0,
      ).run();
    },
    async dropOlderThan(cutoffDay, today) {
      const pairs = await q("SELECT DISTINCT realm, faction FROM names WHERE confirmed_day < ?", cutoffDay).all();
      await q("DELETE FROM names WHERE confirmed_day < ?", cutoffDay).run();
      for (const r of pairs?.results || []) await markDirty(r.realm, r.faction);
      await q("DELETE FROM installs WHERE day < ?", today).run();
      try {
        await q("DELETE FROM helper_versions WHERE day < ?", today - 365).run();
      } catch {
        console.error("helper versions not cleared");
      }
    },
  });
}

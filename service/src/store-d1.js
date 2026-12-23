import { CHANNEL_REFRESH_SEC } from "./channels.js";
import {
  ADDR_REFRESH_RESERVE,
  DAILY_REFRESH_RESERVE,
  MAX_DAILY_WRITES,
  MAX_WRITES_PER_ADDR_DAY,
  TAKEOFF_RELIST_COOLDOWN_SEC,
} from "./check.js";
import {
  BUSY_SEEN_STEP_SEC,
  OWNERSHIP_DAYS,
  assertStore,
  heldByOther,
  maySignOff,
  otherSide,
  removalAnswer,
  writeShare,
} from "./store.js";

/** An unchanged server claim is written again at most this often. */
const SERVER_REFRESH_SEC = 86400;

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
      maxDailyWrites = MAX_DAILY_WRITES,
      refreshReserve = DAILY_REFRESH_RESERVE,
      maxWritesPerAddrDay = MAX_WRITES_PER_ADDR_DAY,
      addrRefreshReserve = ADDR_REFRESH_RESERVE,
      maxDailyNewNames = 5000,
      maxNewNamesPerAddrDay = 100,
      maxSendsPerDay = 60,
      maxSeenPerDay = 1000,
      extraRows = 0,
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
        return { rateLimited: true, dailyBudget: false, takenOff: [], takeoffAsked: [], refused: [] };
      }
      const budgetRow = limitRes[1]?.results?.[0];
      const budgetRows = budgetRow ? budgetRow.sends : 0;
      const budgetNewNames = budgetRow ? budgetRow.seen : 0;
      const addrRow = addrHash ? limitRes[3]?.results?.[0] : null;
      const addrNewNames = addrRow ? addrRow.sends : 0;
      const { share, dayFull } = writeShare({
        dayRows: budgetRows,
        addrRows: addrRow ? addrRow.seen : 0,
        maxDailyWrites,
        refreshReserve,
        maxWritesPerAddrDay,
        addrRefreshReserve,
      });
      const overLimit = { rateLimited: !dayFull, dailyBudget: dayFull, takenOff: [], takeoffAsked: [], refused: [] };
      if (off.length === 0 && (share === "none" || (share === "refresh" && chars.length === 0))) {
        return { ...overLimit, offApplied: false };
      }

      let ownedCount = limitRes[2]?.results?.[0] ? Number(limitRes[2].results[0].cnt) : 0;

      // One read brings both sides of a character: they have one holder.
      const bothSides = new Map();
      const nameKeysToRead = new Map();
      const remKeysToRead = new Map();
      const readBoth = (e) => {
        bothSides.set(rk(e.realm, e.key), { realm: e.realm, key: e.key });
        remKeysToRead.set(rk(e.realm, e.key), { realm: e.realm, key: e.key });
      };
      for (const o of off) if (o.owner_off) readBoth(o);
      if (share !== "none") for (const c of chars) readBoth(c);
      for (const e of share === "all" ? [...off, ...seen] : off) {
        if (!bothSides.has(rk(e.realm, e.key))) {
          nameKeysToRead.set(nk(e.realm, e.faction, e.key), { realm: e.realm, faction: e.faction, key: e.key });
        }
      }

      const nameList = [...nameKeysToRead.values()];
      const remList = [...remKeysToRead.values()];
      const entityReadStmts = [];
      for (const n of bothSides.values()) {
        entityReadStmts.push(
          q(
            "SELECT realm, faction, key, name, role, last_open, place, confirmed_day, added_by " +
              "FROM names WHERE realm = ? AND faction IN ('H', 'A') AND key = ?",
            n.realm,
            n.key,
          ),
        );
      }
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
        for (let i = 0; i < bothSides.size + nameList.length; i++) {
          for (const row of readRes[idx++]?.results || []) nameMap.set(nk(row.realm, row.faction, row.key), row);
        }
        for (let i = 0; i < remList.length; i++) {
          const row = readRes[idx++]?.results?.[0];
          if (row) remMap.set(rk(row.realm, row.key), row);
        }
      }

      const writeStmts = [];
      const dirtyLists = new Set();
      const signedOff = new Set();
      const otherSideHeld = (e) => heldByOther(nameMap.get(nk(e.realm, otherSide(e.faction), e.key)), installHash, today);

      for (const o of off) {
        const k = nk(o.realm, o.faction, o.key);
        const prev = nameMap.get(k);
        const rKey = rk(o.realm, o.key);
        const rem = remMap.get(rKey);
        if (o.owner_off) {
          const ownsName = prev?.added_by === installHash;
          if (!maySignOff({ row: prev, rem, installHash })) continue;
          signedOff.add(rKey);
          if (ownsName) {
            writeStmts.push(
              q("DELETE FROM names WHERE realm = ? AND faction = ? AND key = ? AND added_by = ?", o.realm, o.faction, o.key, installHash),
            );
            nameMap.delete(k);
            ownedCount = Math.max(0, ownedCount - 1);
            dirtyLists.add(pk(o.realm, o.faction));
          }
          if (rem?.why !== "strike" && rem?.why !== "owner_off" && !otherSideHeld(o)) {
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

      if (share === "none") {
        for (const rf of dirtyLists) {
          const sep = rf.indexOf("\0");
          writeStmts.push(markDirtyStmt(rf.slice(0, sep), rf.slice(sep + 1)));
        }
        if (writeStmts.length > 0) await db.batch(writeStmts);
        return {
          ...overLimit,
          rateLimited: overLimit.rateLimited && chars.length > 0,
          dailyBudget: overLimit.dailyBudget && chars.length > 0,
          offApplied: true,
        };
      }

      const takenOff = [];
      const refused = [];
      const refuse = (c, why) => refused.push({ name: c.name, realm: c.realm, faction: c.faction, why });
      const takeoffAsked = [];
      let newNamesAdded = 0;
      let newNameBudgetExceeded = false;
      let addrNewLimitExceeded = false;
      let shareExceeded = false;
      for (const c of chars) {
        const rKey = rk(c.realm, c.key);
        const rem = remMap.get(rKey);
        const { list, ask } = removalAnswer(rem, installHash, nowSec, c.relist);
        if (!list || signedOff.has(rKey)) {
          if (ask) takeoffAsked.push({ name: c.name, realm: c.realm, faction: c.faction });
          else if (rem?.why !== "strike") refuse(c, "taken_off"); // a removal by the team is not reported
          continue;
        }
        const k = nk(c.realm, c.faction, c.key);
        const prev = nameMap.get(k);
        if (prev?.added_by !== installHash) {
          if (heldByOther(prev, installHash, today) || otherSideHeld(c)) {
            refuse(c, "other_helper");
            continue;
          }
          if (ownedCount >= maxChars) {
            refuse(c, "too_many");
            continue;
          }
          // A name the website took off its own install counts as already listed.
          if (share === "refresh" && !(rem?.why === "site_ask" && rem.by_install === installHash)) {
            shareExceeded = true;
            continue;
          }
          if (budgetNewNames + newNamesAdded >= maxDailyNewNames) {
            newNameBudgetExceeded = true;
            continue;
          }
          if (addrHash && addrNewNames + newNamesAdded >= maxNewNamesPerAddrDay) {
            addrNewLimitExceeded = true;
            continue;
          }
        }
        if (rem) {
          writeStmts.push(q("DELETE FROM removed WHERE realm = ? AND key = ? AND why = ?", c.realm, c.key, rem.why));
          remMap.delete(rKey);
          if (ask) takeoffAsked.push({ name: c.name, realm: c.realm, faction: c.faction });
        }

        if (!prev) {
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
          // From the reserve a name is refreshed once a day.
          if (share === "refresh" && prev.confirmed_day === today) {
            shareExceeded = true;
            continue;
          }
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

      // Over a limit only the player's own names count; with nothing left out there is nothing to try again.
      const limited = {
        rateLimited: addrNewLimitExceeded || (shareExceeded && !dayFull),
        dailyBudget: !addrNewLimitExceeded && (newNameBudgetExceeded || (shareExceeded && dayFull)),
      };
      if (share === "refresh" && writeStmts.length === 0) {
        return { ...limited, offApplied: off.length > 0, takenOff, takeoffAsked, refused, stored: false };
      }

      const seenStep = budgetRows >= maxDailyWrites / 2 ? BUSY_SEEN_STEP_SEC : 0;
      const seenLimit = share === "all" ? Math.max(0, maxSeenPerDay - counts.seen) : 0;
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
        if (s.at < prev.last_open + (nextPlace === prev.place ? seenStep : 0) || (s.at === prev.last_open && nextPlace === prev.place)) {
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

      const rowsWritten = writeStmts.length + (addrHash ? 3 : 2) + (share === "all" && !limited.rateLimited && !limited.dailyBudget ? extraRows : 0);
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
      if (addrHash) {
        // sends = new names, seen = rows written.
        writeStmts.push(
          q(
            "INSERT INTO installs (hash, day, sends, seen) VALUES (?, ?, ?, ?) " +
              "ON CONFLICT(hash, day) DO UPDATE SET sends = sends + excluded.sends, seen = seen + excluded.seen",
            `__addr_new__:${addrHash}`, today, newNamesAdded, rowsWritten,
          ),
        );
      }

      await db.batch(writeStmts);
      return {
        ...limited,
        offApplied: off.length > 0,
        takenOff,
        takeoffAsked,
        refused,
        stored: share === "all",
        owns: ownedCount > 0,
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
      if (prev?.why === "strike") return { ok: true, deleted: deletedAny };
      if (activeOwner) {
        await q(
          "INSERT INTO removed (realm, key, why, at, by_install) VALUES (?, ?, 'site_ask', ?, ?) " +
            "ON CONFLICT(realm, key) DO UPDATE SET why = 'site_ask', at = excluded.at, by_install = excluded.by_install " +
            "WHERE removed.why != 'strike'",
          realm, key, at, activeOwner,
        ).run();
        return { ok: true, deleted: deletedAny };
      }
      // Nothing was listed: an earlier removal stands as it is, it is not made longer.
      if (!deletedAny && prev) return { ok: true, deleted: false };
      const unownedOwner = staleOwner || byInstall;
      await q(
        "INSERT INTO removed (realm, key, why, at, by_install) VALUES (?, ?, 'site_unowned', ?, ?) " +
          "ON CONFLICT(realm, key) DO UPDATE SET why = 'site_unowned', at = excluded.at, by_install = excluded.by_install " +
          "WHERE removed.why != 'strike'",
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
    /** One claim per server id and install; requires an owned character in names (owns: the send step knows already). */
    async saveServers({ installHash, entries, at, owns }) {
      if (!(owns ?? (await q("SELECT 1 AS ok FROM names WHERE added_by = ? LIMIT 1", installHash).first()))) return 0;
      let written = 0;
      for (const { id, realm } of entries) {
        const res = await q(
          "INSERT INTO server_claims (server_id, install_hash, realm, at) VALUES (?, ?, ?, ?) " +
            "ON CONFLICT(server_id, install_hash) DO UPDATE SET realm = excluded.realm, at = excluded.at " +
            "WHERE server_claims.realm != excluded.realm OR server_claims.at <= excluded.at - ?",
          id, installHash, realm, at, SERVER_REFRESH_SEC,
        ).run();
        written += res?.meta?.changes || 0;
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

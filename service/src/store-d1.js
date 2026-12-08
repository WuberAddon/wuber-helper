import { assertStore } from "./store.js";

/** Create a Cloudflare D1-backed store; every query uses a primary key or index. */
export function createD1Store(db) {
  const q = (sql, ...args) => db.prepare(sql).bind(...args);
  const markDirty = (realm, faction) =>
    q(
      "INSERT INTO lists (realm, faction, body, made, dirty, ver) VALUES (?, ?, '', 0, 1, 1) " +
        "ON CONFLICT(realm, faction) DO UPDATE SET dirty = 1, ver = ver + 1",
      realm,
      faction,
    ).run();

  return assertStore({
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
            "added_by = CASE WHEN names.confirmed_day < excluded.confirmed_day - 30 THEN excluded.added_by ELSE names.added_by END " +
            "WHERE names.added_by = excluded.added_by OR names.confirmed_day < excluded.confirmed_day - 30",
          realm, faction, key, name, role, confirmedDay, addedBy,
        ).run();
        if (res?.meta?.changes > 0) {
          await markDirty(realm, faction);
          return { changed: true, gained: true };
        }
        return { changed: false, gained: false };
      }
      if (prev.added_by !== addedBy) {
        if (prev.confirmed_day >= confirmedDay - 30) {
          return { changed: false, gained: false };
        }
        if (!canAdd) return { changed: false, gained: false };
        const res = await q(
          "UPDATE names SET name = ?, role = ?, confirmed_day = ?, added_by = ? " +
            "WHERE realm = ? AND faction = ? AND key = ? AND confirmed_day < ?",
          name, role, confirmedDay, addedBy, realm, faction, key, confirmedDay - 30,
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
        "UPDATE names SET last_open = ?, place = ? WHERE realm = ? AND faction = ? AND key = ? AND role = 'd' AND last_open < ?",
        at, place, realm, faction, key, at,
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
    async removeBothFactions({ realm, key, why, at, byInstall = "" }) {
      let owner = byInstall;
      if (!owner && why === "site") {
        for (const f of ["H", "A"]) {
          const r = await q("SELECT added_by FROM names WHERE realm = ? AND faction = ? AND key = ?", realm, f, key).first();
          if (r?.added_by) { owner = r.added_by; break; }
        }
      }
      for (const f of ["H", "A"]) {
        const res = await q("DELETE FROM names WHERE realm = ? AND faction = ? AND key = ?", realm, f, key).run();
        if (res?.meta?.changes > 0) await markDirty(realm, f);
      }
      if (why === "strike") {
        await q(
          "INSERT INTO removed (realm, key, why, at, by_install) VALUES (?, ?, 'strike', ?, '') " +
            "ON CONFLICT(realm, key) DO UPDATE SET why = 'strike', at = excluded.at, by_install = ''",
          realm, key, at,
        ).run();
      } else {
        await q(
          "INSERT INTO removed (realm, key, why, at, by_install) VALUES (?, ?, 'site', ?, ?) " +
            "ON CONFLICT(realm, key) DO UPDATE SET why = 'site', at = excluded.at, by_install = excluded.by_install " +
            "WHERE removed.why != 'strike'",
          realm, key, at, owner,
        ).run();
      }
    },
    async clearRemoved({ realm, key }) {
      await q("DELETE FROM removed WHERE realm = ? AND key = ?", realm, key).run();
    },
    async forgetInstall(hash) {
      const pairs = await q("SELECT DISTINCT realm, faction FROM names WHERE added_by = ?", hash).all();
      const res = await q("DELETE FROM names WHERE added_by = ?", hash).run();
      for (const r of pairs?.results || []) await markDirty(r.realm, r.faction);
      return res?.meta?.changes || 0;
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
    async dropOlderThan(cutoffDay, today) {
      const pairs = await q("SELECT DISTINCT realm, faction FROM names WHERE confirmed_day < ?", cutoffDay).all();
      await q("DELETE FROM names WHERE confirmed_day < ?", cutoffDay).run();
      for (const r of pairs?.results || []) await markDirty(r.realm, r.faction);
      await q("DELETE FROM installs WHERE day < ?", today).run();
    },
  });
}

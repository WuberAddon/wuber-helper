/** The one row of `lists` that is left: the download count. */
export function createCountStore(db) {
  const q = (sql, ...args) => db.prepare(sql).bind(...args);
  return {
    async saveList(realm, faction, body, made) {
      await q(
        "INSERT INTO lists (realm, faction, body, made, dirty, ver) VALUES (?, ?, ?, ?, 0, 0) " +
          "ON CONFLICT(realm, faction) DO UPDATE SET body = excluded.body, made = excluded.made, dirty = 0",
        realm,
        faction,
        body,
        made,
      ).run();
    },
    async getList(realm, faction) {
      const row = await q("SELECT body, made FROM lists WHERE realm = ? AND faction = ?", realm, faction).first();
      return row ? { body: row.body, made: row.made } : null;
    },
  };
}

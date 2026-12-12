namespace WuberHelper.Core;

/// <summary>
/// One entry per character, however many saved files carry it (for example account folders that are junctions
/// to one shared folder, or the same character copied between accounts).
/// </summary>
public static class CharacterMerge
{
    /// <summary>
    /// Characters from all snapshots, each name (any letter case) and realm type once, in the order first seen.
    /// When two files carry the same character, the copy from the file written most recently wins, "List me"
    /// included. When the files cannot be told apart by time, "List me" stays on only if every copy has it on.
    /// A copy that names no realm type is the same character as a copy of that name that does name one (an account
    /// folder copied to a second account keeps the first one's characters as they were on the day of the copy): it
    /// is merged into that one, never shown beside it.
    /// A copy that names no realm type but has a server id takes the realm type other characters on that server id name
    /// (see <see cref="FillRealmTypesFromServerIds"/>). The side and server id come from the newest copy that has them.
    /// </summary>
    public static IReadOnlyList<CharacterRecord> Merge(IEnumerable<AccountSnapshot> snapshots)
    {
        List<AccountSnapshot> snaps = FillRealmTypesFromServerIds(snapshots.ToList());
        Dictionary<string, List<string>> namedRealms = new();
        foreach (CharacterRecord rec in snaps.SelectMany(s => s.Characters))
        {
            if (rec.RealmType == AccountSnapshot.UnknownRealmType) continue;
            string name = rec.Name.ToLowerInvariant();
            if (!namedRealms.TryGetValue(name, out List<string>? realms)) namedRealms[name] = realms = new();
            if (!realms.Contains(rec.RealmType, StringComparer.OrdinalIgnoreCase)) realms.Add(rec.RealmType);
        }

        Dictionary<(string Name, string Realm), (CharacterRecord Record, DateTime? At)> best = new();
        Dictionary<(string Name, string Realm), (string Faction, DateTime? At)> sides = new();
        Dictionary<(string Name, string Realm), (long Id, DateTime? At)> servers = new();
        List<(string Name, string Realm)> order = new();
        foreach (AccountSnapshot snap in snaps)
        {
            foreach (CharacterRecord read in snap.Characters)
            {
                CharacterRecord rec = read;
                if (rec.RealmType == AccountSnapshot.UnknownRealmType && namedRealms.TryGetValue(rec.Name.ToLowerInvariant(), out List<string>? named))
                {
                    // Named under two realm types elsewhere: which of them this copy is cannot be told, and both are there already.
                    if (named.Count != 1) continue;
                    rec = rec with { RealmType = named[0] };
                }
                var key = (rec.Name.ToLowerInvariant(), rec.RealmType.ToLowerInvariant());
                if (rec.Faction is string side && (!sides.TryGetValue(key, out var heldSide) || Newer(snap.WrittenAtUtc, heldSide.At)))
                    sides[key] = (side, snap.WrittenAtUtc);
                if (rec.ServerId is long server && (!servers.TryGetValue(key, out var heldServer) || Newer(snap.WrittenAtUtc, heldServer.At)))
                    servers[key] = (server, snap.WrittenAtUtc);
                if (!best.TryGetValue(key, out var held))
                {
                    best[key] = (rec, snap.WrittenAtUtc);
                    order.Add(key);
                    continue;
                }
                if (Newer(snap.WrittenAtUtc, held.At)) best[key] = (rec, snap.WrittenAtUtc);
                else if (!Newer(held.At, snap.WrittenAtUtc) && held.Record.ListMe && !rec.ListMe)
                    best[key] = (held.Record with { ListMe = false }, held.At);
            }
        }
        // The newest copy can be one Wuber has not written the side into (an account folder copied before it did).
        return order.Select(k =>
        {
            CharacterRecord rec = best[k].Record;
            return rec with
            {
                Faction = rec.Faction ?? (sides.TryGetValue(k, out var s) ? s.Faction : null),
                ServerId = rec.ServerId ?? (servers.TryGetValue(k, out var v) ? v.Id : null)
            };
        }).ToList();
    }

    /// <summary>
    /// The game often names no realm, but every character's GUID carries a server id, and one server id is one realm
    /// type. A character with no realm type takes the one that other characters on its server id name, in any account
    /// folder; when they name none, or more than one, it stays unknown.
    /// </summary>
    public static List<AccountSnapshot> FillRealmTypesFromServerIds(IReadOnlyList<AccountSnapshot> snapshots)
    {
        Dictionary<long, List<string>> named = new();
        foreach (CharacterRecord rec in snapshots.SelectMany(s => s.Characters))
        {
            if (rec.ServerId is not long id || rec.RealmType == AccountSnapshot.UnknownRealmType) continue;
            if (!named.TryGetValue(id, out List<string>? realms)) named[id] = realms = new();
            if (!realms.Contains(rec.RealmType, StringComparer.OrdinalIgnoreCase)) realms.Add(rec.RealmType);
        }
        CharacterRecord Placed(CharacterRecord rec) =>
            rec.RealmType == AccountSnapshot.UnknownRealmType && rec.ServerId is long id
                && named.TryGetValue(id, out List<string>? realms) && realms.Count == 1
                ? rec with { RealmType = realms[0] }
                : rec;
        return snapshots.Select(s => s.Characters.Any(c => Placed(c) != c) ? s with { Characters = s.Characters.Select(Placed).ToList() } : s).ToList();
    }

    /// <summary>The settings entries with each name, realm type and side once. An entry that is ticked is kept over one that is not.</summary>
    public static List<CharacterChoice> DistinctChoices(IEnumerable<CharacterChoice> choices)
    {
        Dictionary<(string, string, string), int> at = new();
        List<CharacterChoice> kept = new();
        foreach (CharacterChoice c in choices)
        {
            var key = (c.Name.ToLowerInvariant(), c.Realm, c.Faction);
            if (!at.TryGetValue(key, out int i))
            {
                at[key] = kept.Count;
                kept.Add(c);
            }
            else if (c.Ticked && !kept[i].Ticked) kept[i] = c;
        }
        // An entry with no realm type picked and nothing listed, beside an entry of the same name that has its realm
        // type: an earlier version saved one for a character whose copy in another account folder named no realm.
        HashSet<string> placed = kept.Where(c => ListRules.IsValidRealmType(c.Realm)).Select(c => c.Name.ToLowerInvariant()).ToHashSet();
        kept.RemoveAll(c => !ListRules.IsValidRealmType(c.Realm) && placed.Contains(c.Name.ToLowerInvariant())
            && !c.Ticked && !c.WasListed && !c.SentUnconfirmed && !c.PendingOff && c.PreviousFaction is null);
        return kept;
    }

    /// <summary>
    /// The saved file's "List me" for a character the player saved under a realm type. The game often names no realm
    /// (the file then says "unknown"), and the player picks the realm type in the Helper; that pick matches the file's
    /// unknown entry for the same name.
    /// </summary>
    public static bool TryListMe(IReadOnlyDictionary<(string Name, string Realm), bool> listMeByChar, CharacterChoice choice, out bool listMe)
    {
        string lower = choice.Name.ToLowerInvariant();
        if (listMeByChar.TryGetValue((lower, choice.Realm), out listMe)) return true;
        // A realm type copied by an older version from another character is not the player's: it matches nothing else.
        if (!choice.RealmPicked) return false;
        if (listMeByChar.TryGetValue((lower, AccountSnapshot.UnknownRealmType), out listMe)) return true;
        bool found = false;
        listMe = true;
        foreach (((string name, _), bool on) in listMeByChar)
        {
            if (name != lower) continue;
            found = true;
            listMe &= on;
        }
        if (!found) listMe = false;
        return found;
    }

    /// <summary>Whether the saved file names exactly this realm type for the character.</summary>
    public static bool FileNamesRealm(IReadOnlyDictionary<(string Name, string Realm), bool> listMeByChar, CharacterChoice choice) =>
        listMeByChar.ContainsKey((choice.Name.ToLowerInvariant(), choice.Realm));

    /// <summary>Whether the saved file has the character at all, under any realm type.</summary>
    public static bool FileHasName(IReadOnlyDictionary<(string Name, string Realm), bool> listMeByChar, string name)
    {
        string lower = name.ToLowerInvariant();
        return listMeByChar.Keys.Any(k => k.Name == lower);
    }

    private static bool Newer(DateTime? a, DateTime? b) => a.HasValue && (!b.HasValue || a.Value > b.Value);
}

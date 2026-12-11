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
    /// </summary>
    public static IReadOnlyList<CharacterRecord> Merge(IEnumerable<AccountSnapshot> snapshots)
    {
        Dictionary<(string Name, string Realm), (CharacterRecord Record, DateTime? At)> best = new();
        List<(string Name, string Realm)> order = new();
        foreach (AccountSnapshot snap in snapshots)
        {
            foreach (CharacterRecord rec in snap.Characters)
            {
                var key = (rec.Name.ToLowerInvariant(), rec.RealmType.ToLowerInvariant());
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
        return order.Select(k => best[k].Record).ToList();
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
        return kept;
    }

    private static bool Newer(DateTime? a, DateTime? b) => a.HasValue && (!b.HasValue || a.Value > b.Value);
}

using System.Text.Json;

namespace WuberHelper.Core;

/// <summary>What the Helper's windows say, the same on Windows and Linux.</summary>
public static class HelperText
{
    public static string GameFound(GameInstallInfo g, int filesRead)
    {
        string text = $"Game folder found. Wuber {g.WuberVersion ?? ""} found.".Replace("  ", " ");
        int found = g.SavedFiles.Count;
        if (found > 1) text += $" Characters from {filesRead} of {found} account folders.";
        else if (found == 1 && filesRead == 0) text += " Your saved file could not be read.";
        return text;
    }

    public static string CharacterStatus(HelperSettings settings, CharacterChoice c, bool listMe, bool picked = true)
    {
        bool waitingToSend = settings.PendingForget || c.PendingOff || c.PreviousFaction is not null || (!c.Ticked && (c.WasListed || c.SentUnconfirmed)) || (c.Ticked && listMe && !c.WasListed);
        if (waitingToSend) return "Waiting to send";
        if (!listMe) return "\"List me\" is off in Wuber";
        if (!picked || !ListRules.IsValidRealmType(c.Realm) || !ListRules.IsValidFaction(c.Faction)) return "Pick realm type and side";
        if (c.WasListed) return "On the list";
        if (c.TakenOffOnSite && !c.Ticked) return "Taken off on wuber.io. Tick to list again.";
        return "Not on the list";
    }

    /// <summary>One line per realm type and side, and when the list was fetched; plus how many names it holds.</summary>
    public static (string Text, int TotalNames) ListSummary(
        IReadOnlyDictionary<(string Realm, string Faction), RealmList> heldLists, DateTimeOffset? lastFetchedAt, IEnumerable<CharacterChoice> characters)
    {
        int totalNames = 0;
        List<string> listLines;
        if (heldLists.Count == 0 && lastFetchedAt is null)
        {
            listLines = ["List not fetched yet."];
        }
        else
        {
            var summaryPairs = heldLists.Keys
                .Concat(characters
                    .Where(c => ListRules.IsValidRealmType(c.Realm) && ListRules.IsValidFaction(c.Faction))
                    .Select(c => (c.Realm, c.Faction)))
                .Distinct()
                .OrderBy(p => p.Item1, StringComparer.Ordinal)
                .ThenBy(p => p.Item2, StringComparer.Ordinal)
                .ToList();
            listLines = summaryPairs.Select(pair =>
            {
                if (heldLists.TryGetValue(pair, out RealmList? l))
                {
                    totalNames += l.Names.Count;
                    int d = l.Names.Count(n => n.Role == "d"), r = l.Names.Count(n => n.Role == "r"), cl = l.Names.Count(n => n.Role == "c");
                    return $"{l.Realm} {(l.Faction == "A" ? "Alliance" : "Horde")}: {d} {(d == 1 ? "driver" : "drivers")}, {r} {(r == 1 ? "rider" : "riders")}, {cl} {(cl == 1 ? "clicker" : "clickers")}";
                }
                return $"{pair.Item1} {(pair.Item2 == "A" ? "Alliance" : "Horde")}: 0 drivers, 0 riders, 0 clickers";
            }).ToList();
        }
        string fetched = lastFetchedAt is DateTimeOffset ft ? $"Fetched {ft.LocalDateTime:HH:mm}. " : string.Empty;
        listLines.Add($"{fetched}The game loads it at your next login or /reload.");
        return (string.Join(Environment.NewLine, listLines), totalNames);
    }

    public static string LastSent(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return "Nothing sent yet.";
        string[] parts = line.Split('\t', 3);
        if (parts.Length < 3 || !DateTimeOffset.TryParse(parts[0], out DateTimeOffset dt)) return "Nothing sent yet.";
        try
        {
            using JsonDocument doc = JsonDocument.Parse(parts[2]);
            if (doc.RootElement.TryGetProperty("text", out _)) return $"Last sent at {dt.LocalDateTime:HH:mm}: your feedback";
            int chars = doc.RootElement.TryGetProperty("chars", out var ce) && ce.ValueKind == JsonValueKind.Array ? ce.GetArrayLength() : 0;
            int seen = doc.RootElement.TryGetProperty("seen", out var se) && se.ValueKind == JsonValueKind.Array ? se.GetArrayLength() : 0;
            string seenLabel = seen == 1 ? "driver you heard who is on the list" : "drivers you heard who are on the list";
            return $"Last sent at {dt.LocalDateTime:HH:mm}: {chars} of your names, {seen} {seenLabel}";
        }
        catch (JsonException) { return $"Last sent at {dt.LocalDateTime:HH:mm}"; }
    }
}

using System.Text;
using System.Text.RegularExpressions;

namespace WuberHelper.Core;

public static partial class DataFileWriter
{
    public const int MaxEntriesPerList = 2000;

    [GeneratedRegex(@"made\s*=\s*(\d+)")]
    private static partial Regex MadeRegex();

    [GeneratedRegex(@"^\s*\[""([^""]+)""\]\s*=\s*\{\s*$")]
    private static partial Regex RealmHeaderRegex();

    [GeneratedRegex(@"^\s*([HA])\s*=\s*\{\s*$")]
    private static partial Regex FactionHeaderRegex();

    [GeneratedRegex(@"^\s*""([^""]+)""\s*,?\s*$")]
    private static partial Regex EntryLineRegex();

    public static (Dictionary<(string Realm, string Faction), RealmList> Lists, DateTimeOffset? FetchedAt) Read(string gameClientFolder)
    {
        var result = new Dictionary<(string Realm, string Faction), RealmList>();
        if (string.IsNullOrWhiteSpace(gameClientFolder)) return (result, null);
        string dataPath = Path.Combine(gameClientFolder, "Interface", "AddOns", "WuberHelper", "Data.lua");
        if (!File.Exists(dataPath)) return (result, null);

        DateTimeOffset? fetchedAt;
        try
        {
            fetchedAt = new DateTimeOffset(File.GetLastWriteTimeUtc(dataPath), TimeSpan.Zero);
            long made = 0;
            string? currentRealm = null;
            string? currentFaction = null;
            List<ListEntry>? currentEntries = null;

            foreach (string rawLine in File.ReadLines(dataPath))
            {
                if (made == 0)
                {
                    Match mm = MadeRegex().Match(rawLine);
                    if (mm.Success && long.TryParse(mm.Groups[1].Value, out long parsedMade) && parsedMade >= 0)
                        made = parsedMade;
                }

                Match rm = RealmHeaderRegex().Match(rawLine);
                if (rm.Success)
                {
                    string realm = rm.Groups[1].Value;
                    currentRealm = ListRules.IsValidRealmType(realm) ? realm : null;
                    currentFaction = null;
                    currentEntries = null;
                    continue;
                }

                if (currentRealm is not null)
                {
                    Match fm = FactionHeaderRegex().Match(rawLine);
                    if (fm.Success)
                    {
                        string faction = fm.Groups[1].Value;
                        if (ListRules.IsValidFaction(faction))
                        {
                            currentFaction = faction;
                            currentEntries = new List<ListEntry>();
                        }
                        continue;
                    }
                }

                if (currentRealm is not null && currentFaction is not null && currentEntries is not null)
                {
                    if (rawLine.TrimStart().StartsWith('}'))
                    {
                        result[(currentRealm, currentFaction)] = new RealmList(1, made, currentRealm, currentFaction, currentEntries);
                        currentFaction = null;
                        currentEntries = null;
                        continue;
                    }

                    Match em = EntryLineRegex().Match(rawLine);
                    if (em.Success && currentEntries.Count < MaxEntriesPerList)
                    {
                        string[] parts = em.Groups[1].Value.Split('|');
                        if (parts.Length == 4
                            && NameValidator.IsValidName(parts[0])
                            && ListRules.IsValidRole(parts[1])
                            && long.TryParse(parts[2], out long heard) && heard >= 0
                            && int.TryParse(parts[3], out int place) && place >= 0)
                        {
                            currentEntries.Add(new ListEntry(parts[0], parts[1], heard, place));
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Held by another program just now, or not readable: the lists are simply fetched again.
            return (new Dictionary<(string Realm, string Faction), RealmList>(), null);
        }

        return (result, fetchedAt);
    }

    public static void Write(string gameClientFolder, int? interfaceVersion, IReadOnlyDictionary<(string Realm, string Faction), RealmList> lists, IEnumerable<(string Realm, string Faction)> allowedTargets, Action<string>? beforeSwap = null, long? checkedUnixSeconds = null, string? helperVersion = null, IEnumerable<string>? feedbackSent = null)
    {
        if (string.IsNullOrWhiteSpace(gameClientFolder)) return;
        string addonDir = Path.Combine(gameClientFolder, "Interface", "AddOns", "WuberHelper");
        Directory.CreateDirectory(addonDir);
        Encoding utf8 = new UTF8Encoding(false);
        string tocPath = Path.Combine(addonDir, "WuberHelper.toc");
        MakeWritable(tocPath);
        File.WriteAllText(tocPath,
            $"## Interface: {(interfaceVersion is > 0 ? interfaceVersion.Value : 16001)}\n## Title: Wuber Helper data\n## Notes: Names from the Wuber Helper. Data only.\nData.lua\n", utf8);

        long maxMade = 0;
        var sb = new StringBuilder();
        foreach (var rg in allowedTargets.Where(t => ListRules.IsValidRealmType(t.Realm) && ListRules.IsValidFaction(t.Faction)).Distinct().GroupBy(t => t.Realm).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var blocks = new List<string>();
            foreach ((string realm, string faction) in rg.OrderBy(t => t.Faction, StringComparer.Ordinal))
            {
                if (!lists.TryGetValue((realm, faction), out RealmList? list)) continue;
                if (list.Made > maxMade) maxMade = list.Made;
                var lines = new List<string>();
                foreach (ListEntry e in list.Names)
                {
                    if (lines.Count >= MaxEntriesPerList) break;
                    if (NameValidator.IsValidName(e.Name) && ListRules.IsValidRole(e.Role) && e.LastHeard >= 0 && e.Place >= 0)
                        lines.Add($"    \"{e.Name}|{e.Role}|{e.LastHeard}|{e.Place}\",");
                }
                blocks.Add($"  {faction} = {{\n{string.Join('\n', lines)}\n  }},");
            }
            if (blocks.Count > 0) sb.Append($"  [\"{rg.Key}\"] = {{\n{string.Join('\n', blocks)}\n  }},\n");
        }

        long checkedTs = checkedUnixSeconds ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        // Only digits and dots go into the Lua file.
        string helper = helperVersion is not null && helperVersion.All(c => char.IsAsciiDigit(c) || c == '.') ? $" helper = \"{helperVersion}\"," : string.Empty;
        // The addon drops these from its waiting list. Only well-formed ids go into the Lua file.
        string sentIds = string.Join(',', (feedbackSent ?? []).Where(FeedbackRules.IsValidId));
        string sent = sentIds.Length > 0 ? $" feedbackSent = \"{sentIds}\"," : string.Empty;
        string dataPath = Path.Combine(addonDir, "Data.lua"), newPath = dataPath + ".new";
        MakeWritable(newPath);
        MakeWritable(dataPath);
        MakeWritable(dataPath + ".bak");
        File.WriteAllText(newPath, $"-- Written by the Wuber Helper. Data only. Safe to delete.\nWuberHelperData = {{ v = 1, made = {maxMade}, checked = {checkedTs},{helper}{sent}\n{sb}}}\n", utf8);
        beforeSwap?.Invoke(newPath);
        if (File.Exists(dataPath))
        {
            string bakPath = dataPath + ".bak";
            File.Replace(newPath, dataPath, bakPath, ignoreMetadataErrors: true);
            if (File.Exists(bakPath)) File.Delete(bakPath);
        }
        else File.Move(newPath, dataPath);
    }

    /// <summary>
    /// The Helper's own files can be read-only (a game folder copied from a backup, or WTF and AddOns locked by the
    /// player): they are the Helper's to write, so the mark is taken off. Nothing else in the game folder is touched.
    /// </summary>
    private static void MakeWritable(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            FileAttributes attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The write that follows reports the problem.
        }
    }
}

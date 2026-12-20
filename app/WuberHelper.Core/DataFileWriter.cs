using System.Text;
using System.Text.RegularExpressions;

namespace WuberHelper.Core;

/// <summary>
/// Thrown instead of writing a Data.lua the game could not load (a quote, backslash or control character in one of
/// its strings). It is an IOException, so callers treat it like a failed write: the old file stays as it was.
/// </summary>
public sealed class UnsafeDataFileException(string message) : IOException(message);

public static partial class DataFileWriter
{
    public const int MaxEntriesPerList = 2000, MaxServerEntries = 500;

    [GeneratedRegex(@"^\s*servers\s*=\s*\{(.*)\}\s*,\s*$")]
    private static partial Regex ServersLineRegex();

    [GeneratedRegex(@"\[(\d{1,7})\]\s*=\s*""([^""]*)""")]
    private static partial Regex ServerPairRegex();

    [GeneratedRegex(@"made\s*=\s*(\d+)")]
    private static partial Regex MadeRegex();

    [GeneratedRegex(@"^\s*\[""([^""]+)""\]\s*=\s*\{\s*$")]
    private static partial Regex RealmHeaderRegex();

    [GeneratedRegex(@"^\s*([HA])\s*=\s*\{\s*$")]
    private static partial Regex FactionHeaderRegex();

    [GeneratedRegex(@"^\s*""([^""]+)""\s*,?\s*$")]
    private static partial Regex EntryLineRegex();

    [GeneratedRegex(@"^\s*hours\s*=\s*\{\s*$")]
    private static partial Regex HoursStartRegex();

    [GeneratedRegex(@"^\s*\[""([^""]+)""\]\s*=\s*\{(.*)\}\s*,\s*$")]
    private static partial Regex HoursRealmLineRegex();

    [GeneratedRegex(@"([HA])\s*=\s*\{([^{}]*)\}")]
    private static partial Regex HoursFactionRegex();

    [GeneratedRegex(@"\[""([^""]+)""\]\s*=\s*""([^""]*)""")]
    private static partial Regex HoursPairRegex();

    [GeneratedRegex(@"^\s*channels\s*=\s*\{\s*$")]
    private static partial Regex ChannelsStartRegex();

    [GeneratedRegex(@"([HA]) = \{ (?:live = ""([^""]*)"", )?dead = \{([^{}]*)\}, made = (\d+) \}")]
    private static partial Regex ChannelsFactionRegex();

    [GeneratedRegex(@"""([^""]*)""")]
    private static partial Regex QuotedRegex();

    public static (Dictionary<(string Realm, string Faction), RealmList> Lists, DateTimeOffset? FetchedAt) Read(string gameClientFolder)
    {
        var result = new Dictionary<(string Realm, string Faction), RealmList>();
        if (string.IsNullOrWhiteSpace(gameClientFolder)) return (result, null);
        string dataPath = Path.Combine(gameClientFolder, "Interface", "AddOns", "WuberHelper", "Data.lua");
        if (!File.Exists(dataPath)) return (result, null);

        DateTimeOffset? fetchedAt;
        var channels = new Dictionary<(string Realm, string Faction), ChannelNews>();
        var hours = new Dictionary<(string Realm, string Faction), Dictionary<string, string>>();
        try
        {
            fetchedAt = new DateTimeOffset(File.GetLastWriteTimeUtc(dataPath), TimeSpan.Zero);
            long made = 0;
            string? currentRealm = null;
            string? currentFaction = null;
            List<ListEntry>? currentEntries = null;
            bool inHours = false;
            bool inChannels = false;

            foreach (string rawLine in File.ReadLines(dataPath))
            {
                // Usual hours sit in their own key after the lists, one line per realm type.
                if (inHours)
                {
                    Match hm = HoursRealmLineRegex().Match(rawLine);
                    if (hm.Success) ReadHoursLine(hm.Groups[1].Value, hm.Groups[2].Value, hours);
                    else if (rawLine.TrimStart().StartsWith('}')) inHours = false;
                    continue;
                }
                if (currentFaction is null && HoursStartRegex().IsMatch(rawLine))
                {
                    inHours = true;
                    currentRealm = null;
                    continue;
                }

                // Channel news sits in its own key too, one line per realm type.
                if (inChannels)
                {
                    Match cm = HoursRealmLineRegex().Match(rawLine);
                    if (cm.Success) ReadChannelsLine(cm.Groups[1].Value, cm.Groups[2].Value, channels);
                    else if (rawLine.TrimStart().StartsWith('}')) inChannels = false;
                    continue;
                }
                if (currentFaction is null && ChannelsStartRegex().IsMatch(rawLine))
                {
                    inChannels = true;
                    currentRealm = null;
                    continue;
                }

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

        foreach (var (key, byName) in hours)
        {
            if (!result.TryGetValue(key, out RealmList? list)) continue;
            var drivers = list.Names.Where(e => e.Role == "d").Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
            var kept = byName.Where(kv => drivers.Contains(kv.Key)).Take(MaxEntriesPerList).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            if (kept.Count > 0) result[key] = list with { Hours = kept };
        }
        foreach (var (key, news) in channels)
        {
            if (result.TryGetValue(key, out RealmList? list)) result[key] = list with { Channels = news };
        }
        return (result, fetchedAt);
    }

    /// <summary>
    /// The server table of the written file, the one line servers = { [6939] = "EU-PvE" }, so the last good table survives a restart.
    /// Empty when the file or the line is not there.
    /// </summary>
    public static SortedDictionary<int, string> ReadServers(string gameClientFolder)
    {
        SortedDictionary<int, string> table = new();
        if (string.IsNullOrWhiteSpace(gameClientFolder)) return table;
        string dataPath = Path.Combine(gameClientFolder, "Interface", "AddOns", "WuberHelper", "Data.lua");
        try
        {
            if (!File.Exists(dataPath)) return table;
            foreach (string line in File.ReadLines(dataPath))
            {
                Match m = ServersLineRegex().Match(line);
                if (!m.Success) continue;
                foreach (Match pair in ServerPairRegex().Matches(m.Groups[1].Value))
                {
                    if (table.Count >= MaxServerEntries) break;
                    if (int.TryParse(pair.Groups[1].Value, out int id) && id >= 1 && id <= PayloadBuilder.MaxServerId && ListRules.IsValidRealmType(pair.Groups[2].Value))
                        table[id] = pair.Groups[2].Value;
                }
                break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new SortedDictionary<int, string>(); }
        return table;
    }

    /// <summary>
    /// The server table in a key of its own after the lists, one line: servers = { [6939] = "EU-PvE", [7001] = "EU-PvP" },
    /// ids ascending, valid realm types only, at most 500. Empty when there is none.
    /// </summary>
    private static string ServersLine(IReadOnlyDictionary<int, string>? servers)
    {
        if (servers is null) return string.Empty;
        var pairs = servers.Where(kv => kv.Key >= 1 && kv.Key <= PayloadBuilder.MaxServerId && ListRules.IsValidRealmType(kv.Value))
            .OrderBy(kv => kv.Key).Take(MaxServerEntries).Select(kv => $"[{kv.Key}] = {LuaString(kv.Value)}").ToList();
        return pairs.Count == 0 ? string.Empty : $"  servers = {{ {string.Join(", ", pairs)} }},\n";
    }

    private static void ReadChannelsLine(string realm, string body, Dictionary<(string Realm, string Faction), ChannelNews> channels)
    {
        if (!ListRules.IsValidRealmType(realm)) return;
        foreach (Match m in ChannelsFactionRegex().Matches(body))
        {
            string? live = ChannelNames.IsValid(m.Groups[2].Value) ? m.Groups[2].Value : null;
            List<string> dead = QuotedRegex().Matches(m.Groups[3].Value).Select(d => d.Groups[1].Value).Where(ChannelNames.IsValid).Take(ChannelNames.MaxDead).ToList();
            if ((live is not null || dead.Count > 0) && long.TryParse(m.Groups[4].Value, out long made))
                channels[(realm, m.Groups[1].Value)] = new ChannelNews(live, dead, made);
        }
    }

    /// <summary>
    /// The channel news of the written lists, in a key of its own after them:
    /// channels = { ["EU-PvE"] = { H = { live = "WuberNet", dead = {"wuberrideh"}, made = 0 } } }. Empty when there is none.
    /// </summary>
    private static string ChannelsBlock(IEnumerable<(string Realm, string Faction, RealmList List, HashSet<string> Written)> written)
    {
        var lines = new List<string>();
        foreach (var rg in written.GroupBy(w => w.Realm).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var parts = new List<string>();
            foreach (var w in rg.OrderBy(w => w.Faction, StringComparer.Ordinal))
            {
                if (w.List.Channels is not { } news) continue;
                string live = ChannelNames.IsValid(news.Live) ? $"live = {LuaString(news.Live!)}, " : string.Empty;
                string dead = string.Join(", ", news.Dead.Where(ChannelNames.IsValid).Take(ChannelNames.MaxDead).Select(LuaString));
                if (live.Length == 0 && dead.Length == 0) continue;
                parts.Add($"{w.Faction} = {{ {live}dead = {{{dead}}}, made = {news.Made} }}");
            }
            if (parts.Count > 0) lines.Add($"    [{LuaString(rg.Key)}] = {{ {string.Join(", ", parts)} }},\n");
        }
        return lines.Count == 0 ? string.Empty : $"  channels = {{\n{string.Concat(lines)}  }},\n";
    }

    private static void ReadHoursLine(string realm, string body, Dictionary<(string Realm, string Faction), Dictionary<string, string>> hours)
    {
        if (!ListRules.IsValidRealmType(realm)) return;
        foreach (Match fm in HoursFactionRegex().Matches(body))
        {
            var byName = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match pm in HoursPairRegex().Matches(fm.Groups[2].Value))
            {
                if (NameValidator.IsValidName(pm.Groups[1].Value) && HoursCode.IsValid(pm.Groups[2].Value))
                    byName[pm.Groups[1].Value] = pm.Groups[2].Value;
            }
            if (byName.Count > 0) hours[(realm, fm.Groups[1].Value)] = byName;
        }
    }

    /// <summary>
    /// The usual hours of the written drivers, in a key of their own after the lists:
    /// hours = { ["EU-PvE"] = { H = { ["Name"] = "0f0000L" } } }. Released readers only look at the lists.
    /// Empty when no written list has any.
    /// </summary>
    private static string HoursBlock(IEnumerable<(string Realm, string Faction, RealmList List, HashSet<string> Written)> written)
    {
        var lines = new List<string>();
        foreach (var rg in written.GroupBy(w => w.Realm).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var parts = new List<string>();
            foreach (var w in rg.OrderBy(w => w.Faction, StringComparer.Ordinal))
            {
                if (w.List.Hours is not { Count: > 0 } h) continue;
                var pairs = w.List.Names.Where(e => e.Role == "d" && w.Written.Contains(e.Name)).Select(e => e.Name).Distinct()
                    .Where(n => h.TryGetValue(n, out string? c) && HoursCode.IsValid(c))
                    .Select(n => $"[{LuaString(n)}] = {LuaString(h[n])}").ToList();
                if (pairs.Count > 0) parts.Add($"{w.Faction} = {{ {string.Join(", ", pairs)} }}");
            }
            if (parts.Count > 0) lines.Add($"    [{LuaString(rg.Key)}] = {{ {string.Join(", ", parts)} }},\n");
        }
        return lines.Count == 0 ? string.Empty : $"  hours = {{\n{string.Concat(lines)}  }},\n";
    }

    public static void Write(string gameClientFolder, int? interfaceVersion, IReadOnlyDictionary<(string Realm, string Faction), RealmList> lists, IEnumerable<(string Realm, string Faction)> allowedTargets, Action<string>? beforeSwap = null, long? checkedUnixSeconds = null, string? helperVersion = null, IEnumerable<string>? feedbackSent = null, IReadOnlyDictionary<int, string>? servers = null)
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
        var written = new List<(string Realm, string Faction, RealmList List, HashSet<string> Written)>();
        foreach (var rg in allowedTargets.Where(t => ListRules.IsValidRealmType(t.Realm) && ListRules.IsValidFaction(t.Faction)).Distinct().GroupBy(t => t.Realm).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var blocks = new List<string>();
            foreach ((string realm, string faction) in rg.OrderBy(t => t.Faction, StringComparer.Ordinal))
            {
                if (!lists.TryGetValue((realm, faction), out RealmList? list)) continue;
                if (list.Made > maxMade) maxMade = list.Made;
                var lines = new List<string>();
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (ListEntry e in list.Names)
                {
                    if (lines.Count >= MaxEntriesPerList) break;
                    if (NameValidator.IsValidName(e.Name) && ListRules.IsValidRole(e.Role) && e.LastHeard >= 0 && e.Place >= 0)
                    {
                        lines.Add($"    {LuaString($"{e.Name}|{e.Role}|{e.LastHeard}|{e.Place}")},");
                        names.Add(e.Name);
                    }
                }
                written.Add((realm, faction, list, names));
                blocks.Add($"  {faction} = {{\n{string.Join('\n', lines)}\n  }},");
            }
            if (blocks.Count > 0) sb.Append($"  [{LuaString(rg.Key)}] = {{\n{string.Join('\n', blocks)}\n  }},\n");
        }

        long checkedTs = checkedUnixSeconds ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        // Only digits and dots go into the Lua file.
        string helper = helperVersion is not null && helperVersion.All(c => char.IsAsciiDigit(c) || c == '.') ? $" helper = {LuaString(helperVersion)}," : string.Empty;
        // The addon drops these from its waiting list. Only well-formed ids go into the Lua file.
        string sentIds = string.Join(',', (feedbackSent ?? []).Where(FeedbackRules.IsValidId));
        string sent = sentIds.Length > 0 ? $" feedbackSent = {LuaString(sentIds)}," : string.Empty;
        string content = $"-- Written by the Wuber Helper. Data only. Safe to delete.\nWuberHelperData = {{ v = 1, made = {maxMade}, checked = {checkedTs},{helper}{sent}\n{sb}{HoursBlock(written)}{ChannelsBlock(written)}{ServersLine(servers)}}}\n";
        WriteDataFile(addonDir, content, beforeSwap);
    }

    /// <summary>
    /// Writes Data.lua through Data.lua.new and a swap. Last line of defence: one broken string would make the game
    /// drop the whole file, so a file that fails EnsureLoadable is not written at all and the old one stays.
    /// </summary>
    internal static void WriteDataFile(string addonDir, string content, Action<string>? beforeSwap = null)
    {
        EnsureLoadable(content);
        Encoding utf8 = new UTF8Encoding(false);
        string dataPath = Path.Combine(addonDir, "Data.lua"), newPath = dataPath + ".new";
        MakeWritable(newPath);
        MakeWritable(dataPath);
        MakeWritable(dataPath + ".bak");
        File.WriteAllText(newPath, content, utf8);
        beforeSwap?.Invoke(newPath);
        if (File.Exists(dataPath))
        {
            string bakPath = dataPath + ".bak";
            File.Replace(newPath, dataPath, bakPath, ignoreMetadataErrors: true);
            if (File.Exists(bakPath)) File.Delete(bakPath);
        }
        else File.Move(newPath, dataPath);
    }

    /// <summary>True when the text can sit inside a "..." Lua string as it is: no quote, backslash or control character.</summary>
    public static bool IsSafeLuaText(string? text) =>
        text is not null && !text.Any(c => c == '"' || c == '\\' || char.IsControl(c));

    /// <summary>The text as a quoted Lua string; throws rather than write one the game could not load.</summary>
    private static string LuaString(string text) =>
        IsSafeLuaText(text) ? $"\"{text}\"" : throw new UnsafeDataFileException("A value for Data.lua holds a quote, backslash or control character; the old file is kept.");

    /// <summary>
    /// The whole file, checked once more before it is written: no backslash or control character anywhere
    /// (line breaks only between lines), and an even number of quotes on every line, so every string closes on its own line.
    /// </summary>
    internal static void EnsureLoadable(string content)
    {
        foreach (string line in content.Split('\n'))
        {
            if (line.Any(c => c == '\\' || char.IsControl(c)) || line.Count(c => c == '"') % 2 != 0)
                throw new UnsafeDataFileException("Data.lua would not load in the game; the old file is kept.");
        }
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

using System.Text;

namespace WuberHelper.Core;

public static class DataFileWriter
{
    public const int MaxEntriesPerList = 2000;

    public static void Write(string gameClientFolder, int? interfaceVersion, IReadOnlyDictionary<(string Realm, string Faction), RealmList> lists, IEnumerable<(string Realm, string Faction)> allowedTargets, Action<string>? beforeSwap = null)
    {
        if (string.IsNullOrWhiteSpace(gameClientFolder)) return;
        string addonDir = Path.Combine(gameClientFolder, "Interface", "AddOns", "WuberHelper");
        Directory.CreateDirectory(addonDir);
        Encoding utf8 = new UTF8Encoding(false);
        File.WriteAllText(Path.Combine(addonDir, "WuberHelper.toc"),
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

        string dataPath = Path.Combine(addonDir, "Data.lua"), newPath = dataPath + ".new";
        File.WriteAllText(newPath, $"-- Written by the Wuber Helper. Data only. Safe to delete.\nWuberHelperData = {{ v = 1, made = {maxMade},\n{sb}}}\n", utf8);
        beforeSwap?.Invoke(newPath);
        if (File.Exists(dataPath))
        {
            string bakPath = dataPath + ".bak";
            File.Replace(newPath, dataPath, bakPath, ignoreMetadataErrors: true);
            if (File.Exists(bakPath)) File.Delete(bakPath);
        }
        else File.Move(newPath, dataPath);
    }
}

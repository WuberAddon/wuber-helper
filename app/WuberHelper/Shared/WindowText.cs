using System.Text.Json;
using WuberHelper.Core;

namespace WuberHelper;

// The words both the Windows and the Mac windows show.
public sealed partial class MainWindow
{
    internal const string ListOpensSoon = "This list opens soon. Nothing to do.";

    private string GetCharacterStatus(CharacterChoice c, bool listMe, bool picked = true)
    {
        // Sent, but the service has no list for this realm type yet: the next sends carry the character until it has.
        if (c.Ticked && listMe && c.SentUnconfirmed && !_engine.Settings.PendingForget && c.PreviousFaction is null && _engine.IsListNotOpen(c.Realm, c.Faction))
            return ListOpensSoon;
        bool waitingToSend = _engine.Settings.PendingForget || c.PendingOff || c.PendingOwnerOff || c.PreviousFaction is not null || (!c.Ticked && (c.WasListed || c.SentUnconfirmed)) || (c.Ticked && listMe && !c.WasListed);
        if (waitingToSend) return "Waiting to send";
        if (!listMe) return "\"List me\" is off in Wuber";
        if (!picked || !ListRules.IsValidRealmType(c.Realm) || !ListRules.IsValidFaction(c.Faction)) return "Pick realm type and side";
        if (c.WasListed) return "On the list";
        if (c.TakenOffOnSite && !c.Ticked) return "Taken off on wuber.io. Tick to list again.";
        return "Not on the list";
    }

    private static string FormatLastSent(string? line)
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

    internal static string FormatSendLogLines(IReadOnlyList<string> lines) =>
        lines.Count == 0 ? "Nothing sent yet." : string.Join(Environment.NewLine, lines.Select(SendLog.MaskInstallId));
}

public sealed partial class FirstRunWindow
{
    internal static string GameFoundText(GameInstallInfo g, int filesRead)
    {
        string text = $"Game folder found. Wuber {g.WuberVersion ?? ""} found.".Replace("  ", " ");
        int found = g.SavedFiles.Count;
        if (found > 1) text += $" Characters from {filesRead} of {found} account folders.";
        else if (found == 1 && filesRead == 0) text += " Your saved file could not be read.";
        return text;
    }
}

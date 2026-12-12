using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WuberHelper.Core;

public static class ListRules
{
    public static readonly IReadOnlyList<string> RealmTypes = ["EU-PvE", "EU-PvP", "EU-RP", "EU-HC", "US-PvE", "US-PvP", "US-RP", "US-HC"];
    public static readonly IReadOnlyList<string> Factions = ["H", "A"];
    public static readonly IReadOnlyList<string> Roles = ["d", "r", "c"];
    public static bool IsValidRealmType(string? r) => r is not null && RealmTypes.Contains(r);
    public static bool IsValidFaction(string? f) => f is not null && Factions.Contains(f);
    public static bool IsValidRole(string? role) => role is not null && Roles.Contains(role);
}

public sealed class CharacterChoice
{
    public string Name { get; set; } = string.Empty;
    public string Realm { get; set; } = string.Empty;
    public string Faction { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public bool Ticked { get; set; }
    public bool WasListed { get; set; }
    public bool TakenOffOnSite { get; set; }
    public bool LastKnownListMe { get; set; } = true;
    public bool PendingOff { get; set; }
    public bool SentUnconfirmed { get; set; }
    /// <summary>The side this character was listed under before the player changed it: still to be taken off there with the next send.</summary>
    public string? PreviousFaction { get; set; }

    /// <summary>
    /// The player picked another role after setup. A character that is (or may be) on the list is no longer listed
    /// with this role, so it shows as waiting and the next send carries the new one.
    /// </summary>
    public void ChangeRole(string role)
    {
        if (role == Role) return;
        Role = role;
        if (Ticked && (WasListed || SentUnconfirmed))
        {
            WasListed = false;
            SentUnconfirmed = true;
        }
    }

    /// <summary>
    /// The player picked the other side after setup. Whatever was listed under the old side is taken off there
    /// with the next send; the new side is listed (if ticked) in the same send.
    /// </summary>
    public void ChangeSide(string faction)
    {
        if (faction == Faction) return;
        string old = Faction;
        string? prior = PreviousFaction;
        bool listedBefore = WasListed || SentUnconfirmed || PendingOff;
        Faction = faction;
        WasListed = false;
        SentUnconfirmed = false;
        // Going back to a side that is still waiting to be taken off: an unticked character keeps that removal; a ticked one is listed again.
        PendingOff = prior == faction && !Ticked;
        PreviousFaction = listedBefore ? old : (prior == faction ? null : prior);
    }
}

public sealed record ServiceEndpoints([property: JsonPropertyName("v")] int V, [property: JsonPropertyName("service")] string Service, [property: JsonPropertyName("lists")] string Lists)
{
    public const string RemoteSettingsUrl = "https://wuber.io/assets/helper/settings.json";
    public static readonly ServiceEndpoints BuiltIn = new(1, "https://helper.wuber.io", "https://helper.wuber.io/v1/list/");
}

public sealed class HelperSettings
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    public string Install { get; set; } = string.Empty;
    public string? GameFolder { get; set; }
    public bool Paused { get; set; }
    public bool PendingForget { get; set; }
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; }
    public string? DismissedUpdate { get; set; }
    public string? NotifiedUpdate { get; set; }
    public List<CharacterChoice> Characters { get; set; } = new();
    /// <summary>Ids of the feedback messages already sent, newest last, so none is sent twice.</summary>
    public List<string> SentFeedback { get; set; } = new();
    [JsonIgnore]
    public bool HasPendingRemovals => PendingForget || Characters.Any(c => c.PendingOff || c.PreviousFaction is not null || (!c.Ticked && (c.WasListed || c.SentUnconfirmed)));
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WuberHelper", "settings.json");

    public static HelperSettings Load(string? path = null)
    {
        string target = string.IsNullOrWhiteSpace(path) ? DefaultPath : path;
        HelperSettings? s = null;
        if (File.Exists(target))
        {
            try { s = JsonSerializer.Deserialize<HelperSettings>(File.ReadAllText(target)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            if (s is null)
            {
                try { File.Move(target, target + ".bad", overwrite: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        s ??= new HelperSettings();
        s.SentFeedback ??= new();
        if (s.Install.Length != 32 || !s.Install.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
        {
            s.Install = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            s.Save(target);
        }
        return s;
    }

    /// <summary>
    /// Keeps each saved character once (an older version saved one entry per junctioned account folder).
    /// Must run before a side change: afterwards the twin would no longer share the edited entry's side and would stay as a second entry.
    /// </summary>
    public bool KeepEachCharacterOnce()
    {
        List<CharacterChoice> distinct = CharacterMerge.DistinctChoices(Characters);
        if (distinct.Count == Characters.Count) return false;
        Characters = distinct;
        return true;
    }

    // A new list each time, so a save running on another thread never sees it change.
    public void RememberSentFeedback(string id) => SentFeedback = SentFeedback.Append(id).TakeLast(FeedbackRules.MaxRememberedIds).ToList();

    public void Save(string? path = null)
    {
        string target = string.IsNullOrWhiteSpace(path) ? DefaultPath : path;
        string? dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = target + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOpts));
        File.Move(tmp, target, overwrite: true);
    }

    public static async Task<ServiceEndpoints> FetchEndpointsAsync(HttpClient? httpClient = null, CancellationToken ct = default)
    {
        bool owns = httpClient is null;
        HttpClient client = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        try
        {
            using HttpResponseMessage res = await client.GetAsync(ServiceEndpoints.RemoteSettingsUrl, ct);
            if (!res.IsSuccessStatusCode) return ServiceEndpoints.BuiltIn;
            ServiceEndpoints? p = JsonSerializer.Deserialize<ServiceEndpoints>(await res.Content.ReadAsStringAsync(ct));
            if (p is { V: 1 } && IsAllowedWuberUrl(p.Service) && IsAllowedWuberUrl(p.Lists)) return p;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { }
        finally { if (owns) client.Dispose(); }
        return ServiceEndpoints.BuiltIn;
    }

    internal static bool IsAllowedWuberUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? u) &&
        u.Scheme == Uri.UriSchemeHttps &&
        (u.Host.Equals("wuber.io", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".wuber.io", StringComparison.OrdinalIgnoreCase));
}

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WuberHelper.Core;

public static class ListRules
{
    public static readonly IReadOnlyList<string> RealmTypes = ["EU-PvE", "EU-PvP", "EU-RP", "EU-RPPvP", "EU-HC", "US-PvE", "US-PvP", "US-RP", "US-RPPvP", "US-HC"];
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
    public bool RemovalAsked { get; set; }
    public bool PendingRelist { get; set; }
    public bool LastKnownListMe { get; set; } = true;
    public bool PendingOff { get; set; }
    public bool PendingOwnerOff { get; set; }
    public bool SentUnconfirmed { get; set; }
    /// <summary>The side this character was listed under before the player changed it: still to be taken off there with the next send.</summary>
    public string? PreviousFaction { get; set; }
    /// <summary>
    /// The realm type of that old listing when it differs from <see cref="Realm"/> (null: the same realm type).
    /// Only means something while <see cref="PreviousFaction"/> is set.
    /// </summary>
    public string? PreviousRealm { get; set; }
    /// <summary>
    /// The player chose <see cref="Realm"/> in the Helper (the game named none, or named another). False for a realm type
    /// an older version copied from another character: that one is not sent until the player picks it.
    /// </summary>
    public bool RealmPicked { get; set; }

    /// <summary>The realm type of the listing still to be taken off, or null when there is none.</summary>
    [JsonIgnore]
    public string? OldListingRealm => PreviousFaction is null ? null : (PreviousRealm ?? Realm);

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
    public void ChangeSide(string faction) => MoveTo(Realm, faction);

    /// <summary>
    /// The player picked another realm type after setup (the game often names none, so the first pick can be wrong).
    /// Same rules as a side change: whatever was listed under the old realm type is taken off there with the next send.
    /// </summary>
    public void ChangeRealm(string realm)
    {
        RealmPicked = true;
        MoveTo(realm, Faction);
    }

    private void MoveTo(string realm, string faction)
    {
        if (realm == Realm && faction == Faction) return;
        string oldRealm = Realm, oldFaction = Faction;
        string? priorRealm = OldListingRealm, priorFaction = PreviousFaction;
        // Only a listing that was (or may have been) sent has to be taken off; a side or realm type never picked has none.
        bool listedBefore = (WasListed || SentUnconfirmed || PendingOff)
            && ListRules.IsValidRealmType(oldRealm) && ListRules.IsValidFaction(oldFaction);
        Realm = realm;
        Faction = faction;
        WasListed = false;
        SentUnconfirmed = false;
        RemovalAsked = false;
        PendingRelist = false;
        PendingOwnerOff = false;
        bool backToPrior = priorFaction is not null && priorRealm == realm && priorFaction == faction;
        // Going back to a place that is still waiting to be taken off: an unticked character keeps that removal; a ticked one is listed again.
        PendingOff = backToPrior && !Ticked;
        if (listedBefore) SetOldListing(oldRealm, oldFaction);
        else if (backToPrior) SetOldListing(null, null);
        else SetOldListing(priorRealm, priorFaction);
    }

    private void SetOldListing(string? realm, string? faction)
    {
        PreviousFaction = faction;
        PreviousRealm = faction is null || realm == Realm ? null : realm;
    }

    /// <summary>Forgets the old listing (it has been taken off, or can no longer be).</summary>
    public void ClearOldListing()
    {
        PreviousFaction = null;
        PreviousRealm = null;
    }

    /// <summary>Keeps this character listed after a removal request and marks relist for the next send.</summary>
    public void KeepListed()
    {
        Ticked = true;
        PendingRelist = true;
        RemovalAsked = false;
    }

    /// <summary>Unticks this character after a removal request and queues an owner-confirmed removal.</summary>
    public void RemoveFromList()
    {
        Ticked = false;
        PendingOff = true;
        PendingOwnerOff = true;
        PendingRelist = false;
        RemovalAsked = false;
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
    public bool HasPendingRemovals => PendingForget || Characters.Any(c => c.PendingOff || c.PendingOwnerOff || c.PreviousFaction is not null || (!c.Ticked && (c.WasListed || c.SentUnconfirmed)));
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

    /// <summary>
    /// Fills in what the saved files say about a character the player has not placed yet: its realm type and its side.
    /// Only a character that is not ticked and has nothing on the list is touched, and only a box in which nothing
    /// counts as picked, so no listing changes; the player can still change both. Returns whether anything was filled in.
    /// </summary>
    public bool FillFromFiles(IReadOnlyList<CharacterRecord> fileChars)
    {
        bool changed = false;
        // A name saved more than once (the same name on two realm types, or the twin an older version saved for a
        // copied account folder): which entry the file speaks of cannot be told, so none of them is filled.
        HashSet<string> twice = Characters.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (CharacterChoice c in Characters)
        {
            if (c.Ticked || c.WasListed || c.SentUnconfirmed || c.PendingOff || c.PendingOwnerOff || c.PreviousFaction is not null) continue;
            if (twice.Contains(c.Name)) continue;
            List<CharacterRecord> same = fileChars.Where(r => string.Equals(r.Name, c.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (same.Count == 0) continue;
            // As the main window counts it: the player's pick, or the realm type the file names for this character.
            bool realmCounts = ListRules.IsValidRealmType(c.Realm) && (c.RealmPicked || same.Any(r => r.RealmType == c.Realm));
            if (!realmCounts)
            {
                // The same name on two realm types: which one this entry is cannot be told.
                List<string> realms = same.Select(r => r.RealmType).Where(ListRules.IsValidRealmType).Distinct().ToList();
                if (realms.Count > 1) continue;
                if (realms.Count == 1 && c.Realm != realms[0]) { c.Realm = realms[0]; changed = true; }
            }
            if (ListRules.IsValidFaction(c.Faction)) continue;
            List<string> sides = same.Where(r => r.RealmType == c.Realm || r.RealmType == AccountSnapshot.UnknownRealmType)
                .Select(r => r.Faction).Where(ListRules.IsValidFaction).Select(f => f!).Distinct().ToList();
            if (sides.Count == 1) { c.Faction = sides[0]; changed = true; }
        }
        return changed;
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

    public const int MaxApiResponseBytes = 64 * 1024;
    public const int MaxListResponseBytes = 2 * 1024 * 1024;

    public static SocketsHttpHandler CreateHttpHandler() => new() { AllowAutoRedirect = false };

    public static HttpClient CreateHttpClient() => new(CreateHttpHandler()) { Timeout = TimeSpan.FromSeconds(15) };

    internal static async Task<string?> ReadBodyAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        if (content.Headers.ContentLength is long declared && declared > maxBytes) return null;
        await using Stream stream = await content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[Math.Min(8192, maxBytes + 1)];
        int total = 0;
        while (true)
        {
            int toRead = Math.Min(chunk.Length, maxBytes - total + 1);
            int read = await stream.ReadAsync(chunk.AsMemory(0, toRead), ct);
            if (read == 0) break;
            total += read;
            if (total > maxBytes) return null;
            buffer.Write(chunk, 0, read);
        }
        buffer.Position = 0;
        using var reader = new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(ct);
    }

    public static async Task<ServiceEndpoints> FetchEndpointsAsync(HttpClient? httpClient = null, CancellationToken ct = default)
    {
        bool owns = httpClient is null;
        HttpClient client = httpClient ?? CreateHttpClient();
        try
        {
            using HttpResponseMessage res = await client.GetAsync(ServiceEndpoints.RemoteSettingsUrl, ct);
            if (!res.IsSuccessStatusCode) return ServiceEndpoints.BuiltIn;
            string? body = await ReadBodyAsync(res.Content, MaxApiResponseBytes, ct);
            if (body is null) return ServiceEndpoints.BuiltIn;
            ServiceEndpoints? p = JsonSerializer.Deserialize<ServiceEndpoints>(body);
            if (p is { V: 1 } && IsAllowedWuberUrl(p.Service) && IsAllowedWuberUrl(p.Lists)) return p;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { }
        finally { if (owns) client.Dispose(); }
        return ServiceEndpoints.BuiltIn;
    }

    public static bool IsAllowedWuberUrl(string? url) =>
        !string.IsNullOrEmpty(url) &&
        !url.Any(char.IsControl) &&
        Uri.TryCreate(url, UriKind.Absolute, out Uri? u) &&
        u.Scheme == Uri.UriSchemeHttps &&
        u.IsDefaultPort &&
        string.IsNullOrEmpty(u.UserInfo) &&
        (u.Host.Equals("wuber.io", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".wuber.io", StringComparison.OrdinalIgnoreCase));
}

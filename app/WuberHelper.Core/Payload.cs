using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WuberHelper.Core;

public sealed record ListEntry(string Name, string Role, long LastHeard, int Place);
/// <summary>
/// One list file. Hours: for listed drivers only, 6 hex digits (bit h = usually on during UTC hour h)
/// and "L" after them for a long session in the last two weeks; kept apart from the v1 entries so those stay as they were.
/// </summary>
public sealed record RealmList(int V, long Made, string Realm, string Faction, IReadOnlyList<ListEntry> Names, IReadOnlyDictionary<string, string>? Hours = null, ChannelNews? Channels = null);

public static partial class HoursCode
{
    // \A and \z, not ^ and $: in .NET $ also matches before a final line break, and a code ending in one would break Data.lua.
    [System.Text.RegularExpressions.GeneratedRegex(@"\A[0-9a-f]{6}L?\z")]
    private static partial System.Text.RegularExpressions.Regex CodeRegex();

    public static bool IsValid(string? code) => code is not null && CodeRegex().IsMatch(code);
}
public sealed record PayloadChar(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("realm")] string Realm,
    [property: JsonPropertyName("faction")] string Faction,
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("relist"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Relist = false);
public sealed record PayloadOff(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("realm")] string Realm,
    [property: JsonPropertyName("faction")] string Faction,
    [property: JsonPropertyName("owner_off"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool OwnerOff = false);
public sealed record PayloadSeen([property: JsonPropertyName("name")] string Name, [property: JsonPropertyName("realm")] string Realm, [property: JsonPropertyName("faction")] string Faction, [property: JsonPropertyName("at")] long At, [property: JsonPropertyName("place")] int Place);
public sealed record SendPayload([property: JsonPropertyName("v")] int V, [property: JsonPropertyName("install")] string Install, [property: JsonPropertyName("chars")] IReadOnlyList<PayloadChar> Chars, [property: JsonPropertyName("off")] IReadOnlyList<PayloadOff> Off, [property: JsonPropertyName("seen")] IReadOnlyList<PayloadSeen> Seen,
    [property: JsonPropertyName("channels"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<PayloadChannel>? Channels = null,
    [property: JsonPropertyName("servers"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<PayloadServer>? Servers = null);
public sealed record PayloadServer([property: JsonPropertyName("id")] int Id, [property: JsonPropertyName("realm")] string Realm);
public sealed record ForgetPayload([property: JsonPropertyName("v")] int V, [property: JsonPropertyName("install")] string Install);

public sealed record FeedbackPayload([property: JsonPropertyName("v")] int V, [property: JsonPropertyName("install")] string Install, [property: JsonPropertyName("id")] string Id, [property: JsonPropertyName("at")] long At, [property: JsonPropertyName("ver")] string Ver, [property: JsonPropertyName("text")] string Text);

public static class PayloadBuilder
{
    public const int MaxChars = 50, MaxSeen = 200, MaxPayloadBytes = 16 * 1024, MaxServers = 16, MaxServerId = 9_999_999;

    /// <summary>A saved file older than this says nothing about which channels work now.</summary>
    private static readonly TimeSpan ChannelFileAge = TimeSpan.FromHours(6);
    private static readonly TimeSpan ChannelLiveAge = TimeSpan.FromHours(24);

    public static SendPayload Build(AccountSnapshot snapshot, HelperSettings settings, IReadOnlyDictionary<(string Realm, string Faction), RealmList> heldLists, DateTimeOffset? now = null) =>
        Build([snapshot], settings, heldLists, now);

    public static SendPayload Build(IEnumerable<AccountSnapshot> snapshots, HelperSettings settings, IReadOnlyDictionary<(string Realm, string Faction), RealmList> heldLists, DateTimeOffset? now = null)
    {
        List<AccountSnapshot> snapList = snapshots.ToList();
        Dictionary<(string Name, string Realm), bool> listMeByChar = new();
        foreach (CharacterRecord r in CharacterMerge.Merge(snapList))
            listMeByChar[(r.Name.ToLowerInvariant(), r.RealmType)] = listMeByChar.TryGetValue((r.Name.ToLowerInvariant(), r.RealmType), out bool prev) ? prev && r.ListMe : r.ListMe;

        List<PayloadChar> chars = new();
        List<PayloadOff> off = new();
        foreach (CharacterChoice c in CharacterMerge.DistinctChoices(settings.Characters))
        {
            if (!NameValidator.IsValidName(c.Name) || !ListRules.IsValidRealmType(c.Realm) || !ListRules.IsValidFaction(c.Faction))
            {
                c.PendingOff = false;
                c.PendingOwnerOff = false;
                continue;
            }
            bool hasSnap = CharacterMerge.TryListMe(listMeByChar, c, out bool listMe);
            if (hasSnap)
            {
                if (listMe)
                {
                    if (c.Ticked)
                    {
                        if (ListRules.IsValidRole(c.Role) && chars.Count < MaxChars) chars.Add(new(c.Name, c.Realm, c.Faction, c.Role, c.TakenOffOnSite || c.PendingRelist));
                    }
                    else if (c.WasListed || c.SentUnconfirmed || c.PendingOff || c.PendingOwnerOff)
                    {
                        off.Add(new(c.Name, c.Realm, c.Faction, c.PendingOwnerOff));
                    }
                }
                else if (c.Ticked || c.WasListed || c.SentUnconfirmed || c.PendingOff || c.PendingOwnerOff)
                {
                    off.Add(new(c.Name, c.Realm, c.Faction, c.PendingOwnerOff));
                }
            }
            else if (c.PendingOff || c.PendingOwnerOff || (!c.Ticked && (c.WasListed || c.SentUnconfirmed)))
            {
                off.Add(new(c.Name, c.Realm, c.Faction, c.PendingOwnerOff));
            }
        }

        // A character moved to the other side or realm type after setup: the old listing still has to be taken off.
        foreach (CharacterChoice c in settings.Characters)
        {
            if (c.PreviousFaction is null || c.OldListingRealm is not string oldRealm) continue;
            if (oldRealm == c.Realm && c.PreviousFaction == c.Faction) continue;
            if (!NameValidator.IsValidName(c.Name) || !ListRules.IsValidRealmType(oldRealm) || !ListRules.IsValidFaction(c.PreviousFaction)) continue;
            off.Add(new(c.Name, oldRealm, c.PreviousFaction));
        }

        Dictionary<(string Realm, string NameLower), (string Faction, string Name)> heldLookup = new();
        HashSet<(string Realm, string NameLower)> ambiguous = new();
        foreach (((string realm, string faction), RealmList list) in heldLists)
        {
            if (!ListRules.IsValidRealmType(realm) || !ListRules.IsValidFaction(faction)) continue;
            foreach (ListEntry e in list.Names)
            {
                var key = (realm, e.Name.ToLowerInvariant());
                if (ambiguous.Contains(key)) continue;
                if (heldLookup.TryGetValue(key, out var existing))
                {
                    if (existing.Faction != faction)
                    {
                        heldLookup.Remove(key);
                        ambiguous.Add(key);
                    }
                }
                else
                {
                    heldLookup[key] = (faction, e.Name);
                }
            }
        }

        Dictionary<(string NameLower, string Realm, string Faction), PayloadSeen> seenMap = new();
        foreach (DriverSighting s in snapList.SelectMany(x => x.Sightings))
        {
            if (s.Unlisted || s.At <= 0 || !NameValidator.IsValidName(s.Name) || !ListRules.IsValidRealmType(s.RealmType)) continue;
            if (!heldLookup.TryGetValue((s.RealmType, s.Name.ToLowerInvariant()), out var match)) continue;
            var k = (s.Name.ToLowerInvariant(), s.RealmType, match.Faction);
            if (!seenMap.TryGetValue(k, out PayloadSeen? prev) || s.At > prev.At) seenMap[k] = new(match.Name, s.RealmType, match.Faction, s.At, 0);
        }
        return new(1, settings.Install, chars, off, seenMap.Values.OrderByDescending(x => x.At).ThenBy(x => x.Name, StringComparer.Ordinal).Take(MaxSeen).ToList(),
            Channels(snapList, chars, now ?? DateTimeOffset.UtcNow), Servers(snapList, settings));
    }

    /// <summary>
    /// Which realm type the player says each numeric server id is: the realm type of a saved character (picked in the Helper,
    /// or named by the saved file) joined by name to the server id the saved files carry for it. A name with two server ids,
    /// and a server id that this install would give two realm types, say nothing. Null when there is nothing to say.
    /// </summary>
    private static List<PayloadServer>? Servers(List<AccountSnapshot> snapshots, HelperSettings settings)
    {
        IReadOnlyList<CharacterRecord> merged = CharacterMerge.Merge(snapshots);
        Dictionary<string, HashSet<long>> idsByName = new();
        HashSet<(string Name, string Realm)> fileRealms = new();
        foreach (CharacterRecord r in merged)
        {
            string lower = r.Name.ToLowerInvariant();
            if (r.RealmType != AccountSnapshot.UnknownRealmType) fileRealms.Add((lower, r.RealmType));
            if (r.ServerId is not long id) continue;
            if (!idsByName.TryGetValue(lower, out HashSet<long>? ids)) idsByName[lower] = ids = new();
            ids.Add(id);
        }
        Dictionary<int, HashSet<string>> realmsById = new();
        foreach (CharacterChoice c in settings.Characters)
        {
            if (!ListRules.IsValidRealmType(c.Realm)) continue;
            string lower = c.Name.ToLowerInvariant();
            // A realm type an older version copied from another character is not the player's.
            if (!c.RealmPicked && !fileRealms.Contains((lower, c.Realm))) continue;
            if (!idsByName.TryGetValue(lower, out HashSet<long>? ids) || ids.Count != 1) continue;
            long id = ids.First();
            if (id < 1 || id > MaxServerId) continue;
            if (!realmsById.TryGetValue((int)id, out HashSet<string>? realms)) realmsById[(int)id] = realms = new();
            realms.Add(c.Realm);
        }
        List<PayloadServer> result = realmsById.Where(kv => kv.Value.Count == 1).OrderBy(kv => kv.Key)
            .Select(kv => new PayloadServer(kv.Key, kv.Value.First())).Take(MaxServers).ToList();
        return result.Count > 0 ? result : null;
    }

    // Only for the realm type and side of characters that are listed with this send; two accounts are joined.
    private static List<PayloadChannel>? Channels(List<AccountSnapshot> snapshots, List<PayloadChar> chars, DateTimeOffset now)
    {
        List<ChannelWorld> recent = snapshots
            .Where(s => s.WrittenAtUtc is DateTime at && now.UtcDateTime - at <= ChannelFileAge)
            .SelectMany(s => s.Channels).ToList();
        long oldest = (now - ChannelLiveAge).ToUnixTimeSeconds();
        List<PayloadChannel> result = new();
        foreach ((string realm, string faction) in chars.Select(c => (c.Realm, c.Faction)).Distinct().Take(ChannelNames.MaxWorlds))
        {
            List<ChannelWorld> here = recent.Where(w => w.Realm == realm && w.Faction == faction).ToList();
            string? live = here.Where(w => w.Live is not null && w.LiveAt >= oldest).OrderByDescending(w => w.LiveAt).FirstOrDefault()?.Live;
            List<string> dead = here.SelectMany(w => w.Dead)
                .GroupBy(d => d.Name.ToLowerInvariant())
                .Where(g => !string.Equals(g.Key, live, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(g => g.Max(d => d.At)).ThenBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => g.Key).Take(ChannelNames.MaxDead).ToList();
            if (live is not null || dead.Count > 0) result.Add(new PayloadChannel(realm, faction, live, dead));
        }
        return result.Count > 0 ? result : null;
    }

    public static (SendPayload Fitted, string Json) FitAndSerialize(SendPayload payload)
    {
        // Nearly every send fits whole: then it is serialised once, not once per name.
        string whole = JsonSerializer.Serialize(payload);
        if (Encoding.UTF8.GetByteCount(whole) <= MaxPayloadBytes) return (payload, whole);

        List<PayloadOff> off = new();
        List<PayloadChar> chars = new();
        List<PayloadSeen> seen = new();
        SendPayload current = payload with { Off = off, Chars = chars, Seen = seen, Channels = null, Servers = null };
        string json = JsonSerializer.Serialize(current);

        foreach (PayloadOff o in payload.Off)
        {
            off.Add(o);
            string candidate = JsonSerializer.Serialize(current);
            if (Encoding.UTF8.GetByteCount(candidate) <= MaxPayloadBytes) json = candidate;
            else { off.RemoveAt(off.Count - 1); return (current, json); }
        }
        foreach (PayloadChar c in payload.Chars)
        {
            chars.Add(c);
            string candidate = JsonSerializer.Serialize(current);
            if (Encoding.UTF8.GetByteCount(candidate) <= MaxPayloadBytes) json = candidate;
            else { chars.RemoveAt(chars.Count - 1); return (current, json); }
        }
        if (payload.Channels is not null)
        {
            SendPayload with = current with { Channels = payload.Channels };
            string candidate = JsonSerializer.Serialize(with);
            if (Encoding.UTF8.GetByteCount(candidate) <= MaxPayloadBytes) (current, json) = (with, candidate);
        }
        if (payload.Servers is not null)
        {
            SendPayload with = current with { Servers = payload.Servers };
            string candidate = JsonSerializer.Serialize(with);
            if (Encoding.UTF8.GetByteCount(candidate) <= MaxPayloadBytes) (current, json) = (with, candidate);
        }
        foreach (PayloadSeen s in payload.Seen)
        {
            seen.Add(s);
            string candidate = JsonSerializer.Serialize(current);
            if (Encoding.UTF8.GetByteCount(candidate) <= MaxPayloadBytes) json = candidate;
            else { seen.RemoveAt(seen.Count - 1); return (current, json); }
        }
        return (current, json);
    }

    public static string Serialize(SendPayload payload) => FitAndSerialize(payload).Json;

    public static string SerializeForget(ForgetPayload payload) => JsonSerializer.Serialize(payload);

    public static string SerializeFeedback(FeedbackPayload payload) => JsonSerializer.Serialize(payload);
}

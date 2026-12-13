using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WuberHelper.Core;

public sealed record ListEntry(string Name, string Role, long LastHeard, int Place);
/// <summary>
/// One list file. Hours: for listed drivers only, 6 hex digits (bit h = usually on during UTC hour h)
/// and "L" after them for a long session in the last two weeks; kept apart from the v1 entries so those stay as they were.
/// </summary>
public sealed record RealmList(int V, long Made, string Realm, string Faction, IReadOnlyList<ListEntry> Names, IReadOnlyDictionary<string, string>? Hours = null);

public static partial class HoursCode
{
    [System.Text.RegularExpressions.GeneratedRegex("^[0-9a-f]{6}L?$")]
    private static partial System.Text.RegularExpressions.Regex CodeRegex();

    public static bool IsValid(string? code) => code is not null && CodeRegex().IsMatch(code);
}
public sealed record PayloadChar(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("realm")] string Realm,
    [property: JsonPropertyName("faction")] string Faction,
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("relist"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Relist = false);
public sealed record PayloadOff([property: JsonPropertyName("name")] string Name, [property: JsonPropertyName("realm")] string Realm, [property: JsonPropertyName("faction")] string Faction);
public sealed record PayloadSeen([property: JsonPropertyName("name")] string Name, [property: JsonPropertyName("realm")] string Realm, [property: JsonPropertyName("faction")] string Faction, [property: JsonPropertyName("at")] long At, [property: JsonPropertyName("place")] int Place);
public sealed record SendPayload([property: JsonPropertyName("v")] int V, [property: JsonPropertyName("install")] string Install, [property: JsonPropertyName("chars")] IReadOnlyList<PayloadChar> Chars, [property: JsonPropertyName("off")] IReadOnlyList<PayloadOff> Off, [property: JsonPropertyName("seen")] IReadOnlyList<PayloadSeen> Seen);
public sealed record ForgetPayload([property: JsonPropertyName("v")] int V, [property: JsonPropertyName("install")] string Install);

public sealed record FeedbackPayload([property: JsonPropertyName("v")] int V, [property: JsonPropertyName("install")] string Install, [property: JsonPropertyName("id")] string Id, [property: JsonPropertyName("at")] long At, [property: JsonPropertyName("ver")] string Ver, [property: JsonPropertyName("text")] string Text);

public static class PayloadBuilder
{
    public const int MaxChars = 50, MaxSeen = 200, MaxPayloadBytes = 16 * 1024;

    public static SendPayload Build(AccountSnapshot snapshot, HelperSettings settings, IReadOnlyDictionary<(string Realm, string Faction), RealmList> heldLists) =>
        Build([snapshot], settings, heldLists);

    public static SendPayload Build(IEnumerable<AccountSnapshot> snapshots, HelperSettings settings, IReadOnlyDictionary<(string Realm, string Faction), RealmList> heldLists)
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
                continue;
            }
            bool hasSnap = CharacterMerge.TryListMe(listMeByChar, c, out bool listMe);
            if (hasSnap)
            {
                if (listMe)
                {
                    if (c.Ticked)
                    {
                        if (ListRules.IsValidRole(c.Role) && chars.Count < MaxChars) chars.Add(new(c.Name, c.Realm, c.Faction, c.Role, c.TakenOffOnSite));
                    }
                    else if (c.WasListed || c.SentUnconfirmed || c.PendingOff)
                    {
                        off.Add(new(c.Name, c.Realm, c.Faction));
                    }
                }
                else if (c.Ticked || c.WasListed || c.SentUnconfirmed || c.PendingOff)
                {
                    off.Add(new(c.Name, c.Realm, c.Faction));
                }
            }
            else if (c.PendingOff || (!c.Ticked && (c.WasListed || c.SentUnconfirmed)))
            {
                off.Add(new(c.Name, c.Realm, c.Faction));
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
        return new(1, settings.Install, chars, off, seenMap.Values.OrderByDescending(x => x.At).ThenBy(x => x.Name, StringComparer.Ordinal).Take(MaxSeen).ToList());
    }

    public static (SendPayload Fitted, string Json) FitAndSerialize(SendPayload payload)
    {
        List<PayloadOff> off = new();
        List<PayloadChar> chars = new();
        List<PayloadSeen> seen = new();
        SendPayload current = payload with { Off = off, Chars = chars, Seen = seen };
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

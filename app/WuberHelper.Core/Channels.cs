using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace WuberHelper.Core;

/// <summary>
/// Which of Wuber's own chat channel names work, per world (realm type and side). Names and states only.
/// Wuber saves them in Wuber.lua as
/// WuberDB.chanCycle.worlds["EU-PvE|H"] = { live = "WuberNet", liveAt = time, dead = { ["wuberrideh"] = time } };
/// a Wuber that has not saved that yet simply gives nothing.
/// </summary>
public static partial class ChannelNames
{
    public const int MaxDead = 12, MaxWorlds = 16;

    // Only names Wuber makes itself: no spaces, so never a character name, and nothing that could break out of a Lua string.
    [GeneratedRegex(@"\AWuber[A-Za-z0-9]{1,16}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static bool IsValid(string? name) => name is not null && Pattern().IsMatch(name);
}

public sealed record DeadChannel(string Name, long At);

/// <summary>One world as a saved file has it.</summary>
public sealed record ChannelWorld(string Realm, string Faction, string? Live, long LiveAt, IReadOnlyList<DeadChannel> Dead);

/// <summary>One world as the shared list has it.</summary>
public sealed record ChannelNews(string? Live, IReadOnlyList<string> Dead, long Made);

public sealed record PayloadChannel(
    [property: JsonPropertyName("realm")] string Realm,
    [property: JsonPropertyName("faction")] string Faction,
    [property: JsonPropertyName("live"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Live,
    [property: JsonPropertyName("dead")] IReadOnlyList<string> Dead);

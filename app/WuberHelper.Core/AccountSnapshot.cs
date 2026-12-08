using System.Text.RegularExpressions;

namespace WuberHelper.Core;

public static partial class NameValidator
{
    [GeneratedRegex(@"\A\p{L}[\p{L}'-]* \p{L}[\p{L}'-]*\z")]
    private static partial Regex NamePattern();

    public static bool IsValidName(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= 40 && NamePattern().IsMatch(name);
}

public sealed record CharacterRecord(string Name, string RealmType, bool ListMe, bool WasDriver, bool IsCrew = false);

public sealed record DriverSighting(string Name, long At, string RealmType, bool Unlisted);

public sealed record AccountSnapshot(
    string AccountName,
    string? AccountRuleset,
    IReadOnlyList<CharacterRecord> Characters,
    IReadOnlyList<DriverSighting> Sightings)
{
    public const string UnknownRealmType = "unknown";
}

public sealed record SavedFileReadResult(bool Success, AccountSnapshot? Snapshot, string? Error)
{
    public static SavedFileReadResult Ok(AccountSnapshot snapshot) => new(true, snapshot, null);
    public static SavedFileReadResult Fail(string error) => new(false, null, error);
}

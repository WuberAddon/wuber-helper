using Xunit;

namespace WuberHelper.Core.Tests;

public sealed class CharacterMergeTests
{
    private static readonly DateTime Older = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Newer = new(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);

    private static AccountSnapshot Snap(string account, DateTime? written, params CharacterRecord[] chars) =>
        new(account, "EU-PvE", chars, []) { WrittenAtUtc = written };

    [Fact]
    public void SameCharacterInTwoFiles_ListedOnce_NameLetterCaseIgnored()
    {
        var a = Snap("A", Older, new CharacterRecord("Mia Farwalker", "EU-PvE", true, true));
        var b = Snap("B", Older, new CharacterRecord("mia farwalker", "EU-PvE", true, true));

        IReadOnlyList<CharacterRecord> merged = CharacterMerge.Merge([a, b]);

        Assert.Single(merged);
        Assert.Equal("Mia Farwalker", merged[0].Name);
    }

    [Fact]
    public void WhenCopiesDiffer_TheFileWrittenMostRecentlyWins_TickedStateIncluded()
    {
        var olderCopy = Snap("A", Older, new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: true, WasDriver: true));
        var newerCopy = Snap("B", Newer, new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: false, WasDriver: false));

        CharacterRecord first = Assert.Single(CharacterMerge.Merge([olderCopy, newerCopy]));
        CharacterRecord second = Assert.Single(CharacterMerge.Merge([newerCopy, olderCopy]));

        Assert.False(first.ListMe);
        Assert.False(first.WasDriver);
        Assert.False(second.ListMe);
        Assert.False(second.WasDriver);
    }

    [Fact]
    public void WhenTheNewerCopyHasListMeOn_ItWinsOverAnOlderCopyWithItOff()
    {
        var olderCopy = Snap("A", Older, new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: false, WasDriver: false));
        var newerCopy = Snap("B", Newer, new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: true, WasDriver: true));

        CharacterRecord only = Assert.Single(CharacterMerge.Merge([newerCopy, olderCopy]));

        Assert.True(only.ListMe);
        Assert.True(only.WasDriver);
    }

    [Fact]
    public void WhenTimesAreUnknownOrEqual_ListMeStaysOnlyIfEveryCopyHasItOn()
    {
        var a = Snap("A", null, new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: true, WasDriver: true));
        var b = Snap("B", null, new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: false, WasDriver: true));

        Assert.False(Assert.Single(CharacterMerge.Merge([a, b])).ListMe);
        Assert.False(Assert.Single(CharacterMerge.Merge([b, a])).ListMe);
    }

    [Fact]
    public void SameNameOnAnotherRealmType_IsAnotherCharacter_AndOrderIsKept()
    {
        var a = Snap("A", Older,
            new CharacterRecord("Mia Farwalker", "EU-PvE", true, true),
            new CharacterRecord("Dan Oakhollow", "EU-PvE", true, false));
        var b = Snap("B", Newer,
            new CharacterRecord("Mia Farwalker", "US-PvP", true, true),
            new CharacterRecord("Dan Oakhollow", "EU-PvE", true, false));

        IReadOnlyList<CharacterRecord> merged = CharacterMerge.Merge([a, b]);

        Assert.Equal(
            [("Mia Farwalker", "EU-PvE"), ("Dan Oakhollow", "EU-PvE"), ("Mia Farwalker", "US-PvP")],
            merged.Select(r => (r.Name, r.RealmType)).ToArray());
    }

    [Fact]
    public void SavedChoices_WithTheSameCharacterTwice_ShowOnce_AndATickedOneIsKept()
    {
        var unticked = new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = false };
        var ticked = new CharacterChoice { Name = "mia farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true };
        var otherSide = new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "A", Role = "d", Ticked = true };

        List<CharacterChoice> distinct = CharacterMerge.DistinctChoices([unticked, ticked, otherSide]);

        Assert.Equal(2, distinct.Count);
        Assert.Same(ticked, distinct[0]);
        Assert.Same(otherSide, distinct[1]);
    }

    [Fact]
    public void Upload_SendsACharacterOnce_EvenWhenTwoFilesAndTwoSavedChoicesCarryIt()
    {
        var a = Snap("A", Older, new CharacterRecord("Mia Farwalker", "EU-PvE", true, true));
        var b = Snap("B", Newer, new CharacterRecord("Mia Farwalker", "EU-PvE", true, true));
        var settings = new HelperSettings
        {
            Install = "0123456789abcdef0123456789abcdef",
            Characters =
            [
                new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true },
                new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true }
            ]
        };

        SendPayload payload = PayloadBuilder.Build([a, b], settings, new Dictionary<(string Realm, string Faction), RealmList>());

        PayloadChar sent = Assert.Single(payload.Chars);
        Assert.Equal("Mia Farwalker", sent.Name);
    }

    [Fact]
    public void Upload_UsesTheNewerFilesListMe_WhenTheCopiesDiffer()
    {
        var olderOn = Snap("A", Older, new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: true, WasDriver: true));
        var newerOff = Snap("B", Newer, new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: false, WasDriver: true));
        var settings = new HelperSettings
        {
            Install = "0123456789abcdef0123456789abcdef",
            Characters = [new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true }]
        };

        SendPayload payload = PayloadBuilder.Build([olderOn, newerOff], settings, new Dictionary<(string Realm, string Faction), RealmList>());

        Assert.Empty(payload.Chars);
        Assert.Single(payload.Off);
    }

    [Fact]
    public void ReadingTheSameFileTwice_GivesTheFileWriteTime()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wh-cm-" + Guid.NewGuid().ToString("N"), "ACC", "SavedVariables");
        Directory.CreateDirectory(dir);
        try
        {
            string lua = Path.Combine(dir, "Wuber.lua");
            File.WriteAllText(lua, "WuberDB = {}\n");
            File.SetLastWriteTimeUtc(lua, Newer);

            AccountSnapshot snap = SavedFileReader.ReadFile(lua).Snapshot!;

            Assert.Equal(Newer, snap.WrittenAtUtc);
        }
        finally { Directory.Delete(Path.GetFullPath(Path.Combine(dir, "..", "..")), recursive: true); }
    }
}

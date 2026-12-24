using Xunit;

namespace WuberHelper.Core.Tests;

/// <summary>
/// What a newer Wuber saves about each character (its side, and the server id of its GUID): read from the saved file,
/// merged across account folders, and filled into the choices the player has not made yet. All names are made up.
/// </summary>
public sealed class SavedFactsTests : IDisposable
{
    private static readonly DateTime Older = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Newer = new(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
    private static readonly IReadOnlyDictionary<(string Realm, string Faction), RealmList> NoLists = new Dictionary<(string Realm, string Faction), RealmList>();
    private const string Unknown = AccountSnapshot.UnknownRealmType;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "wh-facts-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private AccountSnapshot Read(string account, string lua)
    {
        string sv = Path.Combine(_dir, "WTF", "Account", account, "SavedVariables");
        Directory.CreateDirectory(sv);
        string path = Path.Combine(sv, "Wuber.lua");
        File.WriteAllText(path, lua);
        SavedFileReadResult r = SavedFileReader.ReadFile(path);
        Assert.True(r.Success, r.Error);
        return r.Snapshot!;
    }

    private static AccountSnapshot Snap(string account, DateTime? written, params CharacterRecord[] chars) =>
        new(account, null, chars, []) { WrittenAtUtc = written };

    private static CharacterRecord Char(string name, string realm, string? side = null, long? server = null, bool listMe = true) =>
        new(name, realm, listMe, WasDriver: false, IsCrew: false, Faction: side, ServerId: server);

    // ---- reading ----

    [Fact]
    public void Reader_ReadsTheSideAndServerId_WuberSaved()
    {
        AccountSnapshot snap = Read("ACC", """
            WuberDB = {
            	["chars"] = {
            		["mia farwalker"] = { ["ruleset"] = "EU-PvE", ["faction"] = "H", ["server"] = 6939, ["drive"] = true },
            		["dan oakhollow"] = { ["faction"] = "A", ["server"] = 7001 },
            	},
            }
            """);

        CharacterRecord mia = snap.Characters.Single(c => c.Name == "mia farwalker");
        Assert.Equal(("EU-PvE", "H", (long?)6939), (mia.RealmType, mia.Faction, mia.ServerId));
        CharacterRecord dan = snap.Characters.Single(c => c.Name == "dan oakhollow");
        Assert.Equal((Unknown, "A", (long?)7001), (dan.RealmType, dan.Faction, dan.ServerId));
    }

    [Fact]
    public void Reader_OlderWuberOrNoSideYet_GivesNoSideAndNoServerId()
    {
        AccountSnapshot snap = Read("ACC", """
            WuberDB = {
            	["chars"] = {
            		["tia stonepath"] = { ["drive"] = true },
            		["pan neutral"] = { ["server"] = 7001, ["ruleset"] = "US-PvP" },
            	},
            }
            """);

        CharacterRecord tia = snap.Characters.Single(c => c.Name == "tia stonepath");
        Assert.Null(tia.Faction);
        Assert.Null(tia.ServerId);
        // A character with no side yet (a neutral one): Wuber saves none, and none is made up.
        CharacterRecord pan = snap.Characters.Single(c => c.Name == "pan neutral");
        Assert.Null(pan.Faction);
        Assert.Equal((long?)7001, pan.ServerId);
    }

    [Theory]
    [InlineData("""["faction"] = "Horde" """)]
    [InlineData("""["faction"] = "h" """)]
    [InlineData("""["faction"] = "N" """)]
    [InlineData("""["faction"] = "" """)]
    [InlineData("""["faction"] = true """)]
    [InlineData("""["faction"] = 1 """)]
    [InlineData("""["faction"] = { "H" } """)]
    public void Reader_AnythingButHOrA_IsNoSide(string field)
    {
        AccountSnapshot snap = Read("ACC", "WuberDB = { [\"chars\"] = { [\"odd values\"] = { " + field + " } } }");
        Assert.Null(Assert.Single(snap.Characters).Faction);
    }

    [Theory]
    [InlineData("""["server"] = "6939" """)]
    [InlineData("""["server"] = 0 """)]
    [InlineData("""["server"] = -4 """)]
    [InlineData("""["server"] = 12.5 """)]
    [InlineData("""["server"] = 1e300 """)]
    [InlineData("""["server"] = -nan(ind) """)]
    [InlineData("""["server"] = true """)]
    public void Reader_AnythingButAWholePositiveNumber_IsNoServerId(string field)
    {
        AccountSnapshot snap = Read("ACC", "WuberDB = { [\"chars\"] = { [\"odd values\"] = { " + field + " } } }");
        Assert.Null(Assert.Single(snap.Characters).ServerId);
    }

    // ---- one server id is one realm type ----

    [Fact]
    public void Merge_CharacterWithNoRealmType_TakesTheOneItsServerIdHasInAnotherAccountFolder()
    {
        var first = Snap("12345#1", Older, Char("Ivo Brightwater", "EU-PvP", "H", 7100));
        var second = Snap("12345#2", Newer,
            Char("Lena Duskmoor", Unknown, "H", 7100),     // same server id as Ivo
            Char("Kael Ironbrook", Unknown, "A", 7200),    // a server id nobody names
            Char("Oren Ashfield", Unknown, "A"));          // no server id at all (an older Wuber)

        Dictionary<string, CharacterRecord> merged = CharacterMerge.Merge([first, second]).ToDictionary(c => c.Name);

        Assert.Equal("EU-PvP", merged["Lena Duskmoor"].RealmType);
        Assert.Equal(Unknown, merged["Kael Ironbrook"].RealmType);
        Assert.Equal(Unknown, merged["Oren Ashfield"].RealmType);
        Assert.Equal("EU-PvP", merged["Ivo Brightwater"].RealmType);
        // the same whichever folder is read first
        Assert.Equal("EU-PvP", CharacterMerge.Merge([second, first]).Single(c => c.Name == "Lena Duskmoor").RealmType);
    }

    [Fact]
    public void Merge_ServerIdNamedUnderTwoRealmTypes_GuessesNeither()
    {
        var snap = Snap("ACC", Older,
            Char("Ivo Brightwater", "EU-PvP", "H", 7100),
            Char("Mara Stillwind", "EU-RP", "H", 7100),
            Char("Lena Duskmoor", Unknown, "H", 7100));

        Assert.Equal(Unknown, CharacterMerge.Merge([snap]).Single(c => c.Name == "Lena Duskmoor").RealmType);
    }

    [Fact]
    public void Merge_ServerIdOfARealmTypeThisHelperDoesNotKnow_SaysThatRealmType()
    {
        var snap = Snap("ACC", Older, Char("Pell Rowan", "US-Seasonal", "A", 7300), Char("Lena Duskmoor", Unknown, "A", 7300));

        CharacterRecord lena = CharacterMerge.Merge([snap]).Single(c => c.Name == "Lena Duskmoor");
        Assert.Equal("US-Seasonal", lena.RealmType);
        Assert.False(ListRules.IsValidRealmType(lena.RealmType));
    }

    [Fact]
    public void Merge_ARealmTypeTheFileNames_IsNeverChangedByAServerId()
    {
        var snap = Snap("ACC", Older, Char("Ivo Brightwater", "EU-PvP", "H", 7100), Char("Mara Stillwind", "EU-RP", "H", 7100));

        Dictionary<string, string> realm = CharacterMerge.Merge([snap]).ToDictionary(c => c.Name, c => c.RealmType);
        Assert.Equal(("EU-PvP", "EU-RP"), (realm["Ivo Brightwater"], realm["Mara Stillwind"]));
    }

    // ---- copies of one character ----

    [Fact]
    public void Merge_NewestCopyWithoutTheSide_KeepsTheSideAndServerIdAnOlderCopyHas()
    {
        // An account folder copied to a second account before Wuber saved sides: its stale copy is written later.
        var own = Snap("12345#1", Older, Char("Mia Farwalker", "EU-PvE", "A", 6939));
        var copied = Snap("12345#2", Newer, Char("Mia Farwalker", "EU-PvE", listMe: false));

        foreach (AccountSnapshot[] order in new[] { new[] { own, copied }, new[] { copied, own } })
        {
            CharacterRecord mia = Assert.Single(CharacterMerge.Merge(order));
            Assert.False(mia.ListMe); // the newest copy still decides the rest
            Assert.Equal(("A", (long?)6939), (mia.Faction, mia.ServerId));
        }
    }

    [Fact]
    public void Merge_TwoCopiesWithASide_TheNewestOneCounts()
    {
        var old = Snap("12345#1", Older, Char("Mia Farwalker", "EU-PvE", "H", 6939));
        var now = Snap("12345#2", Newer, Char("Mia Farwalker", "EU-PvE", "A", 6941));

        Assert.Equal(("A", (long?)6941), Side(CharacterMerge.Merge([old, now])));
        Assert.Equal(("A", (long?)6941), Side(CharacterMerge.Merge([now, old])));

        static (string?, long?) Side(IReadOnlyList<CharacterRecord> merged) => (Assert.Single(merged).Faction, Assert.Single(merged).ServerId);
    }

    [Fact]
    public void Merge_CopyThatNamesNoRealmType_BringsItsSideToTheNamedOne()
    {
        var named = Snap("12345#1", Older, Char("Mia Farwalker", "EU-PvE"));
        var unnamed = Snap("12345#2", Newer, Char("Mia Farwalker", Unknown, "H"));

        CharacterRecord mia = Assert.Single(CharacterMerge.Merge([named, unnamed]));
        Assert.Equal(("EU-PvE", "H"), (mia.RealmType, mia.Faction));
    }

    // ---- filling the player's choices ----

    private static HelperSettings Settings(params CharacterChoice[] chars) => new() { Install = new string('a', 32), Characters = chars.ToList() };

    [Fact]
    public void Fill_CharacterNothingWasPickedFor_GetsItsRealmTypeAndSide_AndIsSentOnceTicked()
    {
        var c = new CharacterChoice { Name = "Mia Farwalker", Role = "r" };
        HelperSettings settings = Settings(c);
        AccountSnapshot snap = Snap("ACC", Older, Char("mia farwalker", "EU-PvE", "A", 6939));

        Assert.True(settings.FillFromFiles(CharacterMerge.Merge([snap])));
        Assert.Equal(("EU-PvE", "A", false, false), (c.Realm, c.Faction, c.Ticked, c.RealmPicked));
        Assert.False(settings.FillFromFiles(CharacterMerge.Merge([snap]))); // nothing more to fill
        Assert.Empty(PayloadBuilder.Build([snap], settings, NoLists).Chars);  // filling in lists nobody

        c.Ticked = true;
        PayloadChar sent = Assert.Single(PayloadBuilder.Build([snap], settings, NoLists).Chars);
        Assert.Equal(("Mia Farwalker", "EU-PvE", "A"), (sent.Name, sent.Realm, sent.Faction));
    }

    [Fact]
    public void Fill_NeverChangesWhatThePlayerPicked()
    {
        var c = new CharacterChoice { Name = "Mia Farwalker", Realm = "US-PvP", RealmPicked = true, Faction = "H", Role = "r" };
        HelperSettings settings = Settings(c);

        Assert.False(settings.FillFromFiles([Char("Mia Farwalker", "EU-PvE", "A", 6939)]));
        Assert.Equal(("US-PvP", "H"), (c.Realm, c.Faction));
    }

    [Fact]
    public void Fill_PickedRealmTypeTheFileDoesNotName_StillGetsTheSide()
    {
        var c = new CharacterChoice { Name = "Mia Farwalker", Realm = "US-PvP", RealmPicked = true, Role = "r" };
        HelperSettings settings = Settings(c);

        Assert.True(settings.FillFromFiles([Char("Mia Farwalker", Unknown, "A")]));
        Assert.Equal(("US-PvP", "A"), (c.Realm, c.Faction));
    }

    [Theory]
    [InlineData("ticked")]
    [InlineData("listed")]
    [InlineData("sent")]
    [InlineData("pendingOff")]
    [InlineData("moved")]
    public void Fill_NeverTouchesACharacterThatIsTickedOrHasSomethingOnTheList(string state)
    {
        var c = new CharacterChoice { Name = "Mia Farwalker", Role = "r" };
        switch (state)
        {
            case "ticked": c.Ticked = true; break;
            case "listed": c.WasListed = true; break;
            case "sent": c.SentUnconfirmed = true; break;
            case "pendingOff": c.PendingOff = true; break;
            default: c.PreviousFaction = "H"; break;
        }
        HelperSettings settings = Settings(c);

        Assert.False(settings.FillFromFiles([Char("Mia Farwalker", "EU-PvE", "A", 6939)]));
        Assert.Equal((string.Empty, string.Empty), (c.Realm, c.Faction));
    }

    [Fact]
    public void Fill_SameNameOnTwoRealmTypes_FillsNothing()
    {
        var c = new CharacterChoice { Name = "Mia Farwalker", Role = "r" };
        HelperSettings settings = Settings(c);

        Assert.False(settings.FillFromFiles([Char("Mia Farwalker", "EU-PvE", "A"), Char("Mia Farwalker", "US-PvP", "H")]));
        Assert.Equal((string.Empty, string.Empty), (c.Realm, c.Faction));
    }

    [Fact]
    public void Fill_NameSavedTwice_FillsNeitherEntry_SoTheUnplacedTwinIsStillDropped()
    {
        // What an older version saved for a character copied into a second account folder: the placed entry and a twin.
        var placed = new CharacterChoice { Name = "ivo brightwater", Realm = "EU-PvE", RealmPicked = true, Faction = "H", Role = "d", Ticked = true, WasListed = true };
        var twin = new CharacterChoice { Name = "Ivo Brightwater", Role = "d" };
        HelperSettings settings = Settings(placed, twin);

        Assert.False(settings.FillFromFiles([Char("ivo brightwater", "EU-PvE", "H", 6939)]));
        Assert.Equal((string.Empty, string.Empty), (twin.Realm, twin.Faction));
        Assert.Same(placed, Assert.Single(CharacterMerge.DistinctChoices(settings.Characters)));
    }

    [Fact]
    public void Fill_RealmTypeCopiedByAnOlderVersion_IsReplacedByTheOneTheFileNames()
    {
        // RealmPicked false and the file names another realm type: that realm type was never the player's.
        var c = new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvP", Role = "r" };
        HelperSettings settings = Settings(c);

        Assert.True(settings.FillFromFiles([Char("Mia Farwalker", "EU-RP", "H")]));
        Assert.Equal(("EU-RP", "H"), (c.Realm, c.Faction));
    }

    [Fact]
    public void Fill_FileKnowsTheSideButNoRealmType_FillsTheSideOnly()
    {
        var c = new CharacterChoice { Name = "Lena Duskmoor", Role = "r" };
        HelperSettings settings = Settings(c);

        Assert.True(settings.FillFromFiles([Char("Lena Duskmoor", Unknown, "H", 7200)]));
        Assert.Equal((string.Empty, "H"), (c.Realm, c.Faction));
    }

    [Fact]
    public void Fill_RealmTypeThisHelperDoesNotKnow_OrNoSide_FillsNothing()
    {
        var pell = new CharacterChoice { Name = "Pell Rowan", Role = "r" };
        var pan = new CharacterChoice { Name = "Pan Neutral", Realm = "EU-PvE", RealmPicked = true, Role = "r" };
        var gone = new CharacterChoice { Name = "Gone Away", Role = "r" };
        HelperSettings settings = Settings(pell, pan, gone);

        Assert.False(settings.FillFromFiles([Char("Pell Rowan", "US-Seasonal", "A"), Char("Pan Neutral", "EU-PvE")]));
        Assert.Equal((string.Empty, string.Empty), (pell.Realm, pell.Faction));
        Assert.Equal(("EU-PvE", string.Empty), (pan.Realm, pan.Faction));
        Assert.Equal((string.Empty, string.Empty), (gone.Realm, gone.Faction));
    }
}

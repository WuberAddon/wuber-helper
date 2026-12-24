using System.Diagnostics;
using WuberHelper.RealFolders;
using Xunit;

namespace WuberHelper.Core.Tests;

/// <summary>
/// The Helper's own reading of whole game folders shaped like real ones (see RealFolders/WtfTree.cs): the game is
/// found, every account folder's saved file is read, and every character comes out once with its own realm type,
/// role and "List me". The windows are tested against the same folders in WuberHelper.Tests.
/// </summary>
public sealed class RealFoldersTests
{
    private static GameInstallInfo Find(WtfTree t, string? chosen = null, string? registry = null) =>
        GameFolders.Find(chosen ?? t.GameRoot, () => registry, t.NoGameHere);

    private static void AssertEveryCharacterOnce(RealFolderScenario s)
    {
        GameInstallInfo g = Find(s.Tree);
        Assert.True(g.Found, g.Error);
        Assert.Equal(Path.GetFullPath(s.Tree.Client), g.ClientFolder);
        Assert.Equal("2.6.4", g.WuberVersion);
        Assert.Equal(s.SavedFiles, g.SavedFiles.Count);

        List<SavedFileReadResult> reads = g.SavedFiles.Select(p => SavedFileReader.ReadFile(p)).ToList();
        Assert.Equal(s.ReadableFiles, reads.Count(r => r.Success));
        List<AccountSnapshot> snaps = reads.Where(r => r.Success).Select(r => r.Snapshot!).ToList();
        IReadOnlyList<CharacterRecord> merged = CharacterMerge.Merge(snaps);

        List<string> names = merged.Select(c => c.Name.ToLowerInvariant()).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.Equal(s.Characters.Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal).ToList(), names);
        foreach (Expected want in s.Characters)
        {
            CharacterRecord got = merged.Single(c => c.Name.Equals(want.Name, StringComparison.OrdinalIgnoreCase));
            Assert.Equal((want.Name, want.Realm, want.Driver, want.ListMe), (want.Name, got.RealmType, got.WasDriver, got.ListMe));
        }

        // What would be sent when the player ticks everyone: each name once, under its own (or the picked) realm type.
        var settings = new HelperSettings { Install = new string('a', 32) };
        foreach (Expected want in s.Characters.Where(c => c.Realm == AccountSnapshot.UnknownRealmType || ListRules.IsValidRealmType(c.Realm)))
        {
            bool named = ListRules.IsValidRealmType(want.Realm);
            settings.Characters.Add(new CharacterChoice { Name = want.Name, Realm = named ? want.Realm : "EU-PvP", RealmPicked = !named, Faction = "A", Role = want.Driver ? "d" : "r", Ticked = true });
        }
        SendPayload payload = PayloadBuilder.Build(snaps, settings, new Dictionary<(string Realm, string Faction), RealmList>());
        List<string> wantSent = s.Characters.Where(c => c.ListMe && (c.Realm == AccountSnapshot.UnknownRealmType || ListRules.IsValidRealmType(c.Realm)))
            .Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.Equal(wantSent, payload.Chars.Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal).ToList());
        foreach (PayloadChar sent in payload.Chars)
        {
            Expected want = s.Characters.Single(x => x.Name.Equals(sent.Name, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(ListRules.IsValidRealmType(want.Realm) ? want.Realm : "EU-PvP", sent.Realm);
        }
    }

    [Fact]
    public void SeveralAccounts_NumberedAndNamed_OnAnotherDrive()
    {
        using RealFolderScenario s = RealFolderScenarios.SeveralAccounts();
        AssertEveryCharacterOnce(s);
    }

    [LinksFact]
    public void AccountFoldersThatAreJunctionsAndLinks()
    {
        using RealFolderScenario s = RealFolderScenarios.Junctions();
        AssertEveryCharacterOnce(s);
    }

    [LinksFact]
    public void AccountFolderThatIsAFolderSymbolicLink_WhereWindowsAllowsOne()
    {
        using WtfTree t = new();
        t.Account("REAL", SavedLua.Text([new SavedChar("ivo brightwater", "EU-PvE", Drive: true)]));
        if (!WtfTree.FolderSymlink(t.AccountDir("SYMLINK"), t.AccountDir("REAL"))) return; // needs a right most users do not have

        GameInstallInfo g = Find(t);

        Assert.Single(g.SavedFiles);
        Assert.Single(CharacterMerge.Merge(g.SavedFiles.Select(p => SavedFileReader.ReadFile(p).Snapshot!)));
    }

    [Fact]
    public void AccountFolderCopiedToASecondAccount_CharacterWithAndWithoutARealmType_IsOneCharacter()
    {
        using RealFolderScenario s = RealFolderScenarios.CopiedAccount();
        AssertEveryCharacterOnce(s);
    }

    [Fact]
    public void OddAndMissingValues()
    {
        using RealFolderScenario s = RealFolderScenarios.OddAndMissingValues();
        AssertEveryCharacterOnce(s);
    }

    [Fact]
    public void SavedFileWithAByteOrderMark_IsRead()
    {
        using RealFolderScenario s = RealFolderScenarios.OddAndMissingValues();
        SavedFileReadResult r = SavedFileReader.ReadFile(s.Tree.SavedFile("EDITED"));
        Assert.True(r.Success, r.Error);
        Assert.Equal("dara fennick", Assert.Single(r.Snapshot!.Characters).Name);
    }

    [Fact]
    public void OldWuberSavedFiles()
    {
        using RealFolderScenario s = RealFolderScenarios.OldWuberFiles();
        AssertEveryCharacterOnce(s);
    }

    [Fact]
    public void VeryLargeFiles_AreReadInGoodTime_AndOneOverTheLimitHidesNothingElse()
    {
        using RealFolderScenario s = RealFolderScenarios.VeryLargeFiles();
        Assert.True(new FileInfo(s.Tree.SavedFile("LONGTIME")).Length > 3 * 1024 * 1024);
        Assert.True(new FileInfo(s.Tree.SavedFile("TOOBIG")).Length > SavedFileReader.MaxFileSizeBytes);

        Stopwatch watch = Stopwatch.StartNew();
        AssertEveryCharacterOnce(s);
        watch.Stop();

        // Finding the game, reading both accounts and merging: seconds would freeze the window, so a wide margin for slow machines.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"took {watch.Elapsed.TotalSeconds:0.0} s");
    }

    [Fact]
    public void ReadOnlySavedFiles_AreRead()
    {
        using RealFolderScenario s = RealFolderScenarios.ReadOnlyFiles();
        AssertEveryCharacterOnce(s);
    }

    [Fact]
    public void ReadOnlyHelperFiles_FromAnEarlierCopy_AreWrittenOver()
    {
        using RealFolderScenario s = RealFolderScenarios.ReadOnlyFiles();
        var list = new RealmList(1, 1765093320, "EU-PvE", "H", [new ListEntry("Wyn Tallowmere", "d", 1765091400, 3)]);

        DataFileWriter.Write(s.Tree.Client, 16001, new Dictionary<(string Realm, string Faction), RealmList> { [("EU-PvE", "H")] = list }, [("EU-PvE", "H")]);

        Assert.Contains("Wyn Tallowmere|d|1765091400|3", File.ReadAllText(s.Tree.HelperDataFile));
        // And a second time, over the file it has just written.
        DataFileWriter.Write(s.Tree.Client, 16001, new Dictionary<(string Realm, string Faction), RealmList> { [("EU-PvE", "H")] = list with { Made = 1765093999 } }, [("EU-PvE", "H")]);
        Assert.Contains("made = 1765093999", File.ReadAllText(s.Tree.HelperDataFile));
    }

    // The player is asked to show the World of Warcraft folder; people pick the folder they know, at any depth.
    // (Folders are written with "|" between them here and joined below.)
    [Theory]
    [InlineData("")]
    [InlineData("_forever_")]
    [InlineData("_forever_|")]
    [InlineData("_forever_|WTF")]
    [InlineData("_forever_|WTF|Account")]
    [InlineData("_forever_|WTF|Account|12345#1")]
    [InlineData("_forever_|WTF|Account|12345#1|SavedVariables")]
    [InlineData("_forever_|Interface")]
    [InlineData("_forever_|Interface|AddOns")]
    [InlineData("_forever_|Interface|AddOns|Wuber")]
    [InlineData("_retail_")]
    [InlineData("_retail_|Interface|AddOns")]
    public void GameOnAnotherDrive_IsFoundFromAnyFolderOfItThePlayerPicks(string pickedFolders)
    {
        string picked = pickedFolders.Replace('|', Path.DirectorySeparatorChar);
        using WtfTree t = new(@"Spiele & Jeux é\World of Warcraft");
        t.Account("12345#1", SavedLua.Text([new SavedChar("ivo brightwater", "EU-PvE", Drive: true)]));
        // Another version of the game beside it, without Wuber.
        Directory.CreateDirectory(Path.Combine(t.GameRoot, "_retail_", "Interface", "AddOns", "OtherAddon"));

        GameInstallInfo g = Find(t, chosen: Path.Combine(t.GameRoot, picked));

        Assert.True(g.Found, g.Error);
        Assert.Equal(Path.GetFullPath(t.Client), g.ClientFolder);
        Assert.Single(g.SavedFiles);
    }

    [Theory]
    [InlineData("")]
    [InlineData(@"_forever_\")]
    [InlineData(@"_retail_\")]
    public void GameOnAnotherDrive_IsFoundFromTheInstallPathWindowsRemembers(string remembered)
    {
        using WtfTree t = new(@"Spiele & Jeux é\World of Warcraft");
        t.Account("12345#1", SavedLua.Text([new SavedChar("ivo brightwater", "EU-PvE", Drive: true)]));
        Directory.CreateDirectory(Path.Combine(t.GameRoot, "_retail_", "Interface", "AddOns"));

        GameInstallInfo g = GameFolders.Find(null, () => Path.Combine(t.GameRoot, remembered), t.NoGameHere);

        Assert.True(g.Found, g.Error);
        Assert.Equal(Path.GetFullPath(t.Client), g.ClientFolder);
    }

    [Fact]
    public void FolderThatHoldsNoGame_IsNotFound_AndNothingThrows()
    {
        using WtfTree t = new(installWuber: false);

        Assert.False(Find(t).Found);
        Assert.False(Find(t, chosen: Path.Combine(t.Client, "WTF")).Found);
        Assert.False(Find(t, chosen: "not a path: <>|?*").Found);
        Assert.False(GameFolders.Find(null, () => Path.Combine(t.Root, "nowhere", "at all") + Path.DirectorySeparatorChar, t.NoGameHere).Found);
    }

    [Fact]
    public void GameThatKeepsEverythingInOneFolder_IsFound()
    {
        using WtfTree t = new(@"Portable\WoW", client: "");
        t.Account("SOLO", SavedLua.Text([new SavedChar("ivo brightwater", "EU-PvE", Drive: true)]));

        GameInstallInfo g = Find(t);

        Assert.True(g.Found);
        Assert.Equal(Path.GetFullPath(t.GameRoot), g.ClientFolder);
        Assert.Single(g.SavedFiles);
    }

    [Fact]
    public void WuberTocHeldOpenByAnotherProgram_GameIsStillFound()
    {
        using WtfTree t = new();
        t.Account("SOLO", SavedLua.Text([new SavedChar("ivo brightwater", "EU-PvE", Drive: true)]));
        string toc = Path.Combine(t.Client, "Interface", "AddOns", "Wuber", "Wuber.toc");
        // An addon updater or a virus scanner holds the file for a moment, just as the Helper starts.
        using FileStream held = new(toc, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        GameInstallInfo g = Find(t);

        Assert.True(g.Found);
        Assert.Null(g.WuberVersion);
        Assert.Single(g.SavedFiles);
    }

    [Fact]
    public void HelperDataFileHeldOpenByAnotherProgram_ReadingItDoesNotThrow()
    {
        using WtfTree t = new();
        WtfTree.Write(t.HelperDataFile, RealFolderScenarios.OldHelperData);
        using FileStream held = new(t.HelperDataFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var (lists, _) = DataFileWriter.Read(t.Client);

        Assert.Empty(lists);
    }

    [Fact]
    public void SavedFileHeldOpenByTheGame_WhileItWrites_HidesOnlyThatAccountForNow()
    {
        using RealFolderScenario s = RealFolderScenarios.SeveralAccounts();
        GameInstallInfo g = Find(s.Tree);
        using (new FileStream(s.Tree.SavedFile("12345#2"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            List<SavedFileReadResult> reads = g.SavedFiles.Select(p => SavedFileReader.ReadFile(p)).ToList();
            Assert.Equal(2, reads.Count(r => r.Success));
            Assert.Equal(6, CharacterMerge.Merge(reads.Where(r => r.Success).Select(r => r.Snapshot!)).Count);
        }
        Assert.Equal(9, CharacterMerge.Merge(g.SavedFiles.Select(p => SavedFileReader.ReadFile(p).Snapshot!)).Count);
    }

    [Fact]
    public void SettingsSavedByAnEarlierVersion_WithAnUnpickedTwinOfACharacter_KeepTheCharacterOnce()
    {
        var settings = new HelperSettings { Install = new string('a', 32) };
        settings.Characters.Add(new CharacterChoice { Name = "ivo brightwater", Realm = "EU-PvE", RealmPicked = true, Faction = "H", Role = "d", Ticked = true, WasListed = true });
        settings.Characters.Add(new CharacterChoice { Name = "Ivo Brightwater", Realm = string.Empty, Faction = string.Empty, Role = "d" });
        // A character with nothing picked yet and no twin stays.
        settings.Characters.Add(new CharacterChoice { Name = "lena duskmoor", Realm = string.Empty, Faction = string.Empty, Role = "r" });

        Assert.True(settings.KeepEachCharacterOnce());

        Assert.Equal(["ivo brightwater", "lena duskmoor"], settings.Characters.Select(c => c.Name).ToArray());
        Assert.Equal("EU-PvE", settings.Characters[0].Realm);
    }
}

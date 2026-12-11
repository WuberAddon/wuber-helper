using Xunit;

namespace WuberHelper.Core.Tests;

public sealed class SavedFileReaderTests
{
    private static string FixturePath(string account) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "wtf-root", "Account", account, "SavedVariables", "Wuber.lua");

    [Fact]
    public void FixtureAccount1_ReadsRulesetAndSeenDrivers_DropsDirectory()
    {
        SavedFileReadResult result = SavedFileReader.ReadFile(FixturePath("ACCOUNT1"), "ACCOUNT1");

        Assert.True(result.Success, result.Error);
        Assert.NotNull(result.Snapshot);
        Assert.Equal("ACCOUNT1", result.Snapshot.AccountName);
        Assert.Equal("EU-PvE", result.Snapshot.AccountRuleset);
        Assert.Empty(result.Snapshot.Characters);

        Assert.Equal(2, result.Snapshot.Sightings.Count);
        DriverSighting shy = Assert.Single(result.Snapshot.Sightings, s => s.Name == "Shy Lock");
        Assert.True(shy.Unlisted);
        Assert.Equal(1763410000, shy.At);
        Assert.Equal("EU-PvE", shy.RealmType);
        // (its own tag in the file; the account-wide ruleset is never borrowed)

        DriverSighting dan = Assert.Single(result.Snapshot.Sightings, s => s.Name == "Dan Driver");
        Assert.False(dan.Unlisted);
        Assert.Equal(1763390000, dan.At);
        Assert.Equal("EU-PvE", dan.RealmType);

        // WuberDB.directory entries must never be included
        Assert.DoesNotContain(result.Snapshot.Sightings, s => s.Name is "Bob Stone" or "Old Timer" or "Pvp Lock" or "Anita Lift");
    }

    [Fact]
    public void FixtureAccount2_DropsInvalidName_FallsBackToUnknown()
    {
        SavedFileReadResult result = SavedFileReader.ReadFile(FixturePath("ACCOUNT2"), "ACCOUNT2");

        Assert.True(result.Success, result.Error);
        Assert.NotNull(result.Snapshot);
        Assert.Null(result.Snapshot.AccountRuleset);

        Assert.Equal(2, result.Snapshot.Sightings.Count);
        DriverSighting bob = Assert.Single(result.Snapshot.Sightings, s => s.Name == "Bob Stone");
        Assert.Equal("EU-PvE", bob.RealmType);
        Assert.False(bob.Unlisted);

        DriverSighting nowhere = Assert.Single(result.Snapshot.Sightings, s => s.Name == "Nowhere Man");
        Assert.Equal(AccountSnapshot.UnknownRealmType, nowhere.RealmType);

        Assert.DoesNotContain(result.Snapshot.Sightings, s => s.Name.Contains('"'));
    }

    [Fact]
    public void Characters_ListMeAndWasDriver_OwnRulesetOrUnknown()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), "wh-chars-" + Guid.NewGuid().ToString("N") + ".lua");
        try
        {
            File.WriteAllText(tempFile, """
                WuberDB = {
                  ["ruleset"] = "US-PvP",
                  ["ignoredOther"] = { ["a"] = { 1, 2, 3 }, ["b"] = [==[long]==] },
                  ["chars"] = {
                    ["mia farwalker"] = { ["starter"] = false, ["drive"] = true, ["ruleset"] = "EU-PvE" },
                    ["dan oakhollow"] = { ["starter"] = true, ["drive"] = false },
                    ["tia stonepath"] = { ["drive"] = true },
                    ["bad|name"] = { ["starter"] = true },
                  },
                }
                """);

            SavedFileReadResult result = SavedFileReader.ReadFile(tempFile, "ACC");
            Assert.True(result.Success, result.Error);
            Assert.NotNull(result.Snapshot);
            Assert.Equal(3, result.Snapshot.Characters.Count);

            CharacterRecord mia = Assert.Single(result.Snapshot.Characters, c => c.Name == "mia farwalker");
            Assert.False(mia.ListMe);
            Assert.True(mia.WasDriver);
            Assert.Equal("EU-PvE", mia.RealmType);

            CharacterRecord dan = Assert.Single(result.Snapshot.Characters, c => c.Name == "dan oakhollow");
            Assert.True(dan.ListMe);
            Assert.False(dan.WasDriver);
            Assert.Equal(AccountSnapshot.UnknownRealmType, dan.RealmType);

            CharacterRecord tia = Assert.Single(result.Snapshot.Characters, c => c.Name == "tia stonepath");
            Assert.True(tia.ListMe);
            Assert.True(tia.WasDriver);
            Assert.Equal(AccountSnapshot.UnknownRealmType, tia.RealmType);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void NoOwnRuleset_NeverBorrowsTheAccountRuleset_CharactersAndSightings()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), "wh-borrow-" + Guid.NewGuid().ToString("N") + ".lua");
        try
        {
            // A PvP character logged in last, so the account-wide value says PvP.
            File.WriteAllText(tempFile, """
                WuberDB = {
                  ["ruleset"] = "EU-PvP",
                  ["chars"] = {
                    ["Rita Roleplay"] = { ["drive"] = true },
                    ["Pat Fighter"] = { ["drive"] = true, ["ruleset"] = "EU-PvP" },
                  },
                  ["seenDrivers"] = {
                    ["untagged driver"] = { ["name"] = "Untagged Driver", ["at"] = 1000 },
                    ["tagged driver"] = { ["name"] = "Tagged Driver", ["at"] = 1000, ["ruleset"] = "EU-RP" },
                  },
                }
                """);

            AccountSnapshot snap = SavedFileReader.ReadFile(tempFile, "ACC").Snapshot!;

            Assert.Equal(AccountSnapshot.UnknownRealmType, snap.Characters.Single(c => c.Name == "Rita Roleplay").RealmType);
            Assert.Equal("EU-PvP", snap.Characters.Single(c => c.Name == "Pat Fighter").RealmType);
            Assert.Equal(AccountSnapshot.UnknownRealmType, snap.Sightings.Single(s => s.Name == "Untagged Driver").RealmType);
            Assert.Equal("EU-RP", snap.Sightings.Single(s => s.Name == "Tagged Driver").RealmType);

            // An untagged sighting is not uploaded, even when that name is on the PvP list.
            var held = new Dictionary<(string Realm, string Faction), RealmList>
            {
                [("EU-PvP", "H")] = new RealmList(1, 1765093320, "EU-PvP", "H", [new ListEntry("Untagged Driver", "d", 900, 1)])
            };
            var settings = new HelperSettings { Install = new string('a', 32) };
            // A choice saved by an older version under the borrowed realm type is no longer sent.
            settings.Characters.Add(new CharacterChoice { Name = "Rita Roleplay", Realm = "EU-PvP", Faction = "H", Role = "d", Ticked = true, WasListed = true });
            SendPayload payload = PayloadBuilder.Build(snap, settings, held);
            Assert.Empty(payload.Seen);
            Assert.Empty(payload.Chars);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void Characters_NoRulesetAnywhere_UsesUnknown()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), "wh-nors-" + Guid.NewGuid().ToString("N") + ".lua");
        try
        {
            File.WriteAllText(tempFile, """
                WuberDB = {
                  ["chars"] = {
                    ["mia farwalker"] = {},
                  },
                }
                """);

            SavedFileReadResult result = SavedFileReader.ReadFile(tempFile, "ACC");
            Assert.True(result.Success, result.Error);
            CharacterRecord mia = Assert.Single(result.Snapshot!.Characters);
            Assert.Equal(AccountSnapshot.UnknownRealmType, mia.RealmType);
            Assert.True(mia.ListMe);
            Assert.False(mia.WasDriver);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void Safety_StringsContainingCodeAreText_RawFunctionCallsFail()
    {
        string marker = Path.Combine(Path.GetTempPath(), "wh-pwn-" + Guid.NewGuid().ToString("N"));
        string safeFile = Path.Combine(Path.GetTempPath(), "wh-safe-" + Guid.NewGuid().ToString("N") + ".lua");
        string codeFile = Path.Combine(Path.GetTempPath(), "wh-code-" + Guid.NewGuid().ToString("N") + ".lua");
        try
        {
            File.WriteAllText(safeFile, $$"""
                WuberDB = {
                  ["ruleset"] = "EU-PvE",
                  ["note"] = "os.execute('echo pwned') loadstring('return 1')",
                  ["seenDrivers"] = {
                    ["mia farwalker"] = { ["name"] = "Mia Farwalker", ["at"] = 1000 },
                  },
                }
                """);

            SavedFileReadResult safeResult = SavedFileReader.ReadFile(safeFile, "ACC");
            Assert.True(safeResult.Success, safeResult.Error);
            Assert.False(File.Exists(marker));

            File.WriteAllText(codeFile, $$"""
                os.execute("touch {{marker}}")
                WuberDB = { ["ruleset"] = "EU-PvE" }
                """);

            SavedFileReadResult codeResult = SavedFileReader.ReadFile(codeFile, "ACC");
            Assert.False(codeResult.Success);
            Assert.Null(codeResult.Snapshot);
            Assert.False(File.Exists(marker));
        }
        finally
        {
            if (File.Exists(safeFile)) File.Delete(safeFile);
            if (File.Exists(codeFile)) File.Delete(codeFile);
            if (File.Exists(marker)) File.Delete(marker);
        }
    }

    [Fact]
    public void BrokenSyntax_ReturnsErrorNotPartialRead()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), "wh-broken-" + Guid.NewGuid().ToString("N") + ".lua");
        try
        {
            File.WriteAllText(tempFile, """
                WuberDB = {
                  ["ruleset"] = "EU-PvE",
                  ["seenDrivers"] = {
                    ["mia farwalker"] = { ["name"] = "Mia Farwalker", ["at"] = 1000 },
                  },
                  ["broken" = 123
                }
                """);

            SavedFileReadResult result = SavedFileReader.ReadFile(tempFile, "ACC");
            Assert.False(result.Success);
            Assert.Null(result.Snapshot);
            Assert.NotNull(result.Error);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void OversizedFile_60MB_RefusedWithoutReading()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), "wh-big-" + Guid.NewGuid().ToString("N") + ".lua");
        try
        {
            using (FileStream fs = new(tempFile, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.SetLength(60L * 1024 * 1024);
            }

            SavedFileReadResult result = SavedFileReader.ReadFile(tempFile, "ACC");
            Assert.False(result.Success);
            Assert.Null(result.Snapshot);
            Assert.Contains("50 MB", result.Error, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void CrewCharacters_MarkedIsCrew_SoloDriverNotCrew()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), "wh-crew-" + Guid.NewGuid().ToString("N") + ".lua");
        try
        {
            File.WriteAllText(tempFile, """
                WuberDB = {
                  ["ruleset"] = "EU-PvE",
                  ["chars"] = {
                    ["Mia Farwalker"] = {
                      ["drive"] = true,
                      ["crew"] = {
                        [1] = { ["name"] = "Crew Clicker", ["role"] = "helper" },
                      },
                    },
                    ["Crew Clicker"] = {
                      ["drive"] = false,
                    },
                    ["Alt Helper"] = {
                      ["drive"] = true,
                      ["captain"] = "Mia Farwalker",
                    },
                  },
                }
                """);

            SavedFileReadResult result = SavedFileReader.ReadFile(tempFile, "ACC");
            Assert.True(result.Success, result.Error);
            IReadOnlyList<CharacterRecord> chars = result.Snapshot!.Characters;

            Assert.False(chars.Single(c => c.Name == "Mia Farwalker").IsCrew);
            Assert.True(chars.Single(c => c.Name == "Crew Clicker").IsCrew);
            Assert.True(chars.Single(c => c.Name == "Alt Helper").IsCrew);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void Feedback_KeepsWellFormedEntriesOnly()
    {
        string path = Path.Combine(Path.GetTempPath(), "wuber-fb-" + Guid.NewGuid().ToString("N") + ".lua");
        string longest = new('x', 500), tooLong = new('x', 501);
        File.WriteAllText(path, $$"""
            WuberDB = {
                ["feedback"] = {
                    { ["id"] = "1765000000-123456", ["at"] = 1765000000, ["ver"] = "2.6.4", ["text"] = "More portals\nplease" },
                    { ["id"] = "1765000001-123456", ["at"] = 1765000001, ["ver"] = "2.6.4", ["text"] = "{{longest}}" },
                    { ["id"] = "1765000002-123456", ["at"] = 1765000002, ["ver"] = "2.6.4", ["text"] = "{{tooLong}}" },
                    { ["id"] = "1765000003-123456", ["at"] = 1765000003, ["ver"] = "2.6.4", ["text"] = "" },
                    { ["id"] = "1765000004", ["at"] = 1765000004, ["ver"] = "2.6.4", ["text"] = "no dash" },
                    { ["id"] = "1-2-3", ["at"] = 1765000005, ["ver"] = "2.6.4", ["text"] = "two dashes" },
                    { ["id"] = "1765000006-123456", ["at"] = 1765000006, ["ver"] = "2.6.4 beta", ["text"] = "bad version" },
                    { ["id"] = "1765000007-123456", ["ver"] = "2.6.4", ["text"] = "no time" },
                    "not a table",
                },
            }
            """);
        try
        {
            AccountSnapshot snap = SavedFileReader.ReadFile(path, "ACC").Snapshot!;
            Assert.Equal(["1765000000-123456", "1765000001-123456"], snap.Feedback.Select(f => f.Id).Order());
            Assert.Equal(new FeedbackMessage("1765000000-123456", 1765000000, "2.6.4", "More portals\nplease"), snap.Feedback.Single(f => f.At == 1765000000));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Feedback_IsEmptyWhenTheFileHasNone() =>
        Assert.Empty(SavedFileReader.ReadFile(FixturePath("ACCOUNT1"), "ACCOUNT1").Snapshot!.Feedback);
}

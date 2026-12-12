using Xunit;

namespace WuberHelper.Core.Tests;

/// <summary>
/// First-time setup on a PC with more than one account folder (two subscriptions on one Battle.net login, plus a
/// named one), characters on both sides and on realm types of each region. All names here are made up.
/// </summary>
public sealed class SetupDiscoveryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wh-setup-" + Guid.NewGuid().ToString("N"));
    private string Client => Path.Combine(_root, "World of Warcraft", "_forever_");

    public SetupDiscoveryTests()
    {
        string addon = Path.Combine(Client, "Interface", "AddOns", "Wuber");
        Directory.CreateDirectory(addon);
        File.WriteAllText(Path.Combine(addon, "Wuber.toc"), "## Interface: 16001\n## Title: Wuber\n## Version: 2.6.4\n");
        // Account 1: a named realm (EU), and a character the game named no realm for.
        WriteSaved("12345#1", """
            WuberDB = {
            	["ruleset"] = "EU-PvE",
            	["chars"] = {
            		["ivo brightwater"] = { ["ruleset"] = "EU-PvE", ["drive"] = true, ["starter"] = true },
            		["lena duskmoor"] = { ["starter"] = true },
            	},
            }
            """);
        // Account 2: US realm types, one with no realm named (build 71037 names none), a number the game wrote as -nan(ind).
        WriteSaved("12345#2", """
            WuberDB = {
            	["chars"] = {
            		["oren ashfield"] = { ["ruleset"] = "US-PvP", ["starter"] = true, ["drive"] = true },
            		["tamsin reedhollow"] = { ["starter"] = true },
            		["kael ironbrook"] = { ["ruleset"] = "US-HC", ["starter"] = true },
            	},
            	["totals"] = { ["avgWait"] = -nan(ind), ["best"] = 1.#INF, ["worst"] = -1.#IND },
            }
            """);
        // A named account folder (older accounts): RP and an RP-PvP realm the list does not carry.
        WriteSaved("MYACCOUNT", """
            WuberDB = {
            	["chars"] = {
            		["mara stillwind"] = { ["ruleset"] = "EU-RP", ["starter"] = true },
            		["pell rowan"] = { ["ruleset"] = "US-RPPvP", ["starter"] = true },
            	},
            }
            """);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private void WriteSaved(string account, string lua)
    {
        string sv = Path.Combine(Client, "WTF", "Account", account, "SavedVariables");
        Directory.CreateDirectory(sv);
        File.WriteAllText(Path.Combine(sv, "Wuber.lua"), lua);
    }

    private GameInstallInfo Find(Func<string, string?>? identity = null) =>
        GameFolders.Find(Path.Combine(_root, "World of Warcraft"), () => null, Path.Combine(_root, "none"), identity);

    private static List<AccountSnapshot> ReadAll(GameInstallInfo g) =>
        g.SavedFiles.Select(p => SavedFileReader.ReadFile(p)).Where(r => r.Success).Select(r => r.Snapshot!).ToList();

    private static readonly string[] AllNames =
        ["Ivo Brightwater", "Lena Duskmoor", "Oren Ashfield", "Tamsin Reedhollow", "Kael Ironbrook", "Mara Stillwind", "Pell Rowan"];

    [Fact]
    public void EveryAccountFolder_IsFound_AndEveryCharacterIsRead()
    {
        GameInstallInfo g = Find();
        Assert.True(g.Found);
        Assert.Equal(3, g.SavedFiles.Count);
        List<string> names = CharacterMerge.Merge(ReadAll(g)).Select(c => c.Name).ToList();
        Assert.Equal(AllNames.OrderBy(n => n), names.Select(n => System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(n)).OrderBy(n => n));
    }

    [Fact]
    public void DriveThatGivesEveryFileTheSameNumber_StillReadsEveryAccountFolder()
    {
        // Network shares, cloud folders and some USB drives give every file the same identity (often all zeros).
        GameInstallInfo g = Find(_ => "00000000-0000000000000000");
        Assert.Equal(3, g.SavedFiles.Count);
        Assert.Equal(7, CharacterMerge.Merge(ReadAll(g)).Count);
    }

    [Fact]
    public void NumberWrittenAsWindowsNan_DoesNotMakeTheAccountUnreadable()
    {
        string path = Path.Combine(Client, "WTF", "Account", "12345#2", "SavedVariables", "Wuber.lua");
        SavedFileReadResult r = SavedFileReader.ReadFile(path);
        Assert.True(r.Success, r.Error);
        Assert.Equal(3, r.Snapshot!.Characters.Count);
    }

    [Fact]
    public void RealmType_IsTheCharactersOwn_UnknownWhenTheGameNamedNone()
    {
        Dictionary<string, string> realm = CharacterMerge.Merge(ReadAll(Find())).ToDictionary(c => c.Name, c => c.RealmType, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("EU-PvE", realm["ivo brightwater"]);
        Assert.Equal(AccountSnapshot.UnknownRealmType, realm["lena duskmoor"]);
        Assert.Equal("US-PvP", realm["oren ashfield"]);
        Assert.Equal(AccountSnapshot.UnknownRealmType, realm["tamsin reedhollow"]);
        Assert.Equal("US-HC", realm["kael ironbrook"]);
        Assert.Equal("EU-RP", realm["mara stillwind"]);
        Assert.Equal("US-RPPvP", realm["pell rowan"]);
    }

    [Fact]
    public void RealmTypeAndSidePickedByThePlayer_ForACharacterTheGameNamedNoRealmFor_IsSent()
    {
        var settings = new HelperSettings { Install = new string('a', 32) };
        settings.Characters.Add(new CharacterChoice { Name = "Tamsin Reedhollow", Realm = "US-PvP", RealmPicked = true, Faction = "A", Role = "r", Ticked = true });
        SendPayload p = PayloadBuilder.Build(ReadAll(Find()), settings, new Dictionary<(string Realm, string Faction), RealmList>());
        PayloadChar sent = Assert.Single(p.Chars);
        Assert.Equal(("Tamsin Reedhollow", "US-PvP", "A", "r"), (sent.Name, sent.Realm, sent.Faction, sent.Role));
    }

    [Fact]
    public void RealmTypeCopiedByAnOlderVersion_NotPickedByThePlayer_IsNotSent()
    {
        var settings = new HelperSettings { Install = new string('a', 32) };
        settings.Characters.Add(new CharacterChoice { Name = "Tamsin Reedhollow", Realm = "EU-PvE", Faction = "A", Role = "r", Ticked = true });
        SendPayload p = PayloadBuilder.Build(ReadAll(Find()), settings, new Dictionary<(string Realm, string Faction), RealmList>());
        Assert.Empty(p.Chars);
    }

    [Fact]
    public void ListMeOffInTheGame_StillTakesOffACharacterWhoseRealmTypeThePlayerPicked()
    {
        WriteSaved("12345#2", """
            WuberDB = { ["chars"] = { ["tamsin reedhollow"] = { ["starter"] = false } } }
            """);
        var settings = new HelperSettings { Install = new string('a', 32) };
        settings.Characters.Add(new CharacterChoice { Name = "Tamsin Reedhollow", Realm = "US-PvP", RealmPicked = true, Faction = "A", Role = "r", Ticked = true, WasListed = true });
        SendPayload p = PayloadBuilder.Build(ReadAll(Find()), settings, new Dictionary<(string Realm, string Faction), RealmList>());
        Assert.Empty(p.Chars);
        PayloadOff off = Assert.Single(p.Off);
        Assert.Equal(("US-PvP", "A"), (off.Realm, off.Faction));
    }
}

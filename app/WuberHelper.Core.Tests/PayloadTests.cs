using System.Text;
using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Core.Tests;

public sealed class PayloadTests
{
    private static string FixturePath(params string[] parts) =>
        Path.Combine(new[] { AppContext.BaseDirectory, "Fixtures" }.Concat(parts).ToArray());

    [Fact]
    public void BuildFromFixtures_MatchesExpectedJsonAndExcludesSecrets()
    {
        var acc1 = SavedFileReader.ReadFile(FixturePath("wtf-root", "Account", "ACCOUNT1", "SavedVariables", "Wuber.lua")).Snapshot!;
        var acc2 = SavedFileReader.ReadFile(FixturePath("wtf-root", "Account", "ACCOUNT2", "SavedVariables", "Wuber.lua")).Snapshot!;
        var charSnap = new AccountSnapshot(
            "ACCOUNT1",
            "EU-PvE",
            [
                new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: true, WasDriver: true),
                new CharacterRecord("Dan Oakhollow", "EU-PvE", ListMe: false, WasDriver: false),
                new CharacterRecord("Una Unticked", "EU-PvE", ListMe: true, WasDriver: false)
            ],
            []);

        var settings = new HelperSettings
        {
            Install = "0123456789abcdef0123456789abcdef",
            Characters =
            [
                new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true },
                new CharacterChoice { Name = "Dan Oakhollow", Realm = "EU-PvE", Faction = "H", Role = "r", Ticked = true },
                new CharacterChoice { Name = "Una Unticked", Realm = "EU-PvE", Faction = "H", Role = "r", Ticked = false }
            ]
        };

        var held = new Dictionary<(string Realm, string Faction), RealmList>
        {
            [("EU-PvE", "H")] = new RealmList(1, 1765093320, "EU-PvE", "H",
            [
                new ListEntry("Mia Farwalker", "d", 1765091400, 3),
                new ListEntry("Dan Driver", "d", 1763390000, 0),
                new ListEntry("Bob Stone", "d", 1763405000, 0),
                new ListEntry("Shy Lock", "d", 1763410000, 0)
            ])
        };

        SendPayload payload = PayloadBuilder.Build([acc1, acc2, charSnap], settings, held);
        string json = PayloadBuilder.Serialize(payload);
        string expected = File.ReadAllText(FixturePath("expected-send.json"), Encoding.UTF8).Trim();

        Assert.Equal(expected, json);

        foreach (string forbidden in new[]
        {
            "ACCOUNT1", "ACCOUNT2", "SavedVariables", "Wuber.lua",
            "directory", "Undercity", "Old Timer", "Pvp Lock", "Anita Lift",
            "Shy Lock", "Nowhere Man", "Evil", "Una Unticked"
        })
        {
            Assert.DoesNotContain(forbidden, json, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Build_CharacterTickAndListMeBranches()
    {
        var snap = new AccountSnapshot("ACC", "EU-PvE",
        [
            new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: true, WasDriver: true),
            new CharacterRecord("Dan Oakhollow", "EU-PvE", ListMe: false, WasDriver: false),
            new CharacterRecord("Una Unticked", "EU-PvE", ListMe: true, WasDriver: false),
            new CharacterRecord("Off Former", "EU-PvE", ListMe: true, WasDriver: false)
        ], []);

        var settings = new HelperSettings
        {
            Install = "0123456789abcdef0123456789abcdef",
            Characters =
            [
                new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true },
                new CharacterChoice { Name = "Dan Oakhollow", Realm = "EU-PvE", Faction = "H", Role = "r", Ticked = true },
                new CharacterChoice { Name = "Una Unticked", Realm = "EU-PvE", Faction = "H", Role = "r", Ticked = false, WasListed = false },
                new CharacterChoice { Name = "Off Former", Realm = "EU-PvE", Faction = "H", Role = "c", Ticked = false, WasListed = true }
            ]
        };

        SendPayload payload = PayloadBuilder.Build(snap, settings, new Dictionary<(string, string), RealmList>());

        Assert.Single(payload.Chars);
        Assert.Equal("Mia Farwalker", payload.Chars[0].Name);
        Assert.Equal(2, payload.Off.Count);
        Assert.Contains(payload.Off, o => o.Name == "Dan Oakhollow");
        Assert.Contains(payload.Off, o => o.Name == "Off Former");
        Assert.DoesNotContain(payload.Chars, c => c.Name == "Una Unticked");
        Assert.DoesNotContain(payload.Off, o => o.Name == "Una Unticked");
    }

    [Fact]
    public void Build_SightingsFilterByHeldListAndUnlisted()
    {
        var snap = new AccountSnapshot("ACC", "EU-PvE", [],
        [
            new DriverSighting("Listed Driver", 1763400000, "EU-PvE", Unlisted: false),
            new DriverSighting("Unlisted Driver", 1763400100, "EU-PvE", Unlisted: true),
            new DriverSighting("Stranger Name", 1763400200, "EU-PvE", Unlisted: false)
        ]);

        var held = new Dictionary<(string Realm, string Faction), RealmList>
        {
            [("EU-PvE", "A")] = new RealmList(1, 1765093320, "EU-PvE", "A",
            [
                new ListEntry("Listed Driver", "d", 1763300000, 2),
                new ListEntry("Unlisted Driver", "d", 1763300000, 1)
            ])
        };

        SendPayload payload = PayloadBuilder.Build(snap, new HelperSettings { Install = "0123456789abcdef0123456789abcdef" }, held);

        Assert.Single(payload.Seen);
        Assert.Equal("Listed Driver", payload.Seen[0].Name);
        Assert.Equal("A", payload.Seen[0].Faction);
        Assert.Equal(0, payload.Seen[0].Place);
    }
}

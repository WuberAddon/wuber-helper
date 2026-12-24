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

    [Fact]
    public void FitAndSerialize_CapsAt16KB_OffFirstThenCharsThenSeen()
    {
        var off = Enumerable.Range(0, 300)
            .Select(i => new PayloadOff($"Off Longnameplaceholder{Suffix(i)}", "EU-PvE", "H"))
            .ToList();
        var chars = Enumerable.Range(0, 50)
            .Select(i => new PayloadChar($"Char {Suffix(i)}", "EU-PvE", "H", "d"))
            .ToList();
        var seen = Enumerable.Range(0, 200)
            .Select(i => new PayloadSeen($"Seen {Suffix(i)}", "EU-PvE", "H", 1763400000 + i, 0))
            .ToList();

        var big = new SendPayload(1, "0123456789abcdef0123456789abcdef", chars, off, seen);
        (SendPayload fitted, string json) = PayloadBuilder.FitAndSerialize(big);

        Assert.True(Encoding.UTF8.GetByteCount(json) <= PayloadBuilder.MaxPayloadBytes);
        Assert.True(fitted.Off.Count > 0 && fitted.Off.Count < 300);
        Assert.Empty(fitted.Chars);
        Assert.Empty(fitted.Seen);

        var smallOff = Enumerable.Range(0, 5)
            .Select(i => new PayloadOff($"Off {Suffix(i)}", "EU-PvE", "H"))
            .ToList();
        var small = new SendPayload(1, "0123456789abcdef0123456789abcdef", chars, smallOff, seen);
        (SendPayload fittedSmall, string jsonSmall) = PayloadBuilder.FitAndSerialize(small);

        Assert.True(Encoding.UTF8.GetByteCount(jsonSmall) <= PayloadBuilder.MaxPayloadBytes);
        Assert.Equal(5, fittedSmall.Off.Count);
        Assert.Equal(50, fittedSmall.Chars.Count);
        Assert.True(fittedSmall.Seen.Count > 0 && fittedSmall.Seen.Count < 200);
    }

    [Fact]
    public void Build_SkipsAmbiguousSightingOnBothFactionsAndUnknownRealmType()
    {
        var snap = new AccountSnapshot("ACC", "EU-PvE", [],
        [
            new DriverSighting("Both Factions", 1763400000, "EU-PvE", Unlisted: false),
            new DriverSighting("One Faction", 1763400100, "EU-PvE", Unlisted: false),
            new DriverSighting("Unknown Realm", 1763400200, "EU-Seasonal", Unlisted: false)
        ]);

        var held = new Dictionary<(string Realm, string Faction), RealmList>
        {
            [("EU-PvE", "H")] = new RealmList(1, 1765093320, "EU-PvE", "H",
            [
                new ListEntry("Both Factions", "d", 1763300000, 1),
                new ListEntry("One Faction", "d", 1763300000, 2)
            ]),
            [("EU-PvE", "A")] = new RealmList(1, 1765093320, "EU-PvE", "A",
            [
                new ListEntry("Both Factions", "d", 1763300000, 1)
            ])
        };

        SendPayload payload = PayloadBuilder.Build(snap, new HelperSettings { Install = "0123456789abcdef0123456789abcdef" }, held);

        Assert.Single(payload.Seen);
        Assert.Equal("One Faction", payload.Seen[0].Name);
        Assert.Equal("H", payload.Seen[0].Faction);
    }

    [Fact]
    public void Build_ListMeOffInAnySnapshot_ExcludesFromCharsAndAddsToOff()
    {
        var snap1 = new AccountSnapshot("ACC1", "EU-PvE",
        [
            new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: true, WasDriver: true)
        ], []);
        var snap2 = new AccountSnapshot("ACC2", "EU-PvE",
        [
            new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: false, WasDriver: true)
        ], []);
        var settings = new HelperSettings
        {
            Install = "0123456789abcdef0123456789abcdef",
            Characters =
            [
                new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true }
            ]
        };

        SendPayload payload = PayloadBuilder.Build([snap1, snap2], settings, new Dictionary<(string, string), RealmList>());

        Assert.Empty(payload.Chars);
        Assert.Single(payload.Off);
        Assert.Equal("Mia Farwalker", payload.Off[0].Name);
    }

    [Fact]
    public void Build_MissingSnapshot_NeverAddsToChars_OnlyAddsPendingOffOrUntickedWasListed()
    {
        var settings = new HelperSettings
        {
            Install = "0123456789abcdef0123456789abcdef",
            Characters =
            [
                new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = false },
                new CharacterChoice { Name = "Dan Oakhollow", Realm = "EU-PvE", Faction = "H", Role = "r", Ticked = false, WasListed = true },
                new CharacterChoice { Name = "Una Pending", Realm = "EU-PvE", Faction = "H", Role = "r", Ticked = false, WasListed = false, PendingOff = true }
            ]
        };

        SendPayload payload = PayloadBuilder.Build(Array.Empty<AccountSnapshot>(), settings, new Dictionary<(string, string), RealmList>());

        Assert.Empty(payload.Chars);
        Assert.Equal(2, payload.Off.Count);
        Assert.Contains(payload.Off, o => o.Name == "Dan Oakhollow");
        Assert.Contains(payload.Off, o => o.Name == "Una Pending");
    }

    [Fact]
    public void Build_InvalidNameWithPendingOff_ClearsPendingOff()
    {
        var bad = new CharacterChoice { Name = "SingleWord", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = false, PendingOff = true };
        var settings = new HelperSettings
        {
            Install = "0123456789abcdef0123456789abcdef",
            Characters = [bad]
        };

        SendPayload payload = PayloadBuilder.Build(Array.Empty<AccountSnapshot>(), settings, new Dictionary<(string, string), RealmList>());

        Assert.Empty(payload.Off);
        Assert.False(bad.PendingOff);
    }

    [Fact]
    public void Build_UntickedWithSentUnconfirmed_AddsToOff()
    {
        var ch = new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = false, WasListed = false, SentUnconfirmed = true };
        var settings = new HelperSettings
        {
            Install = "0123456789abcdef0123456789abcdef",
            Characters = [ch]
        };
        var snap = new AccountSnapshot("ACC1", "EU-PvE", [new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: true, WasDriver: true)], []);

        SendPayload withSnap = PayloadBuilder.Build([snap], settings, new Dictionary<(string, string), RealmList>());
        Assert.Single(withSnap.Off);
        Assert.Equal("Mia Farwalker", withSnap.Off[0].Name);

        SendPayload withoutSnap = PayloadBuilder.Build(Array.Empty<AccountSnapshot>(), settings, new Dictionary<(string, string), RealmList>());
        Assert.Single(withoutSnap.Off);
        Assert.Equal("Mia Farwalker", withoutSnap.Off[0].Name);
    }

    private static string Suffix(int i)
    {
        Span<char> buf = stackalloc char[4];
        for (int p = 3; p >= 0; p--)
        {
            buf[p] = (char)('a' + (i % 26));
            i /= 26;
        }
        return new string(buf);
    }

    [Fact]
    public void Feedback_SerializesExactlySixFields()
    {
        string json = PayloadBuilder.SerializeFeedback(new FeedbackPayload(1, "0123456789abcdef0123456789abcdef", "1765000000-123456", 1765000000, "2.6.4", "More portals"));
        Assert.Equal("""{"v":1,"install":"0123456789abcdef0123456789abcdef","id":"1765000000-123456","at":1765000000,"ver":"2.6.4","text":"More portals"}""", json);
    }
}

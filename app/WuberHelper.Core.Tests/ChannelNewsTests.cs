using System.Text;
using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Core.Tests;

/// <summary>Helper 1.1.3: which Wuber channel names work, per world; and fewer asks of the list service.</summary>
public class ChannelNewsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
    private static long Ago(int hours) => Now.AddHours(-hours).ToUnixTimeSeconds();

    private static HelperSettings Listed(bool ticked = true) => new()
    {
        Install = new string('a', 32),
        Characters = [new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = ticked }]
    };

    private static AccountSnapshot Read(string lua)
    {
        string path = Path.Combine(Path.GetTempPath(), "wh-chan-" + Guid.NewGuid().ToString("N") + ".lua");
        File.WriteAllText(path, lua, Encoding.UTF8);
        SavedFileReadResult res = SavedFileReader.ReadFile(path, "acc");
        Assert.True(res.Success, res.Error);
        return res.Snapshot!;
    }

    private static string Saved(long liveAt) => $$"""
        WuberDB = {
          ["chars"] = { ["Mia Farwalker"] = { ["ruleset"] = "EU-PvE", ["faction"] = "H" } },
          ["chanCycle"] = { ["worlds"] = {
            ["EU-PvE|H"] = { ["live"] = "WuberRideH", ["liveAt"] = {{liveAt}}, ["dead"] = { ["wubernet"] = 0, ["wuberlifth"] = 50, ["mia farwalker"] = 60 }, ["kills"] = { 50 } },
            ["US-PvP|A"] = { ["dead"] = { ["wubernet"] = 10 } },
            ["?|X"] = { ["dead"] = { ["wubernet"] = 10 } },
            ["EU-PvP|H"] = "junk",
          } },
        }
        """;

    private static AccountSnapshot Snapshot(long liveAt, DateTimeOffset written) => Read(Saved(liveAt)) with { WrittenAtUtc = written.UtcDateTime };

    [Fact]
    public void Reader_TakesTheWorldsWuberSaved()
    {
        AccountSnapshot snap = Read(Saved(Ago(1)));
        Assert.Equal(["EU-PvE|H", "US-PvP|A"], snap.Channels.Select(w => $"{w.Realm}|{w.Faction}").Order());
        ChannelWorld eu = snap.Channels.Single(w => w.Realm == "EU-PvE");
        Assert.Equal("WuberRideH", eu.Live);
        Assert.Equal(["wuberlifth", "wubernet"], eu.Dead.Select(d => d.Name));
    }

    [Theory]
    [InlineData("WuberDB = { }")]
    [InlineData("WuberDB = { [\"chanCycle\"] = 5 }")]
    // The first shape of the channel walk had one list for the whole account: no world to put it in.
    [InlineData("WuberDB = { [\"chanCycle\"] = { [\"dead\"] = { [\"wubernet\"] = 0 }, [\"kills\"] = { } } }")]
    public void Reader_WithoutWorldsHasNothing(string lua) => Assert.Empty(Read(lua).Channels);

    [Fact]
    public void Send_CarriesNamesAndStatesForListedWorldsOnly()
    {
        SendPayload payload = PayloadBuilder.Build([Snapshot(Ago(1), Now.AddHours(-1))], Listed(), new Dictionary<(string, string), RealmList>(), Now);
        PayloadChannel one = Assert.Single(payload.Channels!);
        Assert.Equal(("EU-PvE", "H", "WuberRideH"), (one.Realm, one.Faction, one.Live));
        Assert.Equal(["wuberlifth", "wubernet"], one.Dead);
        string json = PayloadBuilder.Serialize(payload);
        Assert.Contains("\"channels\":[{\"realm\":\"EU-PvE\",\"faction\":\"H\",\"live\":\"WuberRideH\",\"dead\":[\"wuberlifth\",\"wubernet\"]}]", json);
    }

    [Theory]
    [InlineData(false, 1)] // not listed
    [InlineData(true, 7)]  // the saved file is too old to say anything about now
    public void Send_HasNoChannelsKeyOtherwise(bool ticked, int writtenHoursAgo)
    {
        SendPayload payload = PayloadBuilder.Build([Snapshot(Ago(8), Now.AddHours(-writtenHoursAgo))], Listed(ticked), new Dictionary<(string, string), RealmList>(), Now);
        Assert.DoesNotContain("channels", PayloadBuilder.Serialize(payload));
    }

    [Fact]
    public void Send_LeavesOutALiveNameNotSeenForADay_AndJoinsTwoAccounts()
    {
        AccountSnapshot old = Snapshot(Ago(30), Now);
        Assert.Null(Assert.Single(PayloadBuilder.Build([old], Listed(), new Dictionary<(string, string), RealmList>(), Now).Channels!).Live);
        AccountSnapshot other = old with { Channels = [new ChannelWorld("EU-PvE", "H", "WuberLifth", Ago(2), [new DeadChannel("wuberroadh", 99)])] };
        PayloadChannel both = Assert.Single(PayloadBuilder.Build([old, other], Listed(), new Dictionary<(string, string), RealmList>(), Now).Channels!);
        Assert.Equal("WuberLifth", both.Live);
        // The name one account saw live is not also sent as dead.
        Assert.Equal(["wuberroadh", "wubernet"], both.Dead);
    }

    private const string Plain = """{"v":1,"made":1765600000,"realm":"EU-PvE","faction":"H","names":[["Mia Farwalker","d",1765599000,3]]}""";
    private static string With(string channels) => Plain[..^1] + ",\"channels\":" + channels + "}";

    [Fact]
    public void Parse_ReadsChannelNamesOnly()
    {
        RealmList list = ListClient.ParseAndValidateList(With("""{"live":"WuberRideH","dead":["wubernet","Trade","x\"] = 1"],"made":1765599500}"""), "EU-PvE", "H")!;
        Assert.Equal("WuberRideH", list.Channels!.Live);
        Assert.Equal(["wubernet"], list.Channels.Dead);
        Assert.Equal(1765599500, list.Channels.Made);
    }

    [Theory]
    [InlineData("5")]
    [InlineData("{}")]
    [InlineData("""{"live":"Trade","dead":[],"made":5}""")]
    [InlineData("""{"live":"WuberNet"}""")]
    public void Parse_IgnoresAMalformedChannelsKey_AndKeepsTheList(string channels)
    {
        RealmList list = ListClient.ParseAndValidateList(With(channels), "EU-PvE", "H")!;
        Assert.Null(list.Channels);
        Assert.Single(list.Names);
    }

    private static (string Game, string Text) Write(RealmList list)
    {
        string game = Path.Combine(Path.GetTempPath(), "wh-chan-" + Guid.NewGuid().ToString("N"));
        DataFileWriter.Write(game, 11508, new Dictionary<(string, string), RealmList> { [("EU-PvE", "H")] = list }, [("EU-PvE", "H")], checkedUnixSeconds: 1765600100, helperVersion: "1.1.3");
        return (game, File.ReadAllText(Path.Combine(game, "Interface", "AddOns", "WuberHelper", "Data.lua"), Encoding.UTF8));
    }

    [Fact]
    public void Writer_PutsChannelsInANewKey_LeavesTheRestByteForByte_AndReadsItBack()
    {
        RealmList with = ListClient.ParseAndValidateList(With("""{"live":"WuberRideH","dead":["wubernet","wuberlifth"],"made":1765599500}"""), "EU-PvE", "H")!;
        string without = Write(with with { Channels = null }).Text;
        (string game, string text) = Write(with);
        const string block = "  channels = {\n    [\"EU-PvE\"] = { H = { live = \"WuberRideH\", dead = {\"wubernet\", \"wuberlifth\"}, made = 1765599500 } },\n  },\n";
        Assert.DoesNotContain("channels", without);
        Assert.Contains(block, text);
        Assert.Equal(without, text.Replace(block, ""));
        RealmList back = DataFileWriter.Read(game).Lists[("EU-PvE", "H")];
        Assert.Equal(("WuberRideH", 1765599500L), (back.Channels!.Live, back.Channels.Made));
        Assert.Equal(["wubernet", "wuberlifth"], back.Channels.Dead);
        Assert.Single(back.Names);
    }

    [Fact]
    public void Poll_WhilePlaying_AsksAtTheStartAndThenEveryFifteenMinutes()
    {
        var schedule = new PollSchedule(Now);
        HelperSettings settings = Listed();
        schedule.Next(Now, settings, () => false);
        var asked = new List<int>();
        for (int s = 5; s <= 3600; s += 5)
        {
            DateTimeOffset t = Now.AddSeconds(s);
            if (schedule.Next(t, settings, () => true) != PollAction.RefreshLists) continue;
            asked.Add(s);
            schedule.Report(t, ok: true);
        }
        Assert.Equal([5, 905, 1805, 2705], asked);
    }

    [Fact]
    public void Poll_AfterAFailureTriesAgainInAMinute_AndNeverWaitsLongerThanFifteen()
    {
        var schedule = new PollSchedule(Now);
        HelperSettings settings = Listed();
        schedule.Next(Now, settings, () => false);
        var asked = new List<int>();
        for (int s = 5; s <= 4500 && asked.Count < 7; s += 5)
        {
            DateTimeOffset t = Now.AddSeconds(s);
            if (schedule.Next(t, settings, () => true) != PollAction.RefreshLists) continue;
            asked.Add(s);
            schedule.Report(t, ok: false);
        }
        Assert.Equal([60, 120, 240, 480, 900, 900], asked.Zip(asked.Skip(1), (a, b) => b - a));
    }

    [Theory]
    [InlineData("STORE-LISTING.md")]
    [InlineData("DOWNLOAD.md")]
    public void Docs_CarryTheApprovedPrivacyLine_AndTheNewPace(string file)
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "app", file))) dir = dir.Parent;
        string text = File.ReadAllText(Path.Combine(dir!.FullName, "app", file));
        Assert.Contains("The Helper also shares which Wuber chat channels were working for your realm type and faction, so other players join the right one. It sends channel names only, never your characters or chats.", text);
        Assert.DoesNotContain("once a minute", text);
        Assert.Contains("every 15 minutes", text);
    }
}

using System.Net;
using System.Text;
using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Core.Tests;

/// <summary>Helper 1.1.2: the list is fetched as soon as the game starts and now and then while it is closed; usual hours ride beside the v1 list.</summary>
public class FreshListAndHoursTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    private static HelperSettings Listed() => new()
    {
        Install = new string('a', 32),
        Characters = [new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true }]
    };

    [Fact]
    public void Poll_FetchesWithinFiveSecondsOfTheGameStarting()
    {
        var schedule = new PollSchedule(Start);
        HelperSettings settings = Listed();
        for (int s = 0; s <= 100; s++)
            Assert.Equal(PollAction.None, schedule.Next(Start.AddSeconds(s), settings, () => false));
        int? fetchedAt = null;
        for (int s = 101; s <= 106 && fetchedAt is null; s++)
            if (schedule.Next(Start.AddSeconds(s), settings, () => true) == PollAction.RefreshLists) fetchedAt = s;
        Assert.NotNull(fetchedAt);
        Assert.True(fetchedAt <= 106, $"fetched at {fetchedAt}");
    }

    [Fact]
    public void Poll_TheGameStartFetchDoesNotWaitForTheBackoff()
    {
        var schedule = new PollSchedule(Start);
        HelperSettings settings = Listed();
        Assert.Equal(PollAction.None, schedule.Next(Start, settings, () => false));
        for (int i = 0; i < 5; i++) schedule.Report(Start, ok: false);
        Assert.Equal(PollAction.RefreshLists, schedule.Next(Start.AddSeconds(10), settings, () => true));
    }

    [Fact]
    public void Poll_ReadsTheProcessListAtMostEveryFiveSeconds()
    {
        var schedule = new PollSchedule(Start);
        HelperSettings settings = Listed();
        int looks = 0;
        for (int s = 0; s < 60; s++) schedule.Next(Start.AddSeconds(s), settings, () => { looks++; return false; });
        Assert.InRange(looks, 1, 12);
    }

    [Fact]
    public void Poll_WithTheGameClosed_FetchesEveryThreeHours()
    {
        var schedule = new PollSchedule(Start);
        HelperSettings settings = Listed();
        var fetches = new List<double>();
        for (int s = 0; s <= 7 * 3600; s += 5)
        {
            DateTimeOffset now = Start.AddSeconds(s);
            if (schedule.Next(now, settings, () => false) == PollAction.RefreshLists)
            {
                fetches.Add(s / 3600.0);
                schedule.Report(now, ok: true);
            }
        }
        Assert.Equal([3.0, 6.0], fetches);
        Assert.Equal(TimeSpan.FromHours(3), PollSchedule.ClosedInterval);
    }

    private const string HoursJson = """
        {"v":1,"made":1765600000,"realm":"EU-PvE","faction":"H",
         "names":[["Mia Farwalker","d",1765599000,3],["Bob Rider","r",0,0],["Tia Stonepath","d",1765500000,1]],
         "hours":{"Mia Farwalker":"0f0000L","Tia Stonepath":"00ff00","Bob Rider":"ffffff","Nobody Here":"000001","Bad Code":"xyz"}}
        """;

    [Fact]
    public void Parse_ReadsHoursForListedDriversOnly()
    {
        RealmList? list = ListClient.ParseAndValidateList(HoursJson, "EU-PvE", "H");
        Assert.NotNull(list);
        Assert.Equal(3, list!.Names.Count);
        Assert.Equal(new Dictionary<string, string> { ["Mia Farwalker"] = "0f0000L", ["Tia Stonepath"] = "00ff00" }, list.Hours);
    }

    [Fact]
    public void Parse_AListWithoutHoursHasNone()
    {
        RealmList? list = ListClient.ParseAndValidateList("""{"v":1,"made":1,"realm":"EU-PvE","faction":"H","names":[["Mia Farwalker","d",5,3]]}""", "EU-PvE", "H");
        Assert.NotNull(list);
        Assert.True(list!.Hours is null || list.Hours.Count == 0);
    }

    private static string TempGame() => Path.Combine(Path.GetTempPath(), "wh-hours-" + Guid.NewGuid().ToString("N"));

    private static string WriteAndRead(RealmList list)
    {
        string game = TempGame();
        DataFileWriter.Write(game, 11508, new Dictionary<(string, string), RealmList> { [("EU-PvE", "H")] = list }, [("EU-PvE", "H")], checkedUnixSeconds: 1765600100, helperVersion: "1.1.2");
        return File.ReadAllText(Path.Combine(game, "Interface", "AddOns", "WuberHelper", "Data.lua"), Encoding.UTF8);
    }

    [Fact]
    public void Writer_PutsHoursInANewKey_AndLeavesTheV1PartByteForByte()
    {
        RealmList withHours = ListClient.ParseAndValidateList(HoursJson, "EU-PvE", "H")!;
        RealmList without = withHours with { Hours = null };
        string a = WriteAndRead(without);
        string b = WriteAndRead(withHours);
        Assert.DoesNotContain("hours", a);
        string hoursBlock = "  hours = {\n    [\"EU-PvE\"] = { H = { [\"Mia Farwalker\"] = \"0f0000L\", [\"Tia Stonepath\"] = \"00ff00\" } },\n  },\n";
        Assert.Contains(hoursBlock, b);
        Assert.Equal(a, b.Replace(hoursBlock, ""));
        Assert.StartsWith("-- Written by the Wuber Helper. Data only. Safe to delete.\nWuberHelperData = { v = 1, made = 1765600000,", b);
    }

    [Fact]
    public void Read_GetsTheHoursBack_AndTheEntriesAreNotDisturbed()
    {
        RealmList withHours = ListClient.ParseAndValidateList(HoursJson, "EU-PvE", "H")!;
        string game = TempGame();
        DataFileWriter.Write(game, 11508, new Dictionary<(string, string), RealmList> { [("EU-PvE", "H")] = withHours }, [("EU-PvE", "H")]);
        var (lists, _) = DataFileWriter.Read(game);
        RealmList back = lists[("EU-PvE", "H")];
        Assert.Equal(withHours.Names, back.Names);
        Assert.Equal(withHours.Hours, back.Hours);
        Assert.Single(lists);
    }
}

using System.Net;
using System.Text;
using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Core.Tests;

public class FetchTimingTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private const string ListJson = """{"v":1,"made":1765094220,"realm":"EU-PvE","faction":"H","names":[["Mia Farwalker","d",1765091400,3]]}""";

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(answer(request));
    }

    private static HelperSettings Listed() => new()
    {
        Install = new string('a', 32),
        Characters = [new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true }]
    };

    private static HttpResponseMessage Json(string body, string? etag = null)
    {
        var res = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (etag is not null) res.Headers.TryAddWithoutValidation("ETag", etag);
        return res;
    }

    [Fact]
    public void Poll_EveryFifteenMinutesWhileTheGameRuns()
    {
        var schedule = new PollSchedule(Start);
        HelperSettings settings = Listed();
        Assert.Equal(PollAction.None, schedule.Next(Start.AddSeconds(899), settings, () => true));
        Assert.Equal(PollAction.RefreshLists, schedule.Next(Start.AddSeconds(900), settings, () => true));
        Assert.Equal(PollAction.None, schedule.Next(Start.AddSeconds(1799), settings, () => true));
        Assert.Equal(PollAction.RefreshLists, schedule.Next(Start.AddSeconds(1800), settings, () => true));
    }

    [Fact]
    public void Poll_NeverWhileTheGameIsClosed_AndResumesWhenItOpens()
    {
        var schedule = new PollSchedule(Start);
        HelperSettings settings = Listed();
        for (int s = 0; s <= 3600; s++)
            Assert.Equal(PollAction.None, schedule.Next(Start.AddSeconds(s), settings, () => false));
        Assert.Equal(PollAction.RefreshLists, schedule.Next(Start.AddSeconds(3660), settings, () => true));
    }

    [Fact]
    public void Poll_NotWhilePausedOrBeforeAnyCharacter()
    {
        HelperSettings paused = Listed();
        paused.Paused = true;
        Assert.Equal(PollAction.None, new PollSchedule(Start).Next(Start.AddHours(1), paused, () => true));
        Assert.Equal(PollAction.None, new PollSchedule(Start).Next(Start.AddHours(1), new HelperSettings(), () => true));
    }

    [Fact]
    public void Poll_AFailureIsRetriedSooner_DoublingUpToFifteenMinutes_ThenResets()
    {
        var schedule = new PollSchedule(Start);
        HelperSettings settings = Listed();
        DateTimeOffset now = Start;
        foreach (int wait in new[] { 60, 120, 240, 480, 900, 900 })
        {
            schedule.Report(now, ok: false);
            Assert.Equal(PollAction.None, schedule.Next(now.AddSeconds(wait - 1), settings, () => true));
            now = now.AddSeconds(wait);
            Assert.Equal(PollAction.RefreshLists, schedule.Next(now, settings, () => true));
        }
        schedule.Report(now, ok: true);
        Assert.Equal(PollAction.RefreshLists, schedule.Next(now.AddSeconds(900), settings, () => true));
    }

    [Fact]
    public void Poll_RetriesAPendingRemovalEveryFifteenMinutesEvenWithTheGameClosed()
    {
        var schedule = new PollSchedule(Start);
        var settings = new HelperSettings { PendingForget = true };
        Assert.Equal(PollAction.None, schedule.Next(Start.AddMinutes(14), settings, () => false));
        Assert.Equal(PollAction.SyncRemovals, schedule.Next(Start.AddMinutes(15), settings, () => false));
        Assert.Equal(PollAction.None, schedule.Next(Start.AddMinutes(16), settings, () => false));
        Assert.Equal(PollAction.SyncRemovals, schedule.Next(Start.AddMinutes(30), settings, () => false));
    }

    [Theory]
    [InlineData("Wow", true)]
    [InlineData("WowClassic", true)]
    [InlineData("Wow.exe", true)] // under Wine on Linux
    [InlineData("WowUp", false)]
    [InlineData("WowUp.exe", false)]
    [InlineData(@"C:\Program Files (x86)\World of Warcraft\_classic_era_\WowClassicT.exe", true)] // a name too long for Linux to keep
    [InlineData(@"C:\Program Files (x86)\WowUp\WowUp.exe", false)]
    [InlineData("WuberHelper", false)]
    public void GameProcess_MatchesOnlyTheGame(string name, bool expected) => Assert.Equal(expected, GameProcess.IsGameName(name));

    [Fact]
    public async Task Sync_FetchesTheListRightAfterItsOwnSend()
    {
        string temp = Path.Combine(Path.GetTempPath(), "wh-send-fetch-" + Guid.NewGuid().ToString("N"));
        var calls = new List<string>();
        var handler = new Handler(req =>
        {
            // The server table is asked for on its own schedule (ServerTableTests).
            if (req.RequestUri!.AbsolutePath == "/v1/servers") return new HttpResponseMessage(HttpStatusCode.NotFound);
            calls.Add($"{req.Method} {req.RequestUri!.AbsolutePath}");
            return req.Method == HttpMethod.Post ? Json("""{"ok":true}""") : Json(ListJson);
        });
        var engine = new Engine(Listed(), new ListClient(handler), new SendLog(Path.Combine(temp, "sent.log")));

        Assert.True(await engine.SyncAsync([], temp, 16001));

        Assert.Equal(["POST /v1/send", "GET /v1/list/EU-PvE/H.json"], calls);
    }

    [Fact]
    public async Task Refresh_SendsTheETag_AndRewritesAnUnchangedFileAtMostOnceAMinute()
    {
        string temp = Path.Combine(Path.GetTempPath(), "wh-etag-" + Guid.NewGuid().ToString("N"));
        var asked = new List<string>();
        var handler = new Handler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/v1/servers") return new HttpResponseMessage(HttpStatusCode.NotFound);
            string sent = string.Join(",", req.Headers.IfNoneMatch.Select(t => t.ToString()));
            asked.Add(sent);
            return sent == "\"abc\"" ? new HttpResponseMessage(HttpStatusCode.NotModified) : Json(ListJson, "\"abc\"");
        });
        DateTimeOffset now = Start;
        var engine = new Engine(Listed(), new ListClient(handler), new SendLog(Path.Combine(temp, "sent.log")), clock: () => now);
        string data = Path.Combine(temp, "Interface", "AddOns", "WuberHelper", "Data.lua");

        Assert.True(await engine.RefreshAsync(temp, 16001));
        string first = File.ReadAllText(data);
        now = Start.AddSeconds(10);
        Assert.True(await engine.RefreshAsync(temp, 16001));
        Assert.Equal(first, File.ReadAllText(data));
        Assert.Equal(now, engine.LastFetchedAt);
        now = Start.AddSeconds(60);
        Assert.True(await engine.RefreshAsync(temp, 16001));
        Assert.Contains($"checked = {now.ToUnixTimeSeconds()},", File.ReadAllText(data));

        Assert.Equal(["", "\"abc\"", "\"abc\""], asked);
        Assert.Single(engine.HeldLists[("EU-PvE", "H")].Names);
    }
}

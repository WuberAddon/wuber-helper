using System.Net;
using System.Text;
using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Core.Tests;

public sealed class UpdateNoticeTests
{
    private static readonly ServiceEndpoints Endpoints = new(1, "https://example.test", "https://example.test/v1/list/");
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeSeconds(1765000000);

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(string Path, string? Version)> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri!.AbsolutePath, request.Headers.TryGetValues("X-Wuber-Helper", out var v) ? string.Join(",", v) : null));
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string Latest(string version, string url = "https://wuber.io/helper/") =>
        $$"""{"latest":"{{version}}","url":"{{url}}"}""";

    [Fact]
    public async Task EveryServiceRequestCarriesTheVersion()
    {
        var handler = new Handler(_ => Json("""{"ok":true}"""));
        using var client = new ListClient(handler, Endpoints, "1.0.7");

        await client.FetchListResultAsync("EU-PvE", "H");
        await client.SendAsync("""{"v":1}""");
        await client.ForgetAsync(new string('a', 32));
        await client.FetchLatestAsync();

        Assert.Equal(4, handler.Requests.Count);
        Assert.All(handler.Requests, r => Assert.Equal("1.0.7", r.Version));
        Assert.Equal("/v1/helper/latest", handler.Requests[3].Path);
    }

    [Fact]
    public async Task SendToleratesAnUnknownUpdateField()
    {
        var handler = new Handler(_ => Json("""{"ok":true,"update":{"latest":"9.0.0","url":"https://wuber.io/helper/"}}"""));
        using var client = new ListClient(handler, Endpoints, "1.0.7");

        ApiResponse res = await client.SendAsync("""{"v":1}""");

        Assert.True(res.Ok);
        Assert.Empty(res.TakenOff);
    }

    [Theory]
    [InlineData("""{"ok":false}""", HttpStatusCode.NotFound)]
    [InlineData("not json", HttpStatusCode.OK)]
    [InlineData("[]", HttpStatusCode.OK)]
    [InlineData("""{"latest":7,"url":"https://wuber.io/helper/"}""", HttpStatusCode.OK)]
    [InlineData("""{"latest":"soon","url":"https://wuber.io/helper/"}""", HttpStatusCode.OK)]
    [InlineData("""{"latest":"9.0.0","url":"https://example.com/helper/"}""", HttpStatusCode.OK)]
    [InlineData("""{"latest":"9.0.0","url":"http://wuber.io/helper/"}""", HttpStatusCode.OK)]
    [InlineData("""{"latest":"9.0.0"}""", HttpStatusCode.OK)]
    public async Task BadAnswersShowNothing(string body, HttpStatusCode code)
    {
        using var client = new ListClient(new Handler(_ => Json(body, code)), Endpoints, "1.0.7");
        var notice = new UpdateNotice(client, new HelperSettings(), () => { });

        await notice.CheckIfDueAsync(Start);

        Assert.Null(notice.Visible);
        Assert.Null(notice.TakeTrayNotice());
    }

    [Fact]
    public async Task NetworkErrorShowsNothing()
    {
        using var client = new ListClient(new Handler(_ => throw new HttpRequestException("offline")), Endpoints, "1.0.7");
        var notice = new UpdateNotice(client, new HelperSettings(), () => { });

        await notice.CheckIfDueAsync(Start);

        Assert.Null(notice.Visible);
    }

    [Theory]
    [InlineData("1.0.8", true)]
    [InlineData("1.0.10", true)]
    [InlineData("1.0.7", false)]
    [InlineData("1.0.6", false)]
    public async Task ShowsOnlyWhenBehind(string latest, bool shown)
    {
        using var client = new ListClient(new Handler(_ => Json(Latest(latest))), Endpoints, "1.0.7");
        var notice = new UpdateNotice(client, new HelperSettings(), () => { });

        await notice.CheckIfDueAsync(Start);

        Assert.Equal(shown, notice.Visible is not null);
    }

    [Fact]
    public async Task AsksOnStartAndThenOnceEvery24Hours()
    {
        var handler = new Handler(_ => Json(Latest("1.0.8")));
        using var client = new ListClient(handler, Endpoints, "1.0.7");
        var notice = new UpdateNotice(client, new HelperSettings(), () => { });

        Assert.True(await notice.CheckIfDueAsync(Start));
        Assert.False(await notice.CheckIfDueAsync(Start.AddHours(23)));
        Assert.True(await notice.CheckIfDueAsync(Start.AddHours(24)));

        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task PausedAsksNothingUntilResumed()
    {
        var handler = new Handler(_ => Json(Latest("1.0.8")));
        using var client = new ListClient(handler, Endpoints, "1.0.7");
        var settings = new HelperSettings { Paused = true };
        var notice = new UpdateNotice(client, settings, () => { });

        Assert.False(await notice.CheckIfDueAsync(Start));
        settings.Paused = false;
        Assert.True(await notice.CheckIfDueAsync(Start.AddSeconds(1)));

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task TrayNoticeIsGivenOncePerVersionEvenAfterARestart()
    {
        string latest = "1.0.8";
        using var client = new ListClient(new Handler(_ => Json(Latest(latest))), Endpoints, "1.0.7");
        var settings = new HelperSettings();
        int saves = 0;
        var notice = new UpdateNotice(client, settings, () => saves++);

        await notice.CheckIfDueAsync(Start);
        Assert.Equal("1.0.8", notice.TakeTrayNotice()?.Latest);
        Assert.Null(notice.TakeTrayNotice());
        Assert.Equal(1, saves);

        var restarted = new UpdateNotice(client, settings, () => saves++);
        await restarted.CheckIfDueAsync(Start);
        Assert.Null(restarted.TakeTrayNotice());
        Assert.NotNull(restarted.Visible);

        latest = "1.0.9";
        await restarted.CheckIfDueAsync(Start.AddDays(1));
        Assert.Equal("1.0.9", restarted.TakeTrayNotice()?.Latest);
    }

    [Fact]
    public async Task DismissedVersionStaysQuietAndANewerOneShows()
    {
        string latest = "1.0.8";
        using var client = new ListClient(new Handler(_ => Json(Latest(latest))), Endpoints, "1.0.7");
        var settings = new HelperSettings();
        var notice = new UpdateNotice(client, settings, () => { });
        await notice.CheckIfDueAsync(Start);

        notice.Dismiss();

        Assert.Equal("1.0.8", settings.DismissedUpdate);
        Assert.Null(notice.Visible);
        Assert.Null(notice.TakeTrayNotice());

        latest = "1.0.9";
        await notice.CheckIfDueAsync(Start.AddDays(1));
        Assert.Equal("1.0.9", notice.Visible?.Latest);
    }

    [Fact]
    public void DataFileCarriesTheHelperVersionAndStillReads()
    {
        string game = Path.Combine(Path.GetTempPath(), "wuber-version-" + Guid.NewGuid().ToString("N"));
        var lists = new Dictionary<(string, string), RealmList>
        {
            [("EU-PvE", "H")] = new RealmList(1, 1765093320, "EU-PvE", "H", [new ListEntry("Mia Farwalker", "d", 1765091400, 1)])
        };

        DataFileWriter.Write(game, 16001, lists, [("EU-PvE", "H")], checkedUnixSeconds: 1765095000, helperVersion: "1.0.7");

        string text = File.ReadAllText(Path.Combine(game, "Interface", "AddOns", "WuberHelper", "Data.lua"));
        Assert.Contains("WuberHelperData = { v = 1, made = 1765093320, checked = 1765095000, helper = \"1.0.7\",\n", text);
        Assert.Single(DataFileWriter.Read(game).Lists[("EU-PvE", "H")].Names);
    }
}

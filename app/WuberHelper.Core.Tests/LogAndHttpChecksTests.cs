using System.Net;
using System.Text;
using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Core.Tests;

public sealed class LogAndHttpChecksTests
{
    private sealed class StaticHandler(HttpStatusCode code, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(code)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
    }

    [Fact]
    public void SendLog_MasksInstallIdOnWrite()
    {
        string temp = Path.Combine(Path.GetTempPath(), "wuber-sendmask-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string path = Path.Combine(temp, "sent.log");
        string installId = "0123456789abcdef0123456789abcdef";
        try
        {
            var log = new SendLog(path);
            log.Append(DateTimeOffset.UnixEpoch, 200, $$$"""{"v":1,"install":"{{{installId}}}","chars":[],"off":[],"seen":[]}""");

            string rawFile = File.ReadAllText(path);
            Assert.DoesNotContain(installId, rawFile, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"install\":\"<redacted>\"", rawFile, StringComparison.Ordinal);

            string? last = log.ReadLastLine();
            Assert.NotNull(last);
            Assert.DoesNotContain(installId, last, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task FetchLatest_RejectsTrailingNewlineInVersion()
    {
        var endpoints = new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/");
        using var client = new ListClient(
            new StaticHandler(HttpStatusCode.OK, """{"latest":"1.2.3\n","url":"https://wuber.io/helper/"}"""),
            endpoints,
            "1.0.0");

        HelperRelease? release = await client.FetchLatestAsync();
        Assert.Null(release);
    }

    [Theory]
    [InlineData("https://wuber.io:8443/helper/")]
    [InlineData("https://wuber.io/helper/\n")]
    [InlineData("https://wuber.io/helper/\r\n")]
    public void IsAllowedWuberUrl_RejectsCustomPortsAndControlChars(string url)
    {
        Assert.False(HelperSettings.IsAllowedWuberUrl(url));
    }

    [Fact]
    public void IsAllowedWuberUrl_RejectsUserInfo()
    {
        string withUserInfo = "https://" + "acct:pw" + "@" + "wuber.io/helper/";
        Assert.False(HelperSettings.IsAllowedWuberUrl(withUserInfo));
    }

    [Fact]
    public async Task FetchEndpoints_FallsBackOnOversizedBody()
    {
        string pad = new('x', 80 * 1024);
        string big = $$$"""{"v":1,"service":"https://api.wuber.io","lists":"https://cdn.wuber.io/v1/list/","pad":"{{{pad}}}"}""";
        using var client = new HttpClient(new StaticHandler(HttpStatusCode.OK, big));

        ServiceEndpoints endpoints = await HelperSettings.FetchEndpointsAsync(client);
        Assert.Equal(ServiceEndpoints.BuiltIn, endpoints);
    }

    [Fact]
    public async Task ListClient_RejectsOversizedApiAndListResponses()
    {
        var endpoints = new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/");

        string pad80k = new('a', 80 * 1024);
        string bigLatest = $$$"""{"latest":"1.2.3","url":"https://wuber.io/helper/","pad":"{{{pad80k}}}"}""";
        using (var client = new ListClient(new StaticHandler(HttpStatusCode.OK, bigLatest), endpoints))
            Assert.Null(await client.FetchLatestAsync());

        string bigServers = $$$"""{"v":1,"servers":{"1":"EU-PvE"},"pad":"{{{pad80k}}}"}""";
        using (var client = new ListClient(new StaticHandler(HttpStatusCode.OK, bigServers), endpoints))
            Assert.Null(await client.FetchServersAsync());

        string bigSend = $$$"""{"ok":true,"pad":"{{{pad80k}}}"}""";
        using (var client = new ListClient(new StaticHandler(HttpStatusCode.OK, bigSend), endpoints))
        {
            ApiResponse res = await client.SendAsync("""{"v":1}""");
            Assert.False(res.Ok);
        }

        string pad2m = new('a', 2 * 1024 * 1024 + 1024);
        string bigList = $$$"""{"v":1,"made":1,"realm":"EU-PvE","faction":"H","names":[],"pad":"{{{pad2m}}}"}""";
        using (var client = new ListClient(new StaticHandler(HttpStatusCode.OK, bigList), endpoints))
        {
            ListFetchResult res = await client.FetchListResultAsync("EU-PvE", "H");
            Assert.Null(res.List);
        }
    }

    [Fact]
    public void CreateHttpHandler_DisablesAutoRedirect()
    {
        using SocketsHttpHandler handler = HelperSettings.CreateHttpHandler();
        Assert.False(handler.AllowAutoRedirect);
    }

    [Fact]
    public void SavedFileReader_DoesNotRetainAccountFolderName()
    {
        string fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "wtf-root", "Account", "ACCOUNT1", "SavedVariables", "Wuber.lua");
        SavedFileReadResult result = SavedFileReader.ReadFile(fixture);

        Assert.True(result.Success, result.Error);
        Assert.NotNull(result.Snapshot);
        Assert.DoesNotContain("ACCOUNT1", result.Snapshot.ToString(), StringComparison.OrdinalIgnoreCase);
    }
}

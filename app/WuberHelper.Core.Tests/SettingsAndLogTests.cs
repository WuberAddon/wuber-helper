using System.Net;
using System.Text;
using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Core.Tests;

public sealed class SettingsAndLogTests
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
    public void Settings_Generates32HexInstallOnceAndPersists()
    {
        string temp = Path.Combine(Path.GetTempPath(), "wuber-set-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string path = Path.Combine(temp, "settings.json");
        try
        {
            HelperSettings s1 = HelperSettings.Load(path);
            Assert.Equal(32, s1.Install.Length);
            Assert.All(s1.Install, c => Assert.True(c is (>= '0' and <= '9') or (>= 'a' and <= 'f')));
            Assert.False(s1.StartWithWindows);

            s1.Paused = true;
            s1.Save(path);

            HelperSettings s2 = HelperSettings.Load(path);
            Assert.Equal(s1.Install, s2.Install);
            Assert.True(s2.Paused);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task FetchEndpoints_UsesRemoteWhenWuberHostAndFallsBackOtherwise()
    {
        using var subClient = new HttpClient(new StaticHandler(
            HttpStatusCode.OK,
            """{"v":1,"service":"https://api.wuber.io","lists":"https://cdn.wuber.io/v1/list/"}"""));
        ServiceEndpoints sub = await HelperSettings.FetchEndpointsAsync(subClient);
        Assert.Equal("https://api.wuber.io", sub.Service);
        Assert.Equal("https://cdn.wuber.io/v1/list/", sub.Lists);

        using var rootClient = new HttpClient(new StaticHandler(
            HttpStatusCode.OK,
            """{"v":1,"service":"https://wuber.io","lists":"https://wuber.io/v1/list/"}"""));
        ServiceEndpoints root = await HelperSettings.FetchEndpointsAsync(rootClient);
        Assert.Equal("https://wuber.io", root.Service);
        Assert.Equal("https://wuber.io/v1/list/", root.Lists);

        using var evilClient = new HttpClient(new StaticHandler(
            HttpStatusCode.OK,
            """{"v":1,"service":"https://evil.example","lists":"https://evil.example/v1/list/"}"""));
        Assert.Equal(ServiceEndpoints.BuiltIn, await HelperSettings.FetchEndpointsAsync(evilClient));

        using var lookalikeClient = new HttpClient(new StaticHandler(
            HttpStatusCode.OK,
            """{"v":1,"service":"https://evilwuber.io","lists":"https://evilwuber.io/v1/list/"}"""));
        Assert.Equal(ServiceEndpoints.BuiltIn, await HelperSettings.FetchEndpointsAsync(lookalikeClient));

        using var badClient = new HttpClient(new StaticHandler(HttpStatusCode.InternalServerError, "err"));
        Assert.Equal(ServiceEndpoints.BuiltIn, await HelperSettings.FetchEndpointsAsync(badClient));
    }

    [Fact]
    public void SendLog_KeepsAtMost200Lines()
    {
        string temp = Path.Combine(Path.GetTempPath(), "wuber-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string path = Path.Combine(temp, "sent.log");
        try
        {
            var log = new SendLog(path);
            for (int i = 0; i < 205; i++)
            {
                log.Append(DateTimeOffset.UnixEpoch.AddSeconds(i), 200, $"{{\"i\":{i}}}");
            }

            IReadOnlyList<string> lines = log.ReadLines();
            Assert.Equal(SendLog.MaxEntries, lines.Count);
            Assert.Contains("{\"i\":5}", lines[0]);
            Assert.Contains("{\"i\":204}", lines[^1]);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public void Settings_CorruptJson_RenamesToBadAndGeneratesNewInstall()
    {
        string temp = Path.Combine(Path.GetTempPath(), "wuber-bad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string path = Path.Combine(temp, "settings.json");
        string badPath = path + ".bad";
        try
        {
            File.WriteAllText(path, "{corrupt json");
            HelperSettings loaded = HelperSettings.Load(path);

            Assert.Equal(32, loaded.Install.Length);
            Assert.True(File.Exists(badPath));
            Assert.Equal("{corrupt json", File.ReadAllText(badPath));
            Assert.True(File.Exists(path));
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }
}

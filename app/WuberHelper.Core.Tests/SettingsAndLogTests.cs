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
    public async Task FetchEndpoints_UsesRemoteWhenValidAndBuiltInOnFailure()
    {
        using var goodClient = new HttpClient(new StaticHandler(
            HttpStatusCode.OK,
            """{"v":1,"service":"https://api.example.test","lists":"https://cdn.example.test/v1/list/"}"""));
        ServiceEndpoints good = await HelperSettings.FetchEndpointsAsync(goodClient);
        Assert.Equal("https://api.example.test", good.Service);
        Assert.Equal("https://cdn.example.test/v1/list/", good.Lists);

        using var badClient = new HttpClient(new StaticHandler(HttpStatusCode.InternalServerError, "err"));
        ServiceEndpoints fallback = await HelperSettings.FetchEndpointsAsync(badClient);
        Assert.Equal(ServiceEndpoints.BuiltIn, fallback);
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
}

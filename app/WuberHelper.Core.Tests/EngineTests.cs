using System.Net;
using System.Text;
using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Core.Tests;

public sealed class EngineTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string? Body)> Requests { get; } = new();
        public bool ThrowOnRequest { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string? body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method, request.RequestUri?.AbsolutePath ?? "", body));

            if (ThrowOnRequest) throw new HttpRequestException("offline");

            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/EU-PvE/H.json", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"v":1,"made":1765093320,"realm":"EU-PvE","faction":"H","names":[["Mia Farwalker","d",1765091400,3]]}""",
                        Encoding.UTF8, "application/json")
                };
            }

            if (request.Method == HttpMethod.Post)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"ok":true}""", Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private static (HelperSettings Settings, AccountSnapshot[] Snaps, string TempDir, string GameDir) CreateTestContext(bool paused)
    {
        string temp = Path.Combine(Path.GetTempPath(), "wuber-eng-" + Guid.NewGuid().ToString("N"));
        string game = Path.Combine(temp, "game");
        Directory.CreateDirectory(game);

        var settings = new HelperSettings
        {
            Install = "0123456789abcdef0123456789abcdef",
            GameFolder = game,
            Paused = paused,
            Characters =
            [
                new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true }
            ]
        };

        var snap = new AccountSnapshot("ACC", "EU-PvE",
        [
            new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: true, WasDriver: true)
        ], []);

        return (settings, [snap], temp, game);
    }

    [Fact]
    public async Task Paused_SendsNothingAndWritesNothing_Unpaused_SendsAndWrites()
    {
        var (settings, snaps, temp, game) = CreateTestContext(paused: true);
        try
        {
            var handler = new FakeHandler();
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            var log = new SendLog(Path.Combine(temp, "sent.log"));
            var engine = new Engine(settings, client, log, Path.Combine(temp, "settings.json"), () => DateTimeOffset.UnixEpoch);

            bool ranPaused = await engine.SyncAsync(snaps, game, 16001);
            Assert.False(ranPaused);
            Assert.Empty(handler.Requests);
            Assert.False(File.Exists(Path.Combine(game, "Interface", "AddOns", "WuberHelper", "Data.lua")));

            settings.Paused = false;
            bool ranActive = await engine.SyncAsync(snaps, game, 16001);
            Assert.True(ranActive);
            Assert.Contains(handler.Requests, r => r.Method == HttpMethod.Post && r.Path == "/v1/send");
            Assert.Contains(handler.Requests, r => r.Method == HttpMethod.Get && r.Path == "/v1/list/EU-PvE/H.json");
            Assert.True(File.Exists(Path.Combine(game, "Interface", "AddOns", "WuberHelper", "Data.lua")));
            Assert.Single(log.ReadLines());
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task NetworkFailure_KeepsOldDataFileAndRetriesLater()
    {
        var (settings, snaps, temp, game) = CreateTestContext(paused: false);
        try
        {
            string addonDir = Path.Combine(game, "Interface", "AddOns", "WuberHelper");
            Directory.CreateDirectory(addonDir);
            string dataPath = Path.Combine(addonDir, "Data.lua");
            const string oldContent = "-- keep me\n";
            File.WriteAllText(dataPath, oldContent);

            var handler = new FakeHandler { ThrowOnRequest = true };
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            var log = new SendLog(Path.Combine(temp, "sent.log"));
            var engine = new Engine(settings, client, log, Path.Combine(temp, "settings.json"));

            await engine.SyncAsync(snaps, game, 16001);
            Assert.Equal(oldContent, File.ReadAllText(dataPath));

            handler.ThrowOnRequest = false;
            await engine.RefreshAsync(game, 16001);
            Assert.Contains("Mia Farwalker", File.ReadAllText(dataPath));
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task Forget_SendsForgetUnticksAllAndLogs()
    {
        var (settings, _, temp, _) = CreateTestContext(paused: false);
        settings.Characters[0].WasListed = true;
        try
        {
            var handler = new FakeHandler();
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            var log = new SendLog(Path.Combine(temp, "sent.log"));
            var engine = new Engine(settings, client, log, Path.Combine(temp, "settings.json"));

            ApiResponse res = await engine.ForgetAsync();

            Assert.True(res.Ok);
            Assert.Single(handler.Requests);
            Assert.Equal("/v1/forget", handler.Requests[0].Path);
            Assert.Equal("""{"v":1,"install":"0123456789abcdef0123456789abcdef"}""", handler.Requests[0].Body);
            Assert.All(settings.Characters, c =>
            {
                Assert.False(c.Ticked);
                Assert.False(c.WasListed);
            });
            Assert.Single(log.ReadLines());
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }
}

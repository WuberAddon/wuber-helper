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

    [Fact]
    public async Task StageA_TakenOffOnSite_UnticksAndOrdinarySendDoesNotRelist_RetickSendsRelist()
    {
        var (settings, snaps, temp, game) = CreateTestContext(paused: false);
        string settingsPath = Path.Combine(temp, "settings.json");
        try
        {
            Queue<string> postAnswers = new([
                """{"ok":true}""",
                """{"ok":true,"taken_off":[{"name":"Mia Farwalker","realm":"EU-PvE","faction":"H"}]}""",
                """{"ok":true}""",
                """{"ok":true}""",
                """{"ok":true}"""
            ]);
            var handler = new ScriptedSendHandler(postAnswers);
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            var log = new SendLog(Path.Combine(temp, "sent.log"));
            var engine = new Engine(settings, client, log, settingsPath);

            // 1. Initial send lists Mia
            await engine.SyncAsync(snaps, game, 16001);
            Assert.True(settings.Characters[0].Ticked);
            Assert.True(settings.Characters[0].WasListed);
            Assert.False(settings.Characters[0].TakenOffOnSite);

            // 2. Service answers with taken_off: [Mia] -> unticks, sets TakenOffOnSite, saves settings
            await engine.SyncAsync(snaps, game, 16001);
            Assert.False(settings.Characters[0].Ticked);
            Assert.False(settings.Characters[0].WasListed);
            Assert.True(settings.Characters[0].TakenOffOnSite);
            HelperSettings reloaded = HelperSettings.Load(settingsPath);
            Assert.False(reloaded.Characters[0].Ticked);
            Assert.True(reloaded.Characters[0].TakenOffOnSite);

            // 3. Next ordinary send carries no Mia in chars and no Mia in off
            await engine.SyncAsync(snaps, game, 16001);
            string thirdBody = handler.PostBodies[2];
            using (var doc = System.Text.Json.JsonDocument.Parse(thirdBody))
            {
                Assert.Empty(doc.RootElement.GetProperty("chars").EnumerateArray());
                Assert.Empty(doc.RootElement.GetProperty("off").EnumerateArray());
            }

            // 4. Player ticks Mia again -> next send carries Mia with relist: true
            settings.Characters[0].Ticked = true;
            await engine.SyncAsync(snaps, game, 16001);
            string fourthBody = handler.PostBodies[3];
            using (var doc = System.Text.Json.JsonDocument.Parse(fourthBody))
            {
                var chars = doc.RootElement.GetProperty("chars").EnumerateArray().ToList();
                Assert.Single(chars);
                Assert.Equal("Mia Farwalker", chars[0].GetProperty("name").GetString());
                Assert.True(chars[0].GetProperty("relist").GetBoolean());
            }
            Assert.False(settings.Characters[0].TakenOffOnSite);
            Assert.True(settings.Characters[0].WasListed);

            // 5. Send after that carries Mia without relist
            await engine.SyncAsync(snaps, game, 16001);
            string fifthBody = handler.PostBodies[4];
            using (var doc = System.Text.Json.JsonDocument.Parse(fifthBody))
            {
                var chars = doc.RootElement.GetProperty("chars").EnumerateArray().ToList();
                Assert.Single(chars);
                Assert.False(chars[0].TryGetProperty("relist", out _));
            }
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task Sync_TakenOffNameNotInSend_ChangesNothing()
    {
        var (settings, snaps, temp, game) = CreateTestContext(paused: false);
        settings.Characters[0].Ticked = false;
        settings.Characters[0].WasListed = false;
        try
        {
            var handler = new ScriptedSendHandler(new Queue<string>([
                """{"ok":true,"taken_off":[{"name":"Mia Farwalker","realm":"EU-PvE","faction":"H"}]}"""
            ]));
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            var log = new SendLog(Path.Combine(temp, "sent.log"));
            var engine = new Engine(settings, client, log, Path.Combine(temp, "settings.json"));

            await engine.SyncAsync(snaps, game, 16001);

            Assert.False(settings.Characters[0].Ticked);
            Assert.False(settings.Characters[0].WasListed);
            Assert.False(settings.Characters[0].TakenOffOnSite);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task Sync_OffLeftOutOf16KBStaysWasListedTrue_SentOffBecomesFalse()
    {
        string temp = Path.Combine(Path.GetTempPath(), "wuber-off16k-" + Guid.NewGuid().ToString("N"));
        string game = Path.Combine(temp, "game");
        Directory.CreateDirectory(game);
        try
        {
            var settings = new HelperSettings
            {
                Install = "0123456789abcdef0123456789abcdef",
                GameFolder = game,
                Characters = Enumerable.Range(0, 300)
                    .Select(i => new CharacterChoice { Name = $"Off Longnameplaceholder{Suffix(i)}", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = false, WasListed = true })
                    .ToList()
            };
            var handler = new ScriptedSendHandler(new Queue<string>(["""{"ok":true}""", """{"ok":true}"""]));
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            var log = new SendLog(Path.Combine(temp, "sent.log"));
            var engine = new Engine(settings, client, log, Path.Combine(temp, "settings.json"));

            await engine.SyncAsync([], game, 16001);

            Assert.False(settings.Characters[0].WasListed);
            Assert.True(settings.Characters[299].WasListed);

            await engine.SyncAsync([], game, 16001);
            Assert.False(settings.Characters[299].WasListed);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task Sync_UpdatesLastKnownListMeAndPersists_OffInAnySnapshotWins()
    {
        var (settings, _, temp, game) = CreateTestContext(paused: false);
        string settingsPath = Path.Combine(temp, "settings.json");
        try
        {
            var snap1 = new AccountSnapshot("ACC1", "EU-PvE", [new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: true, WasDriver: true)], []);
            var snap2 = new AccountSnapshot("ACC2", "EU-PvE", [new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: false, WasDriver: true)], []);
            var handler = new FakeHandler();
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            var log = new SendLog(Path.Combine(temp, "sent.log"));
            var engine = new Engine(settings, client, log, settingsPath);

            Assert.True(settings.Characters[0].LastKnownListMe);
            await engine.SyncAsync([snap1, snap2], game, 16001);

            Assert.False(settings.Characters[0].LastKnownListMe);
            HelperSettings reloaded = HelperSettings.Load(settingsPath);
            Assert.False(reloaded.Characters[0].LastKnownListMe);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task Sync_NetworkFailure_KeepsPendingOffAndWasListed_RetriesOnNextSync()
    {
        var (settings, _, temp, game) = CreateTestContext(paused: false);
        string settingsPath = Path.Combine(temp, "settings.json");
        settings.Characters[0].Ticked = false;
        settings.Characters[0].WasListed = true;
        settings.Characters[0].PendingOff = false;
        try
        {
            var handler = new FakeHandler { ThrowOnRequest = true };
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            var log = new SendLog(Path.Combine(temp, "sent.log"));
            var engine = new Engine(settings, client, log, settingsPath);

            bool okFail = await engine.SyncAsync([], game, 16001);
            Assert.False(okFail);
            Assert.True(settings.Characters[0].PendingOff);
            Assert.True(settings.Characters[0].WasListed);
            Assert.True(settings.HasPendingRemovals);
            HelperSettings reloaded = HelperSettings.Load(settingsPath);
            Assert.True(reloaded.Characters[0].PendingOff);
            Assert.True(reloaded.Characters[0].WasListed);

            handler.ThrowOnRequest = false;
            bool okRetry = await engine.SyncAsync([], game, 16001);
            Assert.True(okRetry);
            Assert.False(settings.Characters[0].PendingOff);
            Assert.False(settings.Characters[0].WasListed);
            Assert.False(settings.HasPendingRemovals);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task Forget_NetworkFailure_SetsPendingForgetAndRetriesOnSync()
    {
        var (settings, snaps, temp, game) = CreateTestContext(paused: false);
        string settingsPath = Path.Combine(temp, "settings.json");
        settings.Characters[0].WasListed = true;
        try
        {
            var handler = new FakeHandler { ThrowOnRequest = true };
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            var log = new SendLog(Path.Combine(temp, "sent.log"));
            var engine = new Engine(settings, client, log, settingsPath);

            ApiResponse res = await engine.ForgetAsync();
            Assert.False(res.Ok);
            Assert.True(settings.PendingForget);
            Assert.False(settings.Characters[0].Ticked);
            Assert.True(settings.Characters[0].WasListed);
            Assert.True(settings.HasPendingRemovals);
            HelperSettings reloaded = HelperSettings.Load(settingsPath);
            Assert.True(reloaded.PendingForget);
            Assert.False(reloaded.Characters[0].Ticked);

            handler.ThrowOnRequest = false;
            handler.Requests.Clear();
            bool syncOk = await engine.SyncAsync(snaps, game, 16001);
            Assert.True(syncOk);
            // The server table is asked for on its own schedule (ServerTableTests).
            var asked = handler.Requests.Where(r => r.Path != "/v1/servers").ToList();
            Assert.Single(asked);
            Assert.Equal("/v1/forget", asked[0].Path);
            Assert.False(settings.PendingForget);
            Assert.False(settings.Characters[0].WasListed);
            Assert.False(settings.Characters[0].PendingOff);
            Assert.False(settings.HasPendingRemovals);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task AttachWatcher_WithReadAllSnapshots_ReadsAllAccountsOnChange()
    {
        var (settings, _, temp, game) = CreateTestContext(paused: false);
        string file1 = Path.Combine(temp, "acc1.lua");
        File.WriteAllText(file1, "-- initial\n");
        try
        {
            var handler = new FakeHandler();
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            var log = new SendLog(Path.Combine(temp, "sent.log"));
            var engine = new Engine(settings, client, log, Path.Combine(temp, "settings.json"));
            using var watcher = new SavedFileWatcher([file1], settleMilliseconds: 20);

            var snap1 = new AccountSnapshot("ACC1", "EU-PvE", [new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: true, WasDriver: true)], []);
            var snap2 = new AccountSnapshot("ACC2", "EU-PvE", [new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: false, WasDriver: true)], []);
            engine.AttachWatcher(watcher, () => [snap1, snap2], game, 16001);

            File.WriteAllText(file1, "-- changed\n");
            for (int i = 0; i < 40 && handler.Requests.Count == 0; i++)
                await Task.Delay(50);

            Assert.Contains(handler.Requests, r => r.Method == HttpMethod.Post && r.Path == "/v1/send" && !r.Body!.Contains("\"chars\":[{"));
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task Ticking_WhilePendingForgetPending_RetriesForgetAndListsTickedCharacter()
    {
        var (settings, snaps, temp, game) = CreateTestContext(paused: false);
        string settingsPath = Path.Combine(temp, "settings.json");
        settings.Characters.Add(new CharacterChoice { Name = "Dan Oakhollow", Realm = "EU-PvE", Faction = "H", Role = "r", Ticked = true, WasListed = true });
        settings.Characters[0].WasListed = true;
        snaps = [new AccountSnapshot("ACC1", "EU-PvE",
        [
            new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: true, WasDriver: true),
            new CharacterRecord("Dan Oakhollow", "EU-PvE", ListMe: true, WasDriver: false)
        ], [])];
        try
        {
            var handler = new FakeHandler { ThrowOnRequest = true };
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            var log = new SendLog(Path.Combine(temp, "sent.log"));
            var engine = new Engine(settings, client, log, settingsPath);

            ApiResponse res = await engine.ForgetAsync();
            Assert.False(res.Ok);
            Assert.True(settings.PendingForget);

            // User ticks Mia while forget is still pending
            settings.Characters[0].Ticked = true;
            settings.Save(settingsPath);

            handler.ThrowOnRequest = false;
            handler.Requests.Clear();
            bool syncOk = await engine.SyncAsync(snaps, game, 16001);
            Assert.True(syncOk);
            Assert.False(settings.PendingForget);
            Assert.True(settings.Characters[0].Ticked);
            Assert.True(settings.Characters[0].WasListed);
            Assert.False(settings.Characters[1].Ticked);
            Assert.False(settings.Characters[1].WasListed);
            Assert.Contains(handler.Requests, r => r.Path == "/v1/forget");
            Assert.Contains(handler.Requests, r => r.Path == "/v1/send" && r.Body!.Contains("Mia Farwalker") && !r.Body.Contains("Dan Oakhollow"));
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task FirstSendFailure_DoesNotMarkWasListedTrue()
    {
        var (settings, snaps, temp, game) = CreateTestContext(paused: false);
        string settingsPath = Path.Combine(temp, "settings.json");
        settings.Characters[0].Ticked = true;
        settings.Characters[0].WasListed = false;
        try
        {
            var handler = new FakeHandler { ThrowOnRequest = true };
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            var log = new SendLog(Path.Combine(temp, "sent.log"));
            var engine = new Engine(settings, client, log, settingsPath);

            bool ok = await engine.SyncAsync(snaps, game, 16001);
            Assert.False(ok);
            Assert.False(settings.Characters[0].WasListed);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task Tick_FirstSendFailsNoAnswer_Untick_NextSendCarriesOffAndClearsPending()
    {
        var (settings, snaps, temp, game) = CreateTestContext(paused: false);
        string settingsPath = Path.Combine(temp, "settings.json");
        settings.Characters[0].Ticked = true;
        settings.Characters[0].WasListed = false;
        settings.Characters[0].SentUnconfirmed = false;
        try
        {
            var handler = new FakeHandler { ThrowOnRequest = true };
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            var log = new SendLog(Path.Combine(temp, "sent.log"));
            var engine = new Engine(settings, client, log, settingsPath);

            bool okFail = await engine.SyncAsync(snaps, game, 16001);
            Assert.False(okFail);
            Assert.False(settings.Characters[0].WasListed);
            Assert.True(settings.Characters[0].SentUnconfirmed);
            HelperSettings reloaded = HelperSettings.Load(settingsPath);
            Assert.True(reloaded.Characters[0].SentUnconfirmed);

            // User unticks Mia after the unconfirmed send
            settings.Characters[0].Ticked = false;
            Assert.True(settings.HasPendingRemovals);

            handler.ThrowOnRequest = false;
            handler.Requests.Clear();
            bool okRetry = await engine.SyncAsync(snaps, game, 16001);
            Assert.True(okRetry);
            Assert.Contains(handler.Requests, r => r.Method == HttpMethod.Post && r.Path == "/v1/send" && r.Body!.Contains("\"off\":[{\"name\":\"Mia Farwalker\""));
            Assert.False(settings.Characters[0].WasListed);
            Assert.False(settings.Characters[0].SentUnconfirmed);
            Assert.False(settings.Characters[0].PendingOff);
            Assert.False(settings.HasPendingRemovals);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task Send_OverBudgetWithOffApplied_ClearsOffAndKeepsCharsUnconfirmed()
    {
        var (settings, _, temp, game) = CreateTestContext(paused: false);
        string settingsPath = Path.Combine(temp, "settings.json");
        settings.Characters[0].Ticked = false;
        settings.Characters[0].WasListed = true;
        settings.Characters[0].PendingOff = true;
        settings.Characters.Add(new CharacterChoice { Name = "Dan Oakhollow", Realm = "EU-PvE", Faction = "H", Role = "r", Ticked = true, WasListed = false });
        var snaps = new[]
        {
            new AccountSnapshot("ACC1", "EU-PvE",
            [
                new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: true, WasDriver: true),
                new CharacterRecord("Dan Oakhollow", "EU-PvE", ListMe: true, WasDriver: false)
            ], [])
        };
        try
        {
            var handler = new OverBudgetOffAppliedHandler();
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            var log = new SendLog(Path.Combine(temp, "sent.log"));
            var engine = new Engine(settings, client, log, settingsPath);

            bool ok = await engine.SyncAsync(snaps, game, 16001);
            Assert.False(ok);
            Assert.False(settings.Characters[0].PendingOff);
            Assert.False(settings.Characters[0].WasListed);
            Assert.False(settings.Characters[0].SentUnconfirmed);
            Assert.False(settings.Characters[1].WasListed);
            Assert.True(settings.Characters[1].SentUnconfirmed);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    private sealed class OverBudgetOffAppliedHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/v1/send")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                {
                    Content = new StringContent("""{"ok":false,"why":"daily_budget","off_applied":true}""", Encoding.UTF8, "application/json")
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class ScriptedSendHandler(Queue<string> postAnswers) : HttpMessageHandler
    {
        public List<string> PostBodies { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/v1/send")
            {
                PostBodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
                string answer = postAnswers.Count > 0 ? postAnswers.Dequeue() : """{"ok":true}""";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(answer, Encoding.UTF8, "application/json")
                };
            }
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/EU-PvE/H.json", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"v":1,"made":1765093320,"realm":"EU-PvE","faction":"H","names":[]}""", Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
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

    private static readonly FeedbackMessage Idea = new("1765000000-123456", 1765000000, "2.6.4", "More portals");

    private static Engine FeedbackEngine(HelperSettings settings, ListClient client, string temp) =>
        new(settings, client, new SendLog(Path.Combine(temp, "sent.log")), Path.Combine(temp, "settings.json"), () => DateTimeOffset.UnixEpoch);

    private static AccountSnapshot WithFeedback(params FeedbackMessage[] messages) => new("ACC", "EU-PvE", [], [], messages);

    private static string DataLua(string game) => File.ReadAllText(Path.Combine(game, "Interface", "AddOns", "WuberHelper", "Data.lua"));

    [Fact]
    public async Task Feedback_SentOnceWithNoCharacterTicked_AndWrittenBack()
    {
        var (settings, _, temp, game) = CreateTestContext(paused: false);
        try
        {
            settings.Characters.Clear();
            var handler = new FakeHandler();
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            Engine engine = FeedbackEngine(settings, client, temp);

            // The same message in two account files goes once.
            await engine.SyncAsync([WithFeedback(Idea), WithFeedback(Idea)], game, 16001);
            await engine.SyncAsync([WithFeedback(Idea)], game, 16001);

            var sent = Assert.Single(handler.Requests, r => r.Path == "/v1/feedback");
            Assert.Contains("\"text\":\"More portals\"", sent.Body);
            Assert.Contains("feedbackSent = \"1765000000-123456\",", DataLua(game));
            Assert.Equal([Idea.Id], HelperSettings.Load(Path.Combine(temp, "settings.json")).SentFeedback);
            Assert.Contains(new SendLog(Path.Combine(temp, "sent.log")).ReadLines(), l => l.Contains("More portals"));
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [Fact]
    public async Task Feedback_NothingWhilePaused_AndAFailedSendIsTriedAgain()
    {
        var (settings, _, temp, game) = CreateTestContext(paused: true);
        try
        {
            var handler = new FakeHandler();
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            Engine engine = FeedbackEngine(settings, client, temp);

            await engine.SyncAsync([WithFeedback(Idea)], game, 16001);
            Assert.Empty(handler.Requests);

            settings.Paused = false;
            handler.ThrowOnRequest = true;
            await engine.SyncAsync([WithFeedback(Idea)], game, 16001);
            Assert.Single(handler.Requests, r => r.Path == "/v1/feedback");
            Assert.Empty(settings.SentFeedback);

            handler.ThrowOnRequest = false;
            await engine.SyncAsync([WithFeedback(Idea)], game, 16001);
            Assert.Equal(2, handler.Requests.Count(r => r.Path == "/v1/feedback"));
            Assert.Equal([Idea.Id], settings.SentFeedback);
            Assert.Contains("feedbackSent = \"1765000000-123456\",", DataLua(game));
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [Fact]
    public async Task Feedback_RemembersOnlyTheLastFiftyIds()
    {
        var (settings, _, temp, game) = CreateTestContext(paused: false);
        try
        {
            var handler = new FakeHandler();
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            FeedbackMessage[] many = Enumerable.Range(1, 51).Select(i => new FeedbackMessage($"{i}-1", i, "2.6.4", "hi")).ToArray();

            await FeedbackEngine(settings, client, temp).SyncAsync([WithFeedback(many)], game, 16001);

            Assert.Equal(50, settings.SentFeedback.Count);
            Assert.Equal("2-1", settings.SentFeedback[0]);
            Assert.Equal("51-1", settings.SentFeedback[^1]);
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    [Fact]
    public async Task TakeoffAsked_PersistsNotice_KeepListedSendsRelistAndClears()
    {
        var (settings, snaps, temp, game) = CreateTestContext(paused: false);
        string settingsPath = Path.Combine(temp, "settings.json");
        try
        {
            Queue<string> postAnswers = new([
                """{"ok":true,"takeoff_asked":[{"name":"Mia Farwalker","realm":"EU-PvE","faction":"H"}]}""",
                """{"ok":true}""",
                """{"ok":true}"""
            ]);
            var handler = new ScriptedSendHandler(postAnswers);
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            var log = new SendLog(Path.Combine(temp, "sent.log"));
            var engine = new Engine(settings, client, log, settingsPath);

            // 1. Service responds with takeoff_asked -> stays ticked & listed, sets RemovalAsked and saves
            await engine.SyncAsync(snaps, game, 16001);
            Assert.True(settings.Characters[0].Ticked);
            Assert.True(settings.Characters[0].WasListed);
            Assert.True(settings.Characters[0].RemovalAsked);
            HelperSettings reloaded = HelperSettings.Load(settingsPath);
            Assert.True(reloaded.Characters[0].RemovalAsked);

            // 2. Owner keeps it listed -> keeps ticked, clears notice, next send emits relist: true
            settings.Characters[0].KeepListed();
            Assert.True(settings.Characters[0].Ticked);
            Assert.False(settings.Characters[0].RemovalAsked);
            Assert.True(settings.Characters[0].PendingRelist);

            await engine.SyncAsync(snaps, game, 16001);
            using (var doc = System.Text.Json.JsonDocument.Parse(handler.PostBodies[1]))
            {
                var chars = doc.RootElement.GetProperty("chars").EnumerateArray().ToList();
                Assert.Single(chars);
                Assert.Equal("Mia Farwalker", chars[0].GetProperty("name").GetString());
                Assert.True(chars[0].GetProperty("relist").GetBoolean());
            }
            Assert.False(settings.Characters[0].PendingRelist);
            Assert.False(settings.Characters[0].RemovalAsked);

            // 3. Subsequent send omits relist
            await engine.SyncAsync(snaps, game, 16001);
            using (var doc = System.Text.Json.JsonDocument.Parse(handler.PostBodies[2]))
            {
                var chars = doc.RootElement.GetProperty("chars").EnumerateArray().ToList();
                Assert.Single(chars);
                Assert.False(chars[0].TryGetProperty("relist", out _));
            }
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task TakeoffAsked_RemoveFromList_UnticksAndEmitsOwnerOffPersistedUntilSent()
    {
        var (settings, snaps, temp, game) = CreateTestContext(paused: false);
        string settingsPath = Path.Combine(temp, "settings.json");
        settings.Characters[0].WasListed = true;
        settings.Characters[0].RemovalAsked = true;
        try
        {
            var handler = new FakeHandler { ThrowOnRequest = true };
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            var log = new SendLog(Path.Combine(temp, "sent.log"));
            var engine = new Engine(settings, client, log, settingsPath);

            settings.Characters[0].RemoveFromList();
            Assert.False(settings.Characters[0].Ticked);
            Assert.False(settings.Characters[0].RemovalAsked);
            Assert.True(settings.Characters[0].PendingOff);
            Assert.True(settings.Characters[0].PendingOwnerOff);
            Assert.True(settings.HasPendingRemovals);
            settings.Save(settingsPath);

            // Network down: PendingOwnerOff stays persisted
            bool okFail = await engine.SyncAsync(snaps, game, 16001);
            Assert.False(okFail);
            HelperSettings reloaded = HelperSettings.Load(settingsPath);
            Assert.True(reloaded.Characters[0].PendingOff);
            Assert.True(reloaded.Characters[0].PendingOwnerOff);

            // Network back: sends off with owner_off: true and clears pending state
            handler.ThrowOnRequest = false;
            handler.Requests.Clear();
            bool okRetry = await engine.SyncAsync(snaps, game, 16001);
            Assert.True(okRetry);
            var sendReq = Assert.Single(handler.Requests, r => r.Method == HttpMethod.Post && r.Path == "/v1/send");
            using (var doc = System.Text.Json.JsonDocument.Parse(sendReq.Body!))
            {
                Assert.Empty(doc.RootElement.GetProperty("chars").EnumerateArray());
                var off = doc.RootElement.GetProperty("off").EnumerateArray().ToList();
                Assert.Single(off);
                Assert.Equal("Mia Farwalker", off[0].GetProperty("name").GetString());
                Assert.True(off[0].GetProperty("owner_off").GetBoolean());
            }
            Assert.False(settings.Characters[0].PendingOff);
            Assert.False(settings.Characters[0].PendingOwnerOff);
            Assert.False(settings.Characters[0].WasListed);
            Assert.False(settings.HasPendingRemovals);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }
}

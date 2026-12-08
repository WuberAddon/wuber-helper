using System.Net;
using System.Text;
using Xunit;

namespace WuberHelper.Core.Tests;

public sealed class DataFileReadAndCacheTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    [Fact]
    public async Task Engine_LoadsCachedDataLua_KeepsCountsOn304_UpdatesOn200()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "wh-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            var initialLists = new Dictionary<(string Realm, string Faction), RealmList>
            {
                [("EU-PvE", "H")] = new RealmList(1, 1765093320, "EU-PvE", "H", [
                    new ListEntry("Mia Farwalker", "d", 1765091400, 3),
                    new ListEntry("Dan Oakhollow", "r", 0, 0),
                    new ListEntry("Tia Stonepath", "r", 0, 0),
                    new ListEntry("Leo Ashgrove", "r", 0, 0),
                    new ListEntry("Eva Brightwood", "r", 0, 0)
                ])
            };
            DataFileWriter.Write(tempRoot, 16001, initialLists, [("EU-PvE", "H")]);

            var settings = new HelperSettings { Install = new string('a', 32) };
            settings.Characters.Add(new CharacterChoice
            {
                Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true
            });

            int mode = 304;
            var handler = new StubHandler(_ =>
            {
                if (mode == 304) return new HttpResponseMessage(HttpStatusCode.NotModified);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"v":1,"made":1765094220,"realm":"EU-PvE","faction":"H","names":[["Mia Farwalker","d",1765091400,3],["Sam Ironhill","c",1765094000,1]]}""",
                        Encoding.UTF8, "application/json")
                };
            });

            DateTimeOffset now = new(2026, 12, 8, 12, 10, 0, TimeSpan.Zero);
            var engine = new Engine(settings, new ListClient(handler), new SendLog(Path.Combine(tempRoot, "sent.log")), clock: () => now);

            bool loaded = engine.LoadCachedLists(tempRoot);
            Assert.True(loaded);
            Assert.NotNull(engine.LastFetchedAt);
            Assert.Equal(5, engine.HeldLists[("EU-PvE", "H")].Names.Count);
            Assert.Equal(1, engine.HeldLists[("EU-PvE", "H")].Names.Count(n => n.Role == "d"));
            Assert.Equal(4, engine.HeldLists[("EU-PvE", "H")].Names.Count(n => n.Role == "r"));

            await engine.RefreshAsync(tempRoot, 16001);
            Assert.Equal(5, engine.HeldLists[("EU-PvE", "H")].Names.Count);
            Assert.NotNull(engine.LastFetchedAt);

            mode = 200;
            now = now.AddMinutes(15);
            await engine.RefreshAsync(tempRoot, 16001);
            Assert.Equal(2, engine.HeldLists[("EU-PvE", "H")].Names.Count);
            Assert.Equal(1, engine.HeldLists[("EU-PvE", "H")].Names.Count(n => n.Role == "c"));
            Assert.Equal(now, engine.LastFetchedAt);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }
}

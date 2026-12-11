using System.Net;
using System.Text;
using System.Text.Json;
using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Core.Tests;

/// <summary>Changing a character's side must never leave the character saved twice (one settings entry per character).</summary>
public sealed class CharacterEditWithMergeTests
{
    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<string> Posts { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post)
            {
                Posts.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"ok":true}""", Encoding.UTF8, "application/json") };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    // The same saved file seen through two account folders (junctions): two snapshots, one character.
    private static List<AccountSnapshot> TwoCopies() =>
    [
        new("ACC1", "EU-PvE", [new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: true, WasDriver: true)], []),
        new("ACC2", "EU-PvE", [new CharacterRecord("Mia Farwalker", "EU-PvE", ListMe: true, WasDriver: true)], []),
    ];

    private static CharacterChoice Mia(string faction = "H") =>
        new() { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = faction, Role = "d", Ticked = true, WasListed = true };

    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wuber-editmerge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static Engine NewEngine(HelperSettings settings, RecordingHandler handler, string dir, out ListClient client)
    {
        client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
        return new Engine(settings, client, new SendLog(Path.Combine(dir, "sent.log")), Path.Combine(dir, "settings.json"), () => DateTimeOffset.UnixEpoch);
    }

    [Fact]
    public async Task SideChange_ThroughTwoAccountFolders_KeepsOneSettingsEntry_AndTakesOldSideOffOnce()
    {
        string dir = TempDir();
        try
        {
            CharacterChoice mia = Mia();
            var settings = new HelperSettings { Install = "0123456789abcdef0123456789abcdef", Characters = [mia] };
            mia.ChangeSide("A");

            // The edited entry changes its side in place: still one entry for the character.
            Assert.Same(mia, Assert.Single(settings.Characters));
            Assert.Single(CharacterMerge.DistinctChoices(settings.Characters));
            Assert.Equal(("A", "H"), (mia.Faction, mia.PreviousFaction));

            var handler = new RecordingHandler();
            Engine engine = NewEngine(settings, handler, dir, out ListClient client);
            using (client)
            {
                Assert.True(await engine.SyncAsync(TwoCopies(), null, null));

                using JsonDocument first = JsonDocument.Parse(Assert.Single(handler.Posts));
                JsonElement sentChar = Assert.Single(first.RootElement.GetProperty("chars").EnumerateArray());
                Assert.Equal("A", sentChar.GetProperty("faction").GetString());
                JsonElement off = Assert.Single(first.RootElement.GetProperty("off").EnumerateArray());
                Assert.Equal("H", off.GetProperty("faction").GetString());

                // Still one entry, listed on the new side, old side forgotten, and it stays that way on the next sync.
                Assert.Same(mia, Assert.Single(settings.Characters));
                Assert.True(mia.WasListed);
                Assert.Null(mia.PreviousFaction);
                Assert.Single(HelperSettings.Load(Path.Combine(dir, "settings.json")).Characters);

                Assert.True(await engine.SyncAsync(TwoCopies(), null, null));
                using JsonDocument second = JsonDocument.Parse(handler.Posts[1]);
                Assert.Single(second.RootElement.GetProperty("chars").EnumerateArray());
                Assert.Empty(second.RootElement.GetProperty("off").EnumerateArray());
                Assert.Same(mia, Assert.Single(settings.Characters));
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void KeepEachCharacterOnce_ThenSideChange_OnAnEntrySavedTwiceByAnOlderVersion_LeavesOneEntry()
    {
        var settings = new HelperSettings { Install = "0123456789abcdef0123456789abcdef", Characters = [Mia(), Mia()] };

        // What the window does when the player picks the other side: show the first of the pair, drop the twin, then change it.
        CharacterChoice shown = CharacterMerge.DistinctChoices(settings.Characters)[0];
        Assert.True(settings.KeepEachCharacterOnce());
        shown.ChangeSide("A");

        CharacterChoice only = Assert.Single(settings.Characters);
        Assert.Same(shown, only);
        Assert.Equal(("A", "H"), (only.Faction, only.PreviousFaction));
        Assert.Single(CharacterMerge.DistinctChoices(settings.Characters));
        Assert.False(settings.KeepEachCharacterOnce());
    }

    [Fact]
    public async Task SideChange_OnAnEntrySavedTwice_OnePayloadCharacter_OneOff()
    {
        string dir = TempDir();
        try
        {
            var settings = new HelperSettings { Install = "0123456789abcdef0123456789abcdef", Characters = [Mia(), Mia()] };
            CharacterChoice shown = CharacterMerge.DistinctChoices(settings.Characters)[0];
            settings.KeepEachCharacterOnce();
            shown.ChangeSide("A");

            var handler = new RecordingHandler();
            Engine engine = NewEngine(settings, handler, dir, out ListClient client);
            using (client)
            {
                Assert.True(await engine.SyncAsync(TwoCopies(), null, null));
                using JsonDocument doc = JsonDocument.Parse(Assert.Single(handler.Posts));
                Assert.Equal("A", Assert.Single(doc.RootElement.GetProperty("chars").EnumerateArray()).GetProperty("faction").GetString());
                Assert.Equal("H", Assert.Single(doc.RootElement.GetProperty("off").EnumerateArray()).GetProperty("faction").GetString());
                Assert.Single(settings.Characters);
            }
        }
        finally { Directory.Delete(dir, true); }
    }
}

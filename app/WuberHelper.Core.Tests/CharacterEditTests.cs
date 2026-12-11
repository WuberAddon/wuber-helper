using System.Net;
using System.Text;
using System.Text.Json;
using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Core.Tests;

/// <summary>Changing a saved character's role and side after the first setup.</summary>
public sealed class CharacterEditTests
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

    private static AccountSnapshot Snapshot(bool listMe = true, string realm = "EU-PvE") =>
        new("ACC", realm, [new CharacterRecord("Mia Farwalker", realm, ListMe: listMe, WasDriver: true)], []);

    private static HelperSettings NewSettings(CharacterChoice c) =>
        new() { Install = "0123456789abcdef0123456789abcdef", Characters = [c] };

    private static readonly IReadOnlyDictionary<(string Realm, string Faction), RealmList> NoLists = new Dictionary<(string Realm, string Faction), RealmList>();

    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wuber-edit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void RoleAndSide_ChangedForSavedCharacter_AreKeptAfterReload_AndNextPayloadCarriesThem()
    {
        string dir = TempDir();
        try
        {
            string path = Path.Combine(dir, "settings.json");
            var settings = NewSettings(new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "r", Ticked = true });
            settings.Save(path);

            CharacterChoice c = settings.Characters[0];
            c.ChangeRole("d");
            c.ChangeSide("A");
            settings.Save(path);

            HelperSettings reloaded = HelperSettings.Load(path);
            Assert.Equal("d", reloaded.Characters[0].Role);
            Assert.Equal("A", reloaded.Characters[0].Faction);
            Assert.True(reloaded.Characters[0].Ticked);

            SendPayload payload = PayloadBuilder.Build(Snapshot(), reloaded, NoLists);
            PayloadChar sent = Assert.Single(payload.Chars);
            Assert.Equal(("Mia Farwalker", "EU-PvE", "A", "d"), (sent.Name, sent.Realm, sent.Faction, sent.Role));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ChangingRoleOrSide_ToTheSameValue_ChangesNothing()
    {
        var c = new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "r", Ticked = true, WasListed = true };
        c.ChangeRole("r");
        c.ChangeSide("H");
        Assert.True(c.WasListed);
        Assert.False(c.SentUnconfirmed);
        Assert.Null(c.PreviousFaction);
    }

    [Fact]
    public async Task RoleChange_OfListedCharacter_IsWaitingToSend_AndGoesOutWithTheNextSync()
    {
        string dir = TempDir();
        try
        {
            var c = new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "r", Ticked = true, WasListed = true };
            HelperSettings settings = NewSettings(c);
            c.ChangeRole("d");

            // Not on the list as a driver yet: the Helper shows "Waiting to send".
            Assert.False(c.WasListed);
            Assert.True(c.SentUnconfirmed);

            var handler = new RecordingHandler();
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            var engine = new Engine(settings, client, new SendLog(Path.Combine(dir, "sent.log")), Path.Combine(dir, "settings.json"), () => DateTimeOffset.UnixEpoch);
            bool ok = await engine.SyncAsync([Snapshot()], null, null);

            Assert.True(ok);
            string body = Assert.Single(handler.Posts);
            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement ch = Assert.Single(doc.RootElement.GetProperty("chars").EnumerateArray());
            Assert.Equal("d", ch.GetProperty("role").GetString());
            Assert.Equal("H", ch.GetProperty("faction").GetString());
            Assert.True(c.WasListed);
            Assert.False(c.SentUnconfirmed);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void RoleChange_ThenUntickBeforeSending_StillTakesTheNameOff()
    {
        var c = new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "r", Ticked = true, WasListed = true };
        HelperSettings settings = NewSettings(c);
        c.ChangeRole("d");
        c.Ticked = false;

        SendPayload payload = PayloadBuilder.Build(Snapshot(), settings, NoLists);
        Assert.Empty(payload.Chars);
        PayloadOff off = Assert.Single(payload.Off);
        Assert.Equal(("Mia Farwalker", "EU-PvE", "H"), (off.Name, off.Realm, off.Faction));
    }

    [Fact]
    public void RoleChange_OfCharacterNotOnTheList_JustStoresTheRole()
    {
        var c = new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "r", Ticked = false };
        c.ChangeRole("c");
        Assert.Equal("c", c.Role);
        Assert.False(c.WasListed);
        Assert.False(c.SentUnconfirmed);
        Assert.False(c.PendingOff);
    }

    [Fact]
    public void SideChange_OfListedCharacter_TakesTheOldSideOffAndListsTheNewOne_InOnePayload()
    {
        var c = new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true };
        HelperSettings settings = NewSettings(c);
        c.ChangeSide("A");

        SendPayload payload = PayloadBuilder.Build(Snapshot(), settings, NoLists);
        PayloadChar sent = Assert.Single(payload.Chars);
        Assert.Equal(("A", "d"), (sent.Faction, sent.Role));
        PayloadOff off = Assert.Single(payload.Off);
        Assert.Equal(("Mia Farwalker", "EU-PvE", "H"), (off.Name, off.Realm, off.Faction));
    }

    [Fact]
    public async Task SideChange_OldSideStaysToBeRemovedUntilSent_ThenIsForgotten()
    {
        string dir = TempDir();
        try
        {
            string path = Path.Combine(dir, "settings.json");
            var c = new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true };
            HelperSettings settings = NewSettings(c);
            c.ChangeSide("A");
            settings.Save(path);

            // The old side is still to be taken off after a restart of the Helper.
            Assert.Equal("H", HelperSettings.Load(path).Characters[0].PreviousFaction);

            var handler = new RecordingHandler();
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            var engine = new Engine(settings, client, new SendLog(Path.Combine(dir, "sent.log")), path, () => DateTimeOffset.UnixEpoch);
            Assert.True(await engine.SyncAsync([Snapshot()], null, null));

            Assert.Null(c.PreviousFaction);
            Assert.True(c.WasListed);
            Assert.Null(HelperSettings.Load(path).Characters[0].PreviousFaction);

            // The next sync does not take the old side off again.
            Assert.True(await engine.SyncAsync([Snapshot()], null, null));
            using JsonDocument second = JsonDocument.Parse(handler.Posts[1]);
            Assert.Empty(second.RootElement.GetProperty("off").EnumerateArray());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void SideChange_OfUntickedCharacterStillWaitingToComeOff_TakesTheOldSideOff()
    {
        var c = new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = false, WasListed = true, PendingOff = true };
        HelperSettings settings = NewSettings(c);
        c.ChangeSide("A");

        SendPayload payload = PayloadBuilder.Build(Snapshot(), settings, NoLists);
        Assert.Empty(payload.Chars);
        PayloadOff off = Assert.Single(payload.Off);
        Assert.Equal("H", off.Faction);
    }

    [Fact]
    public void SideChange_OfCharacterNeverListed_SendsNothingForTheOldSide()
    {
        var c = new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true };
        HelperSettings settings = NewSettings(c);
        c.ChangeSide("A");

        Assert.Null(c.PreviousFaction);
        SendPayload payload = PayloadBuilder.Build(Snapshot(), settings, NoLists);
        Assert.Equal("A", Assert.Single(payload.Chars).Faction);
        Assert.Empty(payload.Off);
    }

    [Fact]
    public void SideChanged_AndChangedBack_DoesNotSendContradictoryEntries()
    {
        var c = new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true };
        HelperSettings settings = NewSettings(c);
        c.ChangeSide("A");
        c.ChangeSide("H");

        SendPayload payload = PayloadBuilder.Build(Snapshot(), settings, NoLists);
        Assert.Equal("H", Assert.Single(payload.Chars).Faction);
        Assert.DoesNotContain(payload.Off, o => o.Faction == "H");
    }

    [Fact]
    public async Task Forget_ClearsAnOldSideStillToBeRemoved()
    {
        string dir = TempDir();
        try
        {
            var c = new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true };
            HelperSettings settings = NewSettings(c);
            c.ChangeSide("A");

            var handler = new RecordingHandler();
            using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            var engine = new Engine(settings, client, new SendLog(Path.Combine(dir, "sent.log")), Path.Combine(dir, "settings.json"), () => DateTimeOffset.UnixEpoch);
            Assert.True((await engine.ForgetAsync()).Ok);
            Assert.Null(c.PreviousFaction);
        }
        finally { Directory.Delete(dir, true); }
    }
}

using Xunit;

namespace WuberHelper.Core.Tests;

/// <summary>Correcting a character's realm type after setup (the game often names none). Names are made up.</summary>
public sealed class CharacterRealmChangeTests
{
    private static readonly IReadOnlyDictionary<(string Realm, string Faction), RealmList> NoLists = new Dictionary<(string Realm, string Faction), RealmList>();

    private static AccountSnapshot UnknownRealmSnapshot() =>
        new("12345#2", null, [new CharacterRecord("tamsin reedhollow", AccountSnapshot.UnknownRealmType, ListMe: true, WasDriver: false)], []);

    [Fact]
    public void RealmChange_OfListedCharacter_TakesOffTheOldRealmType_AndListsTheNewOne()
    {
        var c = new CharacterChoice { Name = "Tamsin Reedhollow", Realm = "US-PvE", Faction = "A", Role = "r", Ticked = true, WasListed = true };
        var settings = new HelperSettings { Install = new string('a', 32), Characters = [c] };

        c.ChangeRealm("US-PvP");

        Assert.Equal(("US-PvP", "A", "US-PvE"), (c.Realm, c.PreviousFaction, c.PreviousRealm));
        Assert.True(settings.HasPendingRemovals);
        SendPayload p = PayloadBuilder.Build([UnknownRealmSnapshot()], settings, NoLists);
        Assert.Contains(p.Chars, x => x.Realm == "US-PvP" && x.Faction == "A");
        Assert.Contains(p.Off, x => x.Realm == "US-PvE" && x.Faction == "A");
    }

    [Fact]
    public void RealmChange_ThenSideChange_TakesOffTheFirstListingOnly()
    {
        var c = new CharacterChoice { Name = "Tamsin Reedhollow", Realm = "US-PvE", Faction = "H", Role = "r", Ticked = true, WasListed = true };
        var settings = new HelperSettings { Install = new string('a', 32), Characters = [c] };

        c.ChangeRealm("US-PvP");
        c.ChangeSide("A");

        SendPayload p = PayloadBuilder.Build([UnknownRealmSnapshot()], settings, NoLists);
        PayloadOff off = Assert.Single(p.Off);
        Assert.Equal(("US-PvE", "H"), (off.Realm, off.Faction));
        Assert.Contains(p.Chars, x => x.Realm == "US-PvP" && x.Faction == "A");
    }

    [Fact]
    public void RealmChange_BackToTheOldRealmType_BeforeSending_LeavesNothingToTakeOff()
    {
        var c = new CharacterChoice { Name = "Tamsin Reedhollow", Realm = "US-PvE", Faction = "A", Role = "r", Ticked = true, WasListed = true };
        c.ChangeRealm("US-PvP");
        c.ChangeRealm("US-PvE");
        Assert.Null(c.PreviousFaction);
        Assert.Null(c.PreviousRealm);
        Assert.False(c.PendingOff);
    }

    [Fact]
    public void FirstPick_OfRealmTypeAndSide_ForACharacterNeverSent_HasNothingToTakeOff()
    {
        var c = new CharacterChoice { Name = "Tamsin Reedhollow", Realm = "", Faction = "", Role = "r" };
        c.ChangeRealm("US-PvP");
        c.ChangeSide("A");
        Assert.Null(c.PreviousFaction);
        Assert.Null(c.PreviousRealm);
    }

    [Fact]
    public void SideChange_KeepsTheOldBehaviour_SameRealmType()
    {
        var c = new CharacterChoice { Name = "Tamsin Reedhollow", Realm = "US-PvP", Faction = "H", Role = "r", Ticked = true, WasListed = true };
        c.ChangeSide("A");
        Assert.Equal(("H", null), (c.PreviousFaction, c.PreviousRealm));
        Assert.Equal("US-PvP", c.OldListingRealm);
    }

    [Fact]
    public async Task Sync_AfterRealmChange_ClearsTheOldListingOnceTakenOff()
    {
        var c = new CharacterChoice { Name = "Tamsin Reedhollow", Realm = "US-PvE", Faction = "A", Role = "r", Ticked = true, WasListed = true };
        var settings = new HelperSettings { Install = new string('a', 32), Characters = [c] };
        c.ChangeRealm("US-PvP");

        var handler = new OkHandler();
        using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
        var engine = new Engine(settings, client, new SendLog(Path.Combine(Path.GetTempPath(), "wh-rc-" + Guid.NewGuid().ToString("N") + ".log")));
        await engine.SyncAsync([UnknownRealmSnapshot()], null, null);

        Assert.Contains("\"realm\":\"US-PvE\"", handler.LastPost);
        Assert.Null(c.PreviousFaction);
        Assert.Null(c.PreviousRealm);
        Assert.True(c.WasListed);
        Assert.False(settings.HasPendingRemovals);
    }

    private sealed class OkHandler : HttpMessageHandler
    {
        public string LastPost { get; private set; } = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Post)
            {
                LastPost = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true}", System.Text.Encoding.UTF8, "application/json") };
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
        }
    }
}

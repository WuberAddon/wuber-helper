using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace WuberHelper.Core.Tests;

/// <summary>The RP-PvP realm types from the saved file to the send, the list and the game's data file. Names are made up.</summary>
public sealed class RpPvpTests
{
    private const long Now = 1766500000;
    private static readonly IReadOnlyDictionary<(string Realm, string Faction), RealmList> NoLists = new Dictionary<(string Realm, string Faction), RealmList>();

    public static TheoryData<string> Types => new() { "EU-RPPvP", "US-RPPvP" };

    private static CharacterChoice Choice(string name, string realm, string role = "d") =>
        new() { Name = name, Realm = realm, RealmPicked = true, Faction = "H", Role = role, Ticked = true };

    /// <summary>A list service that knows the given realm types: it stores what it knows and, like the real one, says nothing about the rest.</summary>
    private sealed class Service(params string[] knows) : HttpMessageHandler
    {
        public HashSet<string> Knows { get; } = new(knows);
        public List<JsonElement> Sends { get; } = new();
        public bool PlainNotFound { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post)
            {
                Sends.Add(JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)).RootElement.Clone());
                return Json(HttpStatusCode.OK, """{"ok":true}""");
            }
            string[] parts = path.Split('/');
            if (parts.Length == 5 && parts[2] == "list" && Knows.Contains(parts[3]))
                return Json(HttpStatusCode.OK, $$"""{"v":1,"made":{{Now}},"realm":"{{parts[3]}}","faction":"{{parts[4][..^5]}}","names":[["Wyn Tallowmere","d",{{Now - 60}},3]]}""");
            return PlainNotFound ? new HttpResponseMessage(HttpStatusCode.NotFound) : Json(HttpStatusCode.NotFound, """{"ok":false,"why":"not_found"}""");
        }

        public string[] LastRealms() => Sends[^1].GetProperty("chars").EnumerateArray().Select(c => c.GetProperty("realm").GetString()!).ToArray();

        private static HttpResponseMessage Json(HttpStatusCode code, string json) =>
            new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private sealed class Rig : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "wh-rppvp-" + Guid.NewGuid().ToString("N"));
        public string SettingsPath => Path.Combine(Root, "settings.json");
        public string DataFile => Path.Combine(Root, "Interface", "AddOns", "WuberHelper", "Data.lua");
        public Engine Engine { get; }
        private readonly ListClient _client;
        private readonly HelperSettings _settings;

        public Rig(Service service, HelperSettings settings)
        {
            Directory.CreateDirectory(Root);
            _settings = settings;
            _client = new ListClient(service, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
            Engine = new Engine(settings, _client, new SendLog(Path.Combine(Root, "sent.log")), SettingsPath, () => DateTimeOffset.FromUnixTimeSeconds(Now));
        }

        /// <summary>One sync with the saved file given, else with one that has every character of the settings as it is there.</summary>
        public Task<bool> Sync(AccountSnapshot? snap = null) => Engine.SyncAsync(
            [snap ?? new AccountSnapshot("ACC", null, _settings.Characters.Select(c => new CharacterRecord(c.Name, c.Realm, ListMe: true, WasDriver: false)).ToList(), [])], Root, 16001);

        public void Dispose()
        {
            _client.Dispose();
            try { Directory.Delete(Root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void RealmTypes_HaveRpPvpBesideRp_InBothRegions() =>
        Assert.Equal(["EU-PvE", "EU-PvP", "EU-RP", "EU-RPPvP", "EU-HC", "US-PvE", "US-PvP", "US-RP", "US-RPPvP", "US-HC"], ListRules.RealmTypes);

    [Theory]
    [MemberData(nameof(Types))]
    public void SavedFile_ToSend_CarriesCharacterSightingChannelAndServer(string type)
    {
        string path = Path.Combine(Path.GetTempPath(), "wh-rppvp-" + Guid.NewGuid().ToString("N") + ".lua");
        File.WriteAllText(path, $$"""
            WuberDB = {
            	["chars"] = { ["pell rowan"] = { ["ruleset"] = "{{type}}", ["faction"] = "H", ["server"] = 7300, ["starter"] = true, ["drive"] = true } },
            	["seenDrivers"] = { ["wyn tallowmere"] = { ["name"] = "Wyn Tallowmere", ["at"] = {{Now - 30}}, ["ruleset"] = "{{type}}" } },
            	["chanCycle"] = { ["worlds"] = { ["{{type}}|H"] = { ["live"] = "WuberNet", ["liveAt"] = {{Now - 30}} } } },
            }
            """);
        try
        {
            AccountSnapshot snap = SavedFileReader.ReadFile(path).Snapshot! with { WrittenAtUtc = DateTimeOffset.FromUnixTimeSeconds(Now - 10).UtcDateTime };
            var settings = new HelperSettings { Install = new string('a', 32), Characters = [new CharacterChoice { Name = "Pell Rowan", Role = "d" }] };
            Assert.True(settings.FillFromFiles(CharacterMerge.Merge([snap])));
            Assert.Equal((type, "H"), (settings.Characters[0].Realm, settings.Characters[0].Faction));
            settings.Characters[0].Ticked = true;

            var held = new Dictionary<(string Realm, string Faction), RealmList> { [(type, "H")] = new(1, Now, type, "H", [new ListEntry("Wyn Tallowmere", "d", Now - 9000, 1)]) };
            SendPayload p = PayloadBuilder.Build(snap, settings, held, DateTimeOffset.FromUnixTimeSeconds(Now));
            Assert.Equal(new PayloadChar("Pell Rowan", type, "H", "d"), Assert.Single(p.Chars));
            Assert.Equal((type, Now - 30), (Assert.Single(p.Seen).Realm, p.Seen[0].At));
            Assert.Equal((type, "WuberNet"), (Assert.Single(p.Channels!).Realm, p.Channels![0].Live));
            Assert.Equal(new PayloadServer(7300, type), Assert.Single(p.Servers!));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [MemberData(nameof(Types))]
    public async Task ListedCharacter_GetsItsList_WrittenWhereTheGameReadsIt(string type)
    {
        var settings = new HelperSettings { Install = new string('a', 32), Characters = [Choice("Pell Rowan", type)] };
        using var rig = new Rig(new Service(type), settings);
        Assert.True(await rig.Sync());

        Assert.True(settings.Characters[0].WasListed);
        Assert.False(rig.Engine.IsListNotOpen(type, "H"));
        string text = File.ReadAllText(rig.DataFile);
        Assert.Contains($"[\"{type}\"] = {{", text, StringComparison.Ordinal);
        Assert.Contains($"\"Wyn Tallowmere|d|{Now - 60}|3\"", text, StringComparison.Ordinal);
        DataFileWriter.EnsureLoadable(text);
        Assert.Equal("Wyn Tallowmere", Assert.Single(DataFileWriter.Read(rig.Root).Lists[(type, "H")].Names).Name);
    }

    [Fact]
    public async Task ServiceWithoutTheRealmType_KeepsTheOtherCharacters_AndTheNewOneWaitsUntilItsListIsThere()
    {
        CharacterChoice mia = Choice("Mia Farwalker", "EU-PvE"), pell = Choice("Pell Rowan", "EU-RPPvP");
        var settings = new HelperSettings { Install = new string('a', 32), Characters = [mia, pell] };
        var service = new Service("EU-PvE");
        using var rig = new Rig(service, settings);

        Assert.True(await rig.Sync());
        Assert.Equal(["EU-PvE", "EU-RPPvP"], service.LastRealms());
        Assert.Equal((true, true, false), (mia.Ticked, mia.WasListed, mia.SentUnconfirmed));
        // Not on any list, so never called listed; still ticked, so it goes along with every send.
        Assert.Equal((true, false, true), (pell.Ticked, pell.WasListed, pell.SentUnconfirmed));
        Assert.True(rig.Engine.IsListNotOpen("EU-RPPvP", "H"));
        Assert.False(rig.Engine.IsListNotOpen("EU-PvE", "H"));
        Assert.False(settings.HasPendingRemovals);
        Assert.Contains("Wyn Tallowmere", File.ReadAllText(rig.DataFile), StringComparison.Ordinal);
        CharacterChoice saved = HelperSettings.Load(rig.SettingsPath).Characters.Single(c => c.Name == "Pell Rowan");
        Assert.Equal((true, false, true), (saved.Ticked, saved.WasListed, saved.SentUnconfirmed));

        service.Knows.Add("EU-RPPvP");
        Assert.True(await rig.Sync());
        Assert.Equal(["EU-PvE", "EU-RPPvP"], service.LastRealms());
        Assert.Equal((true, false), (pell.WasListed, pell.SentUnconfirmed));
        Assert.False(rig.Engine.IsListNotOpen("EU-RPPvP", "H"));
    }

    [Fact]
    public async Task A404ThatIsNotTheServicesOwnAnswer_ChangesNothing()
    {
        CharacterChoice mia = Choice("Mia Farwalker", "EU-PvE");
        using var rig = new Rig(new Service { PlainNotFound = true }, new HelperSettings { Install = new string('a', 32), Characters = [mia] });
        await rig.Sync();
        Assert.Equal((true, false), (mia.WasListed, mia.SentUnconfirmed));
        Assert.False(rig.Engine.IsListNotOpen("EU-PvE", "H"));
    }

    [Fact]
    public async Task CharacterPickedAsRpForWantOfRpPvp_MovesWithOneSend()
    {
        CharacterChoice pell = Choice("Pell Rowan", "EU-RP");
        pell.WasListed = true;
        var settings = new HelperSettings { Install = new string('a', 32), Characters = [pell] };
        var snap = new AccountSnapshot("ACC", null, [new CharacterRecord("Pell Rowan", "EU-RPPvP", ListMe: true, WasDriver: true, Faction: "H")], []);

        // The new version alone moves nothing: the pick is the player's.
        SendPayload before = PayloadBuilder.Build([snap], settings, NoLists);
        Assert.False(settings.FillFromFiles(CharacterMerge.Merge([snap])));
        Assert.Equal("EU-RP", Assert.Single(before.Chars).Realm);
        Assert.Empty(before.Off);

        pell.ChangeRealm("EU-RPPvP");
        var service = new Service("EU-RP", "EU-RPPvP");
        using var rig = new Rig(service, settings);
        Assert.True(await rig.Sync(snap));
        Assert.Equal(["EU-RPPvP"], service.LastRealms());
        Assert.Equal("EU-RP", Assert.Single(service.Sends[^1].GetProperty("off").EnumerateArray()).GetProperty("realm").GetString());
        Assert.Null(pell.PreviousFaction);
        Assert.True(pell.WasListed);
    }

    [Fact]
    public async Task CharactersOnEveryRealmTypeAndSide_GetEveryList()
    {
        var settings = new HelperSettings { Install = new string('a', 32) };
        foreach (string realm in ListRules.RealmTypes)
            foreach (string side in ListRules.Factions)
                settings.Characters.Add(new CharacterChoice { Name = "Mia Farwalker", Realm = realm, RealmPicked = true, Faction = side, Role = "r", Ticked = true });
        using var rig = new Rig(new Service([.. ListRules.RealmTypes]), settings);
        Assert.True(await rig.Sync());
        Assert.Equal(20, rig.Engine.HeldLists.Count);
        Assert.Equal(20, DataFileWriter.Read(rig.Root).Lists.Count);
    }

    [Fact]
    public void ServerTable_KeepsRpPvpServers() =>
        Assert.Equal(new SortedDictionary<int, string> { [7300] = "EU-RPPvP", [7301] = "US-RPPvP" },
            ListClient.ParseServers("""{"v":1,"made":1,"servers":{"7300":"EU-RPPvP","7301":"US-RPPvP","7302":"EU-RP-PvP"}}"""));
}

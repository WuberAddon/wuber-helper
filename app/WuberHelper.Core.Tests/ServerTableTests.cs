using System.Net;
using System.Text;
using System.Text.Json;
using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Core.Tests;

/// <summary>Helper 1.1.5: the public server table (server id to realm type), sent from and written to Data.lua.</summary>
public class ServerTableTests
{
    private static AccountSnapshot Snap(params CharacterRecord[] chars) => new("ACC", "EU-PvE", chars, []);
    private static CharacterRecord Rec(string name, long? server, string realm = "EU-PvE") => new(name, realm, ListMe: false, WasDriver: false, ServerId: server);
    private static CharacterChoice Pick(string name, string realm) => new() { Name = name, Realm = realm, RealmPicked = true, Faction = "H", Role = "r" };
    private static HelperSettings Settings(params CharacterChoice[] chars) => new() { Install = new string('a', 32), Characters = [.. chars] };
    private static readonly Dictionary<(string Realm, string Faction), RealmList> NoLists = new();

    private static SendPayload Build(AccountSnapshot snap, HelperSettings settings) => PayloadBuilder.Build(snap, settings, NoLists);

    [Fact]
    public void Payload_JoinsTheConfirmedRealmTypeToTheServerIdByName()
    {
        SendPayload p = Build(Snap(Rec("Mia Farwalker", 7001, "unknown"), Rec("Dan Oakhollow", 6939, "unknown")),
            Settings(Pick("mia farwalker", "EU-PvP"), Pick("Dan Oakhollow", "EU-PvE")));
        Assert.Equal([new PayloadServer(6939, "EU-PvE"), new PayloadServer(7001, "EU-PvP")], p.Servers);
        Assert.Contains("\"servers\":[{\"id\":6939,\"realm\":\"EU-PvE\"},{\"id\":7001,\"realm\":\"EU-PvP\"}]", PayloadBuilder.Serialize(p));
    }

    [Fact]
    public void Payload_LeavesServersOutWhenThereIsNothingToSay()
    {
        SendPayload none = Build(Snap(Rec("Mia Farwalker", null)), Settings(Pick("Mia Farwalker", "EU-PvE")));
        Assert.Null(none.Servers);
        Assert.DoesNotContain("servers", PayloadBuilder.Serialize(none));
        // No realm type picked, and an id out of range.
        SendPayload bad = Build(Snap(Rec("Mia Farwalker", 5), Rec("Dan Oakhollow", 10_000_000)), Settings(new CharacterChoice { Name = "Mia Farwalker", Faction = "H", Role = "r" }, Pick("Dan Oakhollow", "EU-PvE")));
        Assert.Null(bad.Servers);
    }

    [Fact]
    public void Payload_SkipsANameWithTwoServerIds_AndAServerIdWithTwoRealmTypes()
    {
        // Mia is on server 1 as an EU-PvE character and on 3 as an EU-PvP one: her name has two ids, so neither is sent.
        // Server 2 would get EU-PvE from Dan and EU-PvP from Una: neither is sent.
        AccountSnapshot a = Snap(Rec("Mia Farwalker", 1, "EU-PvE"), Rec("Mia Farwalker", 3, "EU-PvP"), Rec("Dan Oakhollow", 2), Rec("Una Unticked", 2));
        SendPayload p = Build(a, Settings(Pick("Mia Farwalker", "EU-PvE"), Pick("Dan Oakhollow", "EU-PvE"), Pick("Una Unticked", "EU-PvP")));
        Assert.Null(p.Servers);
        SendPayload q = Build(Snap(Rec("Dan Oakhollow", 2), Rec("Una Unticked", 2)), Settings(Pick("Dan Oakhollow", "EU-PvE"), Pick("Una Unticked", "EU-PvE")));
        Assert.Equal([new PayloadServer(2, "EU-PvE")], q.Servers);
    }

    [Fact]
    public void Payload_SendsAtMostSixteen_AndKeepsThemWhenTheyFit()
    {
        var chars = Enumerable.Range(1, 20).Select(i => Rec($"Char Number{(char)('a' + i)}", 100 + i)).ToArray();
        var picks = chars.Select(c => Pick(c.Name, "EU-PvE")).ToArray();
        SendPayload p = Build(Snap(chars), Settings(picks));
        Assert.Equal(16, p.Servers!.Count);
        Assert.Equal(101, p.Servers[0].Id);
        var (fitted, json) = PayloadBuilder.FitAndSerialize(p);
        Assert.Equal(16, fitted.Servers!.Count);
        Assert.Contains("\"servers\"", json);
    }

    [Fact]
    public void FitAndSerialize_DropsServersFirstWhenOverTheLimit()
    {
        var servers = Enumerable.Range(1, 16).Select(i => new PayloadServer(i, "EU-PvE")).ToList();
        var chars = Enumerable.Range(0, 50).Select(i => new PayloadChar($"Name {new string((char)('a' + i % 26), 1 + i / 26)}{new string('x', 400)}", "EU-PvE", "H", "d")).ToList();
        var big = new SendPayload(1, new string('a', 32), chars, [], [], null, servers);
        var (fitted, json) = PayloadBuilder.FitAndSerialize(big);
        Assert.True(Encoding.UTF8.GetByteCount(json) <= PayloadBuilder.MaxPayloadBytes);
        Assert.Null(fitted.Servers);
        Assert.DoesNotContain("servers", json);
    }

    private static string TempGame()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wh-servers-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Writer_WritesOneServersLine_AndLeavesTheOtherBlocksAlone()
    {
        var list = new RealmList(1, 100, "EU-PvE", "H", [new ListEntry("Dan Driver", "d", 90, 0)], new Dictionary<string, string> { ["Dan Driver"] = "0f0000L" }, new ChannelNews("WuberNet", ["wuberrideh"], 80));
        var lists = new Dictionary<(string Realm, string Faction), RealmList> { [("EU-PvE", "H")] = list };
        string game = TempGame();
        try
        {
            DataFileWriter.Write(game, 16001, lists, [("EU-PvE", "H")], checkedUnixSeconds: 5);
            string without = File.ReadAllText(Path.Combine(game, "Interface", "AddOns", "WuberHelper", "Data.lua"));
            Assert.DoesNotContain("servers", without);

            DataFileWriter.Write(game, 16001, lists, [("EU-PvE", "H")], checkedUnixSeconds: 5, servers: new SortedDictionary<int, string> { [7001] = "EU-PvP", [6939] = "EU-PvE" });
            string with = File.ReadAllText(Path.Combine(game, "Interface", "AddOns", "WuberHelper", "Data.lua"));
            Assert.Equal(1, with.Split('\n').Count(l => l.Contains("servers")));
            Assert.Contains("\n  servers = { [6939] = \"EU-PvE\", [7001] = \"EU-PvP\" },\n}", with);
            Assert.Equal(without, with.Replace("  servers = { [6939] = \"EU-PvE\", [7001] = \"EU-PvP\" },\n", ""));

            (var read, _) = DataFileWriter.Read(game);
            RealmList back = read[("EU-PvE", "H")];
            Assert.Equal("Dan Driver", back.Names.Single().Name);
            Assert.Equal("0f0000L", back.Hours!["Dan Driver"]);
            Assert.Equal("WuberNet", back.Channels!.Live);
            Assert.Equal(100, back.Made);
            Assert.Equal(new SortedDictionary<int, string> { [6939] = "EU-PvE", [7001] = "EU-PvP" }, DataFileWriter.ReadServers(game));
        }
        finally { Directory.Delete(game, true); }
    }

    [Fact]
    public void Writer_WritesNoLineForAnEmptyTable_AndDropsBadEntries()
    {
        string game = TempGame();
        try
        {
            string path = Path.Combine(game, "Interface", "AddOns", "WuberHelper", "Data.lua");
            DataFileWriter.Write(game, 16001, NoLists, [], servers: new SortedDictionary<int, string>());
            Assert.DoesNotContain("servers", File.ReadAllText(path));
            DataFileWriter.Write(game, 16001, NoLists, [], servers: new SortedDictionary<int, string> { [0] = "EU-PvE", [5] = "Mars", [9] = "US-HC", [10_000_000] = "EU-PvE" });
            Assert.Contains("  servers = { [9] = \"US-HC\" },\n", File.ReadAllText(path));
            var many = new SortedDictionary<int, string>();
            for (int i = 1; i <= 600; i++) many[i] = "EU-PvE";
            DataFileWriter.Write(game, 16001, NoLists, [], servers: many);
            Assert.Equal(500, DataFileWriter.ReadServers(game).Count);
        }
        finally { Directory.Delete(game, true); }
    }

    [Fact]
    public void Client_ParsesTheTable_AndIgnoresAnythingElse()
    {
        var t = ListClient.ParseServers("{\"v\":1,\"made\":5,\"servers\":{\"7001\":\"EU-PvP\",\"6939\":\"EU-PvE\",\"0\":\"EU-PvE\",\"x\":\"EU-PvE\",\"8\":\"Mars\",\"9\":4}}");
        Assert.Equal(new SortedDictionary<int, string> { [6939] = "EU-PvE", [7001] = "EU-PvP" }, t);
        Assert.Null(ListClient.ParseServers("{\"v\":2,\"servers\":{}}"));
        Assert.Null(ListClient.ParseServers("nonsense"));
        Assert.Null(ListClient.ParseServers("{\"v\":1}"));
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Urls { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Urls.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(answer(request));
        }
    }

    [Fact]
    public async Task Engine_AsksOncePerSixHours_KeepsTheOldTableOnAFailure_AndWritesTheLine()
    {
        DateTimeOffset now = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
        bool fail = false;
        var handler = new Handler(req => req.RequestUri!.AbsolutePath == "/v1/servers"
            ? (fail ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"v\":1,\"made\":1,\"servers\":{\"6939\":\"EU-PvE\"}}") })
            : new HttpResponseMessage(HttpStatusCode.NotFound));
        string game = TempGame();
        try
        {
            using var client = new ListClient(handler);
            var engine = new Engine(Settings(), client, new SendLog(Path.Combine(game, "send.log")), clock: () => now);
            await engine.RefreshAsync(game, 16001);
            Assert.Equal("EU-PvE", engine.Servers[6939]);
            Assert.Contains("  servers = { [6939] = \"EU-PvE\" },\n", File.ReadAllText(Path.Combine(game, "Interface", "AddOns", "WuberHelper", "Data.lua")));
            now = now.AddHours(1);
            await engine.RefreshAsync(game, 16001);
            Assert.Equal(1, handler.Urls.Count(u => u == "/v1/servers"));
            now = now.AddHours(6);
            fail = true;
            await engine.RefreshAsync(game, 16001);
            Assert.Equal(2, handler.Urls.Count(u => u == "/v1/servers"));
            Assert.Equal("EU-PvE", engine.Servers[6939]);
        }
        finally { Directory.Delete(game, true); }
    }
}

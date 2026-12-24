using System.Net;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using WuberHelper.Core;
using WuberHelper.RealFolders;
using Xunit;

namespace WuberHelper.Mac.Tests;

public sealed class MacAppTests : IDisposable
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(TestApp));
    private readonly WtfTree _tree = new(gameFolder: "World of Warcraft");
    private readonly FakeService _service = new();

    public void Dispose() => _tree.Dispose();

    private static class TestApp
    {
        public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<TrayApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
    }

    private sealed class FakeService : HttpMessageHandler
    {
        public List<JsonElement> Sent { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            if (req.Method != HttpMethod.Post) return new HttpResponseMessage(HttpStatusCode.NotFound);
            Sent.Add(JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct)).RootElement.Clone());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"ok":true}""") };
        }
    }

    private static string[] Names(JsonElement sent, string key) =>
        sent.TryGetProperty(key, out JsonElement a) ? a.EnumerateArray().Select(e => e.GetProperty("name").GetString()!).ToArray() : [];

    private CoreEngineAdapter Engine()
    {
        _tree.Account("A", SavedLua.Text([new SavedChar("ivo brightwater", "EU-PvE"), new SavedChar("mira stonehand", "EU-PvE")]));
        string settingsPath = Path.Combine(_tree.Root, "settings.json");
        HelperSettings settings = HelperSettings.Load(settingsPath);
        var http = new ListClient(_service, helperVersion: "test");
        var log = new SendLog(Path.Combine(_tree.Root, "sent.log"));
        return new CoreEngineAdapter(settings, http, new Engine(settings, http, log, settingsPath), Find(), settingsPath, _ => Find(), log);
    }

    private GameInstallInfo Find() => GameFolders.Find(_tree.GameRoot, () => null, _tree.NoGameHere);

    private static Task OnUi(Func<Task> body) => Session.Dispatch(async () => { await body(); return true; }, CancellationToken.None);

    private static async Task Settle()
    {
        for (int i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
    }

    private static MainWindow Open(CoreEngineAdapter e, bool confirm = true) =>
        new(e, new LoginItem("/nonexistent/agent.plist", "/x"), _ => { }, () => { }) { ConfirmClicker = _ => Task.FromResult(confirm), ConfirmForget = () => Task.FromResult(confirm) };

    [Fact]
    public Task Setup_SendsNothingBeforeJoin_ThenOnlyTheTickedCharacter() => OnUi(async () =>
    {
        using CoreEngineAdapter e = Engine();
        bool joined = false;
        var w = new FirstRunWindow(e, () => joined = true);
        w.Show();
        List<FirstRunWindow.CharRow> rows = w.Rows.Where(r => r.Tick.IsEnabled && r.Realm is not null).ToList();
        Assert.True(rows.Count >= 2, "the fixture needs two characters that can be listed");
        foreach (FirstRunWindow.CharRow r in w.Rows) r.Tick.IsChecked = false;
        rows[0].Tick.IsChecked = true;
        rows[0].Side.SelectedIndex = 0;

        await w.JoinAsync();
        Assert.True(w.PickNote.IsVisible);
        Assert.False(joined);
        Assert.Empty(_service.Sent);

        rows[0].Realm!.SelectedItem = "EU-PvE";
        rows[0].Side.SelectedItem = "Horde";
        await w.JoinAsync();
        Assert.True(joined);
        Assert.Equal([rows[0].Record.Name], Names(Assert.Single(_service.Sent), "chars"));
        w.Close();
    });

    [Fact]
    public Task MainWindow_UntickTakesTheNameOff_AndPauseSendsNothing() => OnUi(async () =>
    {
        using CoreEngineAdapter e = Engine();
        string name = CharacterMerge.Merge(e.ReadSnapshots()).First(c => c.ListMe).Name;
        e.Settings.Characters.Add(new CharacterChoice { Name = name, Realm = "EU-PvE", RealmPicked = true, Faction = "H", Role = "r" });
        MainWindow w = Open(e);
        w.Show();

        w.Boxes[name].Tick.IsChecked = true;
        await Settle();
        Assert.Equal([name], Names(_service.Sent[^1], "chars"));
        Assert.Equal("On the list", w.Shown.Single(r => r.Name == name).Status);

        w.Pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        int sent = _service.Sent.Count;
        w.Boxes[name].Tick.IsChecked = false;
        await Settle();
        Assert.Equal(sent, _service.Sent.Count);
        Assert.Equal("Waiting to send", w.Shown.Single(r => r.Name == name).Status);

        w.Pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Settle();
        Assert.Equal([name], Names(_service.Sent[^1], "off"));
        Assert.Empty(Names(_service.Sent[^1], "chars"));
        w.Close();
    });

    [Fact]
    public Task MainWindow_ClickerNeedsAYes_AndSideChangeIsSaved() => OnUi(async () =>
    {
        using CoreEngineAdapter e = Engine();
        string name = CharacterMerge.Merge(e.ReadSnapshots()).First(c => c.ListMe).Name;
        var c = new CharacterChoice { Name = name, Realm = "EU-PvE", RealmPicked = true, Faction = "H", Role = "r", Ticked = true, WasListed = true };
        e.Settings.Characters.Add(c);
        MainWindow w = Open(e, confirm: false);
        w.Show();

        w.Boxes[name].Role.SelectedIndex = 2;
        await Settle();
        Assert.Equal("r", c.Role);
        Assert.Equal(1, w.Boxes[name].Role.SelectedIndex);

        w.Boxes[name].Side.SelectedItem = "Alliance";
        await Settle();
        Assert.Equal(("A", "H"), (c.Faction, c.PreviousFaction));
        Assert.Contains("\"Faction\": \"A\"", File.ReadAllText(Path.Combine(_tree.Root, "settings.json")));

        w.Forget.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Settle();
        Assert.True(c.Ticked);
        w.Close();
    });

    [Fact]
    public void LoginItem_WritesAValidAgent_AndRefusesATemporaryPath()
    {
        string plist = Path.Combine(_tree.Root, "agents", "a.plist");
        var item = new LoginItem(plist, "/Applications/A & B.app/Contents/MacOS/WuberHelper");
        item.SetEnabled(true);
        Assert.True(item.IsEnabled());
        Assert.Contains("A &amp; B.app", System.Xml.Linq.XDocument.Load(plist).ToString());
        item.SetEnabled(false);
        Assert.False(item.IsEnabled());

        new LoginItem(plist, "/private/var/folders/x/AppTranslocation/y/WuberHelper").SetEnabled(true);
        Assert.False(File.Exists(plist));
    }

    [Theory]
    [InlineData("World of Warcraft", true)]
    [InlineData("World of Warcraft Classic", true)]
    [InlineData("World of Warcraft Launcher", false)]
    [InlineData("WowUp", false)]
    public void MacGameNames(string name, bool game) => Assert.Equal(game, GameProcess.IsGameName(name));

    [Fact]
    public void AccountFolderThatIsASymbolicLink_IsReadOnce()
    {
        using CoreEngineAdapter e = Engine();
        Directory.CreateSymbolicLink(_tree.AccountDir("B"), _tree.AccountDir("A"));
        Assert.Single(Find().SavedFiles);
    }

    [Fact]
    public async Task SavedFile_ReplacedByTheGame_IsNoticed()
    {
        string file = Path.Combine(_tree.Root, "Wuber.lua");
        File.WriteAllText(file, "old");
        using var watcher = new SavedFileWatcher([file], settleMilliseconds: 50);
        var seen = new TaskCompletionSource<string>();
        watcher.FileChanged += p => seen.TrySetResult(p);
        await Task.Delay(300);
        File.WriteAllText(file + ".new", "new");
        File.Move(file + ".new", file, overwrite: true);
        Assert.Equal(file, await seen.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }
}

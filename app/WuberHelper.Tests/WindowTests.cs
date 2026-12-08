using System.Drawing;
using System.Windows.Forms;
using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Tests;

public sealed class WindowTests
{
    private sealed class FakeEngine(HelperSettings settings, GameInstallInfo gameInfo, IReadOnlyList<AccountSnapshot> snapshots) : IHelperEngine
    {
        public int SyncCount { get; private set; }
        public int ForgetCount { get; private set; }
        public HelperSettings Settings { get; } = settings;
        public GameInstallInfo GameInfo { get; } = gameInfo;
        public Dictionary<(string Realm, string Faction), RealmList> MutableHeldLists { get; } = new();
        public List<string> MutableSendLog { get; } = new();
        public IReadOnlyDictionary<(string Realm, string Faction), RealmList> HeldLists => MutableHeldLists;
        public DateTimeOffset? LastFetchedAt => null;
        public IReadOnlyList<string> ReadSendLog() => MutableSendLog;
        public void SetPaused(bool paused) => Settings.Paused = paused;
        public Task<bool> SyncAsync(CancellationToken ct = default) { SyncCount++; return Task.FromResult(true); }
        public Task<bool> RefreshAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<ApiResponse> ForgetAsync(CancellationToken ct = default) { ForgetCount++; return Task.FromResult(new ApiResponse(true, 200, null)); }
        public void UpdateGameFolder(string? folder) { }
        public IReadOnlyList<AccountSnapshot> ReadSnapshots() => snapshots;
        public void SaveSettings() { }
    }

    private sealed class FakeStartupRegistry : IStartupRegistry
    {
        public Dictionary<string, string> HkcuRunValues { get; } = new(StringComparer.Ordinal);
        public bool IsEnabled() => HkcuRunValues.ContainsKey("WuberHelper");
        public void SetEnabled(bool enabled)
        {
            if (enabled) HkcuRunValues["WuberHelper"] = "\"WuberHelper.exe\"";
            else HkcuRunValues.Remove("WuberHelper");
        }
    }

    private static void RunSta(Action action)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            Application.EnableVisualStyles();
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new AggregateException(error);
    }

    private static void ShowOffScreen(Form form)
    {
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-20000, -20000);
        form.ShowInTaskbar = false;
        form.Show();
    }

    private static FakeEngine CreateFirstRunEngine()
    {
        var settings = new HelperSettings { Install = new string('a', 32) };
        var game = new GameInstallInfo(true, Path.Combine(Path.GetTempPath(), "wow-fixture", "_forever_"), "2.6.1", 16001, Array.Empty<string>(), null);
        var snap = new AccountSnapshot("ACC1", "EU-PvE", [
            new CharacterRecord("Mia Farwalker", "EU-PvE", true, true),
            new CharacterRecord("Dan Oakhollow", "EU-PvE", true, false),
            new CharacterRecord("Hidden Bob", "EU-PvE", false, true)
        ], Array.Empty<DriverSighting>());
        return new FakeEngine(settings, game, [snap]);
    }

    [Fact]
    public void FirstRun_JoinNotPressedSendsNothing_PressedSendsOnce()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            using var form = new FirstRunWindow(engine);
            ShowOffScreen(form);
            Assert.Equal(0, engine.SyncCount);
            form.joinButton.PerformClick();
            Application.DoEvents();
            Assert.Equal(1, engine.SyncCount);
        });
    }

    [Fact]
    public void FirstRun_ListMeOffDisabled_ListMeOnEnabled()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            using var form = new FirstRunWindow(engine);
            ShowOffScreen(form);

            CheckBox? driverBox = form.GetCharacterCheckBox("Mia Farwalker");
            CheckBox? riderBox = form.GetCharacterCheckBox("Dan Oakhollow");
            CheckBox? offBox = form.GetCharacterCheckBox("Hidden Bob");

            Assert.NotNull(driverBox);
            Assert.True(driverBox!.Enabled);
            Assert.True(driverBox.Checked);

            Assert.NotNull(riderBox);
            Assert.True(riderBox!.Enabled);
            Assert.False(riderBox.Checked);

            Assert.NotNull(offBox);
            Assert.False(offBox!.Enabled);
            Assert.False(offBox.Checked);
        });
    }

    [Fact]
    public void MainWindow_PauseTogglesEngineAndButtonText()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            var reg = new FakeStartupRegistry();
            using var form = new MainWindow(engine, reg);
            ShowOffScreen(form);

            Assert.False(engine.Settings.Paused);
            Assert.Equal("Pause", form.pauseButton.Text);

            form.pauseButton.PerformClick();
            Assert.True(engine.Settings.Paused);
            Assert.Equal("Resume", form.pauseButton.Text);

            form.pauseButton.PerformClick();
            Assert.False(engine.Settings.Paused);
            Assert.Equal("Pause", form.pauseButton.Text);
        });
    }

    [Fact]
    public void MainWindow_ForgetChecksConfirmationBothWays()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            var reg = new FakeStartupRegistry();
            bool answer = false;
            using var form = new MainWindow(engine, reg, _ => answer);
            ShowOffScreen(form);

            form.forgetButton.PerformClick();
            Application.DoEvents();
            Assert.Equal(0, engine.ForgetCount);

            answer = true;
            form.forgetButton.PerformClick();
            Application.DoEvents();
            Assert.Equal(1, engine.ForgetCount);
        });
    }

    [Fact]
    public void MainWindow_StartWithWindowsOffByDefault_TogglesSingleHkcuValue()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            var reg = new FakeStartupRegistry();
            using var form = new MainWindow(engine, reg);
            ShowOffScreen(form);

            Assert.False(form.startWithWindowsCheckBox.Checked);
            Assert.Empty(reg.HkcuRunValues);

            form.startWithWindowsCheckBox.Checked = true;
            Assert.True(reg.IsEnabled());
            Assert.Single(reg.HkcuRunValues);

            form.startWithWindowsCheckBox.Checked = false;
            Assert.False(reg.IsEnabled());
            Assert.Empty(reg.HkcuRunValues);
        });
    }

    [Fact]
    public void MainWindow_PluralsAndLastSentExactText()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            var reg = new FakeStartupRegistry();
            engine.MutableHeldLists[("EU-PvE", "H")] = new RealmList(1, 1765093320, "EU-PvE", "H", [
                new("Mia Farwalker", "d", 1765091400, 3),
                new("Dan Oakhollow", "r", 0, 0),
                new("Zed Clicker", "c", 0, 0)
            ]);

            using var form = new MainWindow(engine, reg);
            ShowOffScreen(form);

            Assert.Equal("Nothing sent yet.", form.GetSentText());
            Assert.Contains("EU-PvE Horde: 1 driver, 1 rider, 1 clicker", form.GetListSummaryText());

            engine.MutableHeldLists[("EU-PvE", "H")] = new RealmList(1, 1765093320, "EU-PvE", "H", [
                new("Mia Farwalker", "d", 1765091400, 3),
                new("Tia Stonepath", "d", 1765091000, 1),
                new("Dan Oakhollow", "r", 0, 0),
                new("Ben Rider", "r", 0, 0),
                new("Sam Rider", "r", 0, 0),
                new("Zed Clicker", "c", 0, 0),
                new("Kay Clicker", "c", 0, 0)
            ]);
            DateTimeOffset dt1 = new(2026, 12, 8, 1, 9, 0, TimeSpan.Zero);
            engine.MutableSendLog.Add($"{dt1:yyyy-MM-ddTHH:mm:ssZ}\t200\t{{\"chars\":[{{}}],\"seen\":[{{}}]}}");
            form.RefreshView();

            Assert.Contains("EU-PvE Horde: 2 drivers, 3 riders, 2 clickers", form.GetListSummaryText());
            Assert.Equal($"Last sent at {dt1.LocalDateTime:HH:mm}: 1 of your names, 1 driver you heard who is on the list", form.GetSentText());

            DateTimeOffset dt2 = new(2026, 12, 8, 2, 15, 0, TimeSpan.Zero);
            engine.MutableSendLog.Add($"{dt2:yyyy-MM-ddTHH:mm:ssZ}\t200\t{{\"chars\":[{{}},{{}}],\"seen\":[{{}},{{}},{{}}]}}");
            form.RefreshView();

            Assert.Equal($"Last sent at {dt2.LocalDateTime:HH:mm}: 2 of your names, 3 drivers you heard who are on the list", form.GetSentText());
        });
    }

    [Fact]
    public void BothWindows_ListMeOffIsQuoted()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            using var firstRun = new FirstRunWindow(engine);
            ShowOffScreen(firstRun);
            Assert.Equal("Hidden Bob (\"List me\" is off in Wuber)", firstRun.GetCharacterCheckBox("Hidden Bob")!.Text);

            engine.Settings.Characters.Add(new CharacterChoice { Name = "Hidden Bob", Realm = "EU-PvE", Faction = "H", Role = "d" });
            using var main = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(main);
            Assert.Contains("\"List me\" is off in Wuber", main.GetCharacterCheckBox("Hidden Bob")!.Text);
        });
    }
}

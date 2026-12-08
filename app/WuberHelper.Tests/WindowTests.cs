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
        public IReadOnlyDictionary<(string Realm, string Faction), RealmList> HeldLists { get; } = new Dictionary<(string, string), RealmList>();
        public DateTimeOffset? LastFetchedAt => null;
        public IReadOnlyList<string> ReadSendLog() => Array.Empty<string>();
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
            if (enabled) HkcuRunValues["WuberHelper"] = "\"C:\\WuberHelper.exe\"";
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
        var game = new GameInstallInfo(true, @"C:\WoW\_forever_", "2.6.1", 16001, Array.Empty<string>(), null);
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
}

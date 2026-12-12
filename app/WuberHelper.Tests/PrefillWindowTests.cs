using System.Drawing;
using System.Windows.Forms;
using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Tests;

/// <summary>
/// Setup and the main window start on what the saved files say about a character (the side and realm type a newer
/// Wuber saves); the player can still change both. All names are made up.
/// </summary>
[Collection("Windows")]
public sealed class PrefillWindowTests
{
    private const string Unknown = AccountSnapshot.UnknownRealmType;

    private sealed class FakeEngine(HelperSettings settings, IReadOnlyList<AccountSnapshot> snapshots) : IHelperEngine
    {
        public int SyncCount { get; private set; }
        public int SaveCount { get; private set; }
        public HelperSettings Settings { get; } = settings;
        public GameInstallInfo GameInfo { get; } = new(true, Path.Combine(Path.GetTempPath(), "wow-fixture", "_forever_"), "2.6.5", 16001, Array.Empty<string>(), null);
        public IReadOnlyDictionary<(string Realm, string Faction), RealmList> HeldLists { get; } = new Dictionary<(string Realm, string Faction), RealmList>();
        public DateTimeOffset? LastFetchedAt => null;
        public IReadOnlyList<string> ReadSendLog() => Array.Empty<string>();
        public void SetPaused(bool paused) => Settings.Paused = paused;
        public Task<bool> SyncAsync(CancellationToken ct = default) { SyncCount++; return Task.FromResult(true); }
        public Task<bool> RefreshAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<ApiResponse> ForgetAsync(CancellationToken ct = default) => Task.FromResult(new ApiResponse(true, 200, null));
        public void UpdateGameFolder(string? folder) { }
        public IReadOnlyList<AccountSnapshot> ReadSnapshots() => snapshots;
        public void SaveSettings() => SaveCount++;
    }

    private sealed class NoStartup : IStartupRegistry
    {
        public bool IsEnabled() => false;
        public void SetEnabled(bool enabled) { }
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

    private static CharacterRecord Char(string name, string realm, string? side = null, long? server = null, bool wasDriver = false) =>
        new(name, realm, ListMe: true, WasDriver: wasDriver, IsCrew: false, Faction: side, ServerId: server);

    // Two account folders: the first names its realm, the second names none (build 71037) but is on the same server id.
    private static FakeEngine Engine(params CharacterChoice[] saved)
    {
        var first = new AccountSnapshot("12345#1", null, [
            Char("Ivo Brightwater", "EU-PvP", "H", 7100, wasDriver: true),
            Char("Mara Stillwind", "EU-PvP", "A", 7100)
        ], Array.Empty<DriverSighting>());
        var second = new AccountSnapshot("12345#2", null, [
            Char("Lena Duskmoor", Unknown, "A", 7100),   // realm type known through the server id
            Char("Kael Ironbrook", Unknown, "H", 7200),  // a server id nobody names: realm type still to pick
            Char("Pan Neutral", "EU-PvP", null, 7100),   // no side yet
            Char("Oren Ashfield", Unknown)               // an older Wuber wrote this one: nothing known
        ], Array.Empty<DriverSighting>());
        return new FakeEngine(new HelperSettings { Install = new string('a', 32), Characters = saved.ToList() }, [first, second]);
    }

    [Fact]
    public void FirstRun_BoxesStartOnWhatTheSavedFileSays_PickOneWhereItSaysNothing()
    {
        RunSta(() =>
        {
            using var form = new FirstRunWindow(Engine());
            ShowOffScreen(form);

            (string, string) Shown(string name) =>
                ((string)form.GetCharacterRealmComboBox(name)!.SelectedItem!, (string)form.GetCharacterSideComboBox(name)!.SelectedItem!);

            Assert.Equal(("EU-PvP", "Horde"), Shown("Ivo Brightwater"));
            Assert.Equal(("EU-PvP", "Alliance"), Shown("Mara Stillwind"));
            Assert.Equal(("EU-PvP", "Alliance"), Shown("Lena Duskmoor"));
            Assert.Equal(("Pick one", "Horde"), Shown("Kael Ironbrook"));
            Assert.Equal(("EU-PvP", "Pick one"), Shown("Pan Neutral"));
            Assert.Equal(("Pick one", "Pick one"), Shown("Oren Ashfield"));
            // every box can still be changed
            foreach (string name in new[] { "Ivo Brightwater", "Lena Duskmoor", "Kael Ironbrook", "Pan Neutral", "Oren Ashfield" })
            {
                Assert.True(form.GetCharacterRealmComboBox(name)!.Enabled);
                Assert.True(form.GetCharacterSideComboBox(name)!.Enabled);
                Assert.Contains("Horde", form.GetCharacterSideComboBox(name)!.Items.Cast<string>());
                Assert.Contains("Alliance", form.GetCharacterSideComboBox(name)!.Items.Cast<string>());
            }
        });
    }

    [Fact]
    public void FirstRun_Join_NeedsNoPickForACharacterTheFileKnows_AndStillAsksForTheRest()
    {
        RunSta(() =>
        {
            FakeEngine engine = Engine();
            using var form = new FirstRunWindow(engine);
            ShowOffScreen(form);

            // Ivo is a driver, so ticked from the start; tick Lena (known through the server id) and Kael (realm type unknown).
            Assert.True(form.GetCharacterCheckBox("Ivo Brightwater")!.Checked);
            form.GetCharacterCheckBox("Lena Duskmoor")!.Checked = true;
            form.GetCharacterCheckBox("Kael Ironbrook")!.Checked = true;
            form.joinButton.PerformClick();
            Application.DoEvents();
            Assert.Empty(engine.Settings.Characters);
            Assert.True(form.pickNoteLabel.Visible);
            Assert.Contains("Kael Ironbrook", form.pickNoteLabel.Text);
            Assert.DoesNotContain("Ivo Brightwater", form.pickNoteLabel.Text);
            Assert.DoesNotContain("Lena Duskmoor", form.pickNoteLabel.Text);

            form.GetCharacterCheckBox("Kael Ironbrook")!.Checked = false;
            form.joinButton.PerformClick();
            Application.DoEvents();
            Assert.Equal(1, engine.SyncCount);
            Dictionary<string, CharacterChoice> saved = engine.Settings.Characters.ToDictionary(c => c.Name);
            Assert.Equal(("EU-PvP", "H", "d", true), (saved["Ivo Brightwater"].Realm, saved["Ivo Brightwater"].Faction, saved["Ivo Brightwater"].Role, saved["Ivo Brightwater"].Ticked));
            Assert.Equal(("EU-PvP", "A", true), (saved["Lena Duskmoor"].Realm, saved["Lena Duskmoor"].Faction, saved["Lena Duskmoor"].Ticked));
            // not ticked: saved with what the file says, to be finished later in the main window
            Assert.Equal(("", "H", false), (saved["Kael Ironbrook"].Realm, saved["Kael Ironbrook"].Faction, saved["Kael Ironbrook"].Ticked));
            Assert.Equal(("EU-PvP", "", false), (saved["Pan Neutral"].Realm, saved["Pan Neutral"].Faction, saved["Pan Neutral"].Ticked));
        });
    }

    [Fact]
    public void FirstRun_ThePlayerCanChangeWhatTheFileSays()
    {
        RunSta(() =>
        {
            FakeEngine engine = Engine();
            using var form = new FirstRunWindow(engine);
            ShowOffScreen(form);

            form.GetCharacterRealmComboBox("Ivo Brightwater")!.SelectedItem = "US-HC";
            form.GetCharacterSideComboBox("Ivo Brightwater")!.SelectedItem = "Alliance";
            form.joinButton.PerformClick();
            Application.DoEvents();

            CharacterChoice ivo = engine.Settings.Characters.Single(c => c.Name == "Ivo Brightwater");
            Assert.Equal(("US-HC", "A", true, true), (ivo.Realm, ivo.Faction, ivo.RealmPicked, ivo.Ticked));
        });
    }

    [Fact]
    public void MainWindow_CharacterSetupMissed_WhoseRealmTypeAndSideTheFileSays_CanBeTickedAtOnce_AndIsSaved()
    {
        RunSta(() =>
        {
            FakeEngine engine = Engine(new CharacterChoice { Name = "Ivo Brightwater", Realm = "EU-PvP", Faction = "H", Role = "d", Ticked = true, WasListed = true });
            using var form = new MainWindow(engine, new NoStartup());
            ShowOffScreen(form);

            Assert.DoesNotContain(engine.Settings.Characters, c => c.Name == "Lena Duskmoor"); // shown, not saved yet
            Assert.Equal("EU-PvP", form.GetCharacterRealmComboBox("Lena Duskmoor")!.SelectedItem);
            Assert.Equal("Alliance", form.GetCharacterSideComboBox("Lena Duskmoor")!.SelectedItem);
            Assert.Equal("Not on the list", form.GetCharacterStatusText("Lena Duskmoor"));
            CheckBox lena = form.GetCharacterCheckBox("Lena Duskmoor")!;
            Assert.True(lena.Enabled);
            Assert.False(lena.Checked);

            lena.Checked = true;
            Application.DoEvents();

            CharacterChoice saved = Assert.Single(engine.Settings.Characters, c => c.Name == "Lena Duskmoor");
            Assert.Equal(("EU-PvP", "A", true), (saved.Realm, saved.Faction, saved.Ticked));
            Assert.Equal(1, engine.SyncCount);
            Assert.True(form.GetCharacterCheckBox("Lena Duskmoor")!.Checked);

            // one the file knows only half of still waits for the player
            Assert.Equal("Pick one", form.GetCharacterRealmComboBox("Kael Ironbrook")!.SelectedItem);
            Assert.Equal("Horde", form.GetCharacterSideComboBox("Kael Ironbrook")!.SelectedItem);
            Assert.False(form.GetCharacterCheckBox("Kael Ironbrook")!.Enabled);
            Assert.Equal("Pick realm type and side", form.GetCharacterStatusText("Kael Ironbrook"));
            Assert.Equal("Pick one", form.GetCharacterSideComboBox("Pan Neutral")!.SelectedItem);
            Assert.False(form.GetCharacterCheckBox("Pan Neutral")!.Enabled);
        });
    }

    [Fact]
    public void MainWindow_CharacterLeftUnpickedInSetup_IsFilledInFromTheFile_AndCanStillBeChanged()
    {
        RunSta(() =>
        {
            // Saved by setup before Wuber wrote sides: unticked, nothing picked. A listed character is never touched.
            FakeEngine engine = Engine(
                new CharacterChoice { Name = "Mara Stillwind", Role = "r" },
                new CharacterChoice { Name = "Ivo Brightwater", Realm = "US-PvE", RealmPicked = true, Faction = "A", Role = "d", Ticked = true, WasListed = true });
            using var form = new MainWindow(engine, new NoStartup());
            ShowOffScreen(form);

            CharacterChoice mara = engine.Settings.Characters.Single(c => c.Name == "Mara Stillwind");
            Assert.Equal(("EU-PvP", "A", false), (mara.Realm, mara.Faction, mara.Ticked));
            Assert.True(engine.SaveCount >= 1);
            Assert.Equal("Alliance", form.GetCharacterSideComboBox("Mara Stillwind")!.SelectedItem);
            Assert.True(form.GetCharacterCheckBox("Mara Stillwind")!.Enabled);
            CharacterChoice ivo = engine.Settings.Characters.Single(c => c.Name == "Ivo Brightwater");
            Assert.Equal(("US-PvE", "A", true), (ivo.Realm, ivo.Faction, ivo.Ticked)); // the player's own picks stay
            Assert.Equal(0, engine.SyncCount); // filling in sends nothing

            form.GetCharacterSideComboBox("Mara Stillwind")!.SelectedItem = "Horde";
            Application.DoEvents();
            Assert.Equal("H", engine.Settings.Characters.Single(c => c.Name == "Mara Stillwind").Faction);
            Assert.Equal("Horde", form.GetCharacterSideComboBox("Mara Stillwind")!.SelectedItem);
        });
    }
}

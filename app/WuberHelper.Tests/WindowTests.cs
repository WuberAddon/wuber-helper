using System.Drawing;
using System.Windows.Forms;
using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Tests;

// The window test classes share one collection: windows on two threads at once share fonts and images, and measure wrongly.
[Collection("Windows")]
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
        public DateTimeOffset? MutableLastFetchedAt { get; set; }
        public DateTimeOffset? LastFetchedAt => MutableLastFetchedAt;
        public HashSet<(string Realm, string Faction)> NotOpen { get; } = new();
        public bool IsListNotOpen(string realm, string faction) => NotOpen.Contains((realm, faction));
        public IReadOnlyList<string> ReadSendLog() => MutableSendLog;
        public void SetPaused(bool paused) => Settings.Paused = paused;
        public Task<bool> SyncAsync(CancellationToken ct = default) { SyncCount++; return Task.FromResult(true); }
        public Task<bool> RefreshAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<ApiResponse> ForgetAsync(CancellationToken ct = default) { ForgetCount++; return Task.FromResult(new ApiResponse(true, 200, null)); }
        public void UpdateGameFolder(string? folder) { }
        public IReadOnlyList<AccountSnapshot> ReadSnapshots() => MutableSnapshots;
        public int SaveCount { get; private set; }
        public string? SettingsPath { get; set; }
        public List<AccountSnapshot> MutableSnapshots { get; } = new(snapshots);
        public void SaveSettings()
        {
            SaveCount++;
            if (SettingsPath is not null) Settings.Save(SettingsPath);
        }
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
    public void MainWindow_SideChange_OfCharacterSavedTwiceByAnOlderVersion_LeavesOneEntryForTheCharacter()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            engine.Settings.Characters.Add(new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true });
            engine.Settings.Characters.Add(new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true });
            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);
            Application.DoEvents();

            form.GetCharacterSideComboBox("Mia Farwalker")!.SelectedIndex = 1; // Alliance
            Application.DoEvents();

            CharacterChoice mia = Assert.Single(engine.Settings.Characters);
            Assert.Equal(("A", "H"), (mia.Faction, mia.PreviousFaction));
            Assert.Single(CharacterMerge.DistinctChoices(engine.Settings.Characters));
            Assert.Equal("Waiting to send", form.GetCharacterStatusText("Mia Farwalker"));
        });
    }

    [Fact]
    public void MainWindow_RoleChange_OfCharacterSavedTwiceByAnOlderVersion_LeavesOneEntryForTheCharacter()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            engine.Settings.Characters.Add(new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true });
            engine.Settings.Characters.Add(new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true });
            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);
            Application.DoEvents();

            form.GetCharacterRoleComboBox("Mia Farwalker")!.SelectedIndex = 1; // Rider
            Application.DoEvents();

            CharacterChoice mia = Assert.Single(engine.Settings.Characters);
            Assert.Equal("r", mia.Role);
        });
    }

    private static FakeEngine CreateEditEngine()
    {
        FakeEngine engine = CreateFirstRunEngine();
        engine.Settings.Characters.Add(new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true });
        engine.Settings.Characters.Add(new CharacterChoice { Name = "Dan Oakhollow", Realm = "EU-PvE", Faction = "A", Role = "r", Ticked = false });
        engine.Settings.Characters.Add(new CharacterChoice { Name = "Hidden Bob", Realm = "EU-PvE", Faction = "H", Role = "d", LastKnownListMe = false });
        return engine;
    }

    [Fact]
    public void MainWindow_UpdateLine_HiddenUntilGiven_OpensPageAndDismisses()
    {
        RunSta(() =>
        {
            var opened = new List<string>();
            int dismissed = 0;
            using var form = new MainWindow(CreateFirstRunEngine(), new FakeStartupRegistry(), openUrl: opened.Add);
            ShowOffScreen(form);
            Assert.False(form.updateRow.Visible);

            form.ShowUpdate(new HelperRelease("9.0.0", "https://wuber.io/helper/"), () => dismissed++);
            Application.DoEvents();
            Assert.True(form.updateRow.Visible);
            Assert.Equal("Wuber Helper 9.0.0 is out:", form.updateLabel.Text);
            Assert.Equal("Get it", form.getUpdateButton.Text);

            form.getUpdateButton.PerformClick();
            Assert.Equal(["https://wuber.io/helper/"], opened);

            form.dismissUpdateButton.PerformClick();
            Application.DoEvents();
            Assert.Equal(1, dismissed);
            Assert.False(form.updateRow.Visible);
        });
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
            SideBox(form, "Mia Farwalker").SelectedItem = "Horde"; // the ticked one needs a side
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

    private static IEnumerable<Control> AllControls(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => AllControls(c).Prepend(c));

    private static FakeEngine CreateUnknownRealmEngine(HelperSettings settings)
    {
        var game = new GameInstallInfo(true, Path.Combine(Path.GetTempPath(), "wow-fixture", "_forever_"), "2.6.1", 16001, Array.Empty<string>(), null);
        var snap = new AccountSnapshot("ACC1", "EU-PvP", [
            new CharacterRecord("Rita Roleplay", AccountSnapshot.UnknownRealmType, true, true)
        ], Array.Empty<DriverSighting>());
        return new FakeEngine(settings, game, [snap]);
    }

    private static ComboBox RealmBox(Control form, string name) =>
        AllControls(form).OfType<ComboBox>().Single(c => c.Name == $"realmBox_{name}");

    private static ComboBox SideBox(Control form, string name) =>
        AllControls(form).OfType<ComboBox>().Single(c => c.Name == $"sideBox_{name}");

    [Fact]
    public void FirstRun_UnknownRealmType_IsOfferedWithEditableBoxes_NothingGuessed()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateUnknownRealmEngine(new HelperSettings { Install = new string('a', 32) });
            using var form = new FirstRunWindow(engine);
            ShowOffScreen(form);

            CheckBox box = form.GetCharacterCheckBox("Rita Roleplay")!;
            Assert.True(box.Enabled);
            ComboBox realm = RealmBox(form, "Rita Roleplay"), side = SideBox(form, "Rita Roleplay");
            Assert.True(realm.Enabled);
            Assert.True(side.Enabled);
            Assert.True(form.GetCharacterRoleComboBox("Rita Roleplay")!.Enabled);
            Assert.Equal("Pick one", realm.SelectedItem);
            Assert.Equal("Pick one", side.SelectedItem);

            // Ticked but nothing picked: Join says what is missing and saves nothing.
            box.Checked = true;
            form.joinButton.PerformClick();
            Application.DoEvents();
            Assert.Empty(engine.Settings.Characters);
            Assert.Equal(0, engine.SyncCount);
            Assert.True(form.pickNoteLabel.Visible);
            Assert.Contains("Rita Roleplay", form.pickNoteLabel.Text);

            realm.SelectedItem = "US-PvP";
            side.SelectedItem = "Alliance";
            form.joinButton.PerformClick();
            Application.DoEvents();
            CharacterChoice rita = Assert.Single(engine.Settings.Characters);
            Assert.Equal(("US-PvP", "A", true), (rita.Realm, rita.Faction, rita.Ticked));
            Assert.Equal(1, engine.SyncCount);
        });
    }

    [Fact]
    public void FirstRun_SideTheFileDoesNotSay_IsNotPreselected_AndNamedRealmTypeCanBeCorrected()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            using var form = new FirstRunWindow(engine);
            ShowOffScreen(form);

            ComboBox side = SideBox(form, "Mia Farwalker");
            Assert.Equal("Pick one", side.SelectedItem);
            Assert.DoesNotContain(AllControls(form).OfType<ComboBox>(), c => c.Name.StartsWith("sideBox_") && Equals(c.SelectedItem, "Horde"));
            ComboBox realm = RealmBox(form, "Mia Farwalker");
            Assert.True(realm.Enabled);
            Assert.Equal("EU-PvE", realm.SelectedItem);

            realm.SelectedItem = "US-PvP";
            side.SelectedItem = "Alliance";
            form.joinButton.PerformClick();
            Application.DoEvents();
            CharacterChoice mia = Assert.Single(engine.Settings.Characters, c => c.Name == "Mia Farwalker");
            Assert.Equal(("US-PvP", "A"), (mia.Realm, mia.Faction));
        });
    }

    [Fact]
    public void FirstRun_RealmTypeThisHelperDoesNotKnow_IsNotOffered()
    {
        RunSta(() =>
        {
            var settings = new HelperSettings { Install = new string('a', 32) };
            var game = new GameInstallInfo(true, Path.Combine(Path.GetTempPath(), "wow-fixture", "_forever_"), "2.6.1", 16001, Array.Empty<string>(), null);
            var snap = new AccountSnapshot("ACC1", null, [new CharacterRecord("Pell Rowan", "US-Seasonal", true, true)], Array.Empty<DriverSighting>());
            var engine = new FakeEngine(settings, game, [snap]);
            using var form = new FirstRunWindow(engine);
            ShowOffScreen(form);

            Assert.False(form.GetCharacterCheckBox("Pell Rowan")!.Enabled);
            Assert.Contains(AllControls(form), c => c.Text == "Not listed yet on this realm type");
            form.joinButton.PerformClick();
            Application.DoEvents();
            Assert.Empty(engine.Settings.Characters);
        });
    }

    private static readonly string[] EveryRealmType =
        ["EU-PvE", "EU-PvP", "EU-RP", "EU-RPPvP", "EU-HC", "US-PvE", "US-PvP", "US-RP", "US-RPPvP", "US-HC"];

    [Fact]
    public void FirstRun_RpPvpNamedByTheGame_IsPickedAndCanBeJoined()
    {
        RunSta(() =>
        {
            var settings = new HelperSettings { Install = new string('a', 32) };
            var game = new GameInstallInfo(true, Path.Combine(Path.GetTempPath(), "wow-fixture", "_forever_"), "2.9.9", 16001, Array.Empty<string>(), null);
            var snap = new AccountSnapshot("ACC1", null, [
                new CharacterRecord("Pell Rowan", "US-RPPvP", true, true, Faction: "A"),
                new CharacterRecord("Mara Stillwind", "EU-RPPvP", true, false, Faction: "H")
            ], Array.Empty<DriverSighting>());
            var engine = new FakeEngine(settings, game, [snap]);
            using var form = new FirstRunWindow(engine);
            ShowOffScreen(form);

            Assert.True(form.GetCharacterCheckBox("Pell Rowan")!.Checked);
            Assert.Equal("US-RPPvP", RealmBox(form, "Pell Rowan").SelectedItem);
            Assert.True(form.GetCharacterCheckBox("Mara Stillwind")!.Enabled);
            Assert.Equal("EU-RPPvP", RealmBox(form, "Mara Stillwind").SelectedItem);
            Assert.DoesNotContain(AllControls(form), c => c.Text == FirstRunWindow.RealmNotListedYet);
            form.GetCharacterCheckBox("Mara Stillwind")!.Checked = true;
            form.joinButton.PerformClick();
            Application.DoEvents();
            Assert.Equal([("Pell Rowan", "US-RPPvP", "A", true), ("Mara Stillwind", "EU-RPPvP", "H", true)],
                engine.Settings.Characters.Select(c => (c.Name, c.Realm, c.Faction, c.Ticked)));
        });
    }

    [Fact]
    public void EveryRealmTypeBox_OffersRpPvpBesideRp_AndShowsAllChoicesAtOnce()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateUnknownRealmEngine(new HelperSettings { Install = new string('a', 32) });
            using var setup = new FirstRunWindow(engine);
            ShowOffScreen(setup);
            using var main = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(main);
            foreach (Control window in new Control[] { setup, main })
            {
                ComboBox box = RealmBox(window, "Rita Roleplay");
                Assert.Equal(["Pick one", .. EveryRealmType], box.Items.Cast<string>());
                Assert.True(box.MaxDropDownItems >= box.Items.Count, "some realm types are hidden below the open list");
            }
            RealmBox(main, "Rita Roleplay").SelectedItem = "EU-RPPvP";
            Application.DoEvents();
            Assert.Equal("EU-RPPvP", Assert.Single(engine.Settings.Characters).Realm);
            Assert.Equal(EveryRealmType, RealmBox(main, "Rita Roleplay").Items.Cast<string>());
        });
    }

    [Fact]
    public void MainWindow_RpPvpCharacterAnOlderHelperLeftOut_IsShown_AndCanBeTickedAtOnce()
    {
        RunSta(() =>
        {
            // An older Helper saved nothing for a character on a realm type it did not know.
            FakeEngine engine = CreateFirstRunEngine();
            engine.Settings.Characters.Add(new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "A", Role = "d", Ticked = true, WasListed = true });
            engine.MutableSnapshots.Add(new AccountSnapshot("ACC2", null, [new CharacterRecord("Pell Rowan", "EU-RPPvP", true, false, Faction: "H")], Array.Empty<DriverSighting>()));
            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);

            CheckBox pell = form.GetCharacterCheckBox("Pell Rowan")!;
            Assert.True(pell.Enabled);
            Assert.False(pell.Checked);
            Assert.Equal("EU-RPPvP", RealmBox(form, "Pell Rowan").SelectedItem);
            pell.Checked = true;
            Application.DoEvents();
            CharacterChoice saved = Assert.Single(engine.Settings.Characters, c => c.Name == "Pell Rowan");
            Assert.Equal(("EU-RPPvP", "H", true), (saved.Realm, saved.Faction, saved.Ticked));
        });
    }

    [Fact]
    public void MainWindow_CharacterListedUnderAnotherTypeForWantOfRpPvp_StaysAsPicked_UntilThePlayerChangesIt()
    {
        RunSta(() =>
        {
            var settings = new HelperSettings { Install = new string('a', 32) };
            settings.Characters.Add(new CharacterChoice { Name = "Pell Rowan", Realm = "EU-RP", RealmPicked = true, Faction = "H", Role = "d", Ticked = true, WasListed = true });
            var game = new GameInstallInfo(true, Path.Combine(Path.GetTempPath(), "wow-fixture", "_forever_"), "2.9.9", 16001, Array.Empty<string>(), null);
            var engine = new FakeEngine(settings, game, [new AccountSnapshot("ACC1", null, [new CharacterRecord("Pell Rowan", "EU-RPPvP", true, true, Faction: "H")], Array.Empty<DriverSighting>())]);
            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);

            CharacterChoice pell = Assert.Single(settings.Characters);
            Assert.Equal(("EU-RP", "On the list"), (pell.Realm, form.GetCharacterStatusText("Pell Rowan")));

            RealmBox(form, "Pell Rowan").SelectedItem = "EU-RPPvP";
            Application.DoEvents();
            Assert.Equal(("EU-RPPvP", "EU-RP", "H"), (pell.Realm, pell.PreviousRealm, pell.PreviousFaction));
            Assert.Equal("Waiting to send", form.GetCharacterStatusText("Pell Rowan"));
        });
    }

    [Fact]
    public void MainWindow_ListTheServiceDoesNotHaveYet_SaysSoKindly_AndOnlyForThatCharacter()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            engine.Settings.Characters.Add(new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true });
            engine.Settings.Characters.Add(new CharacterChoice { Name = "Pell Rowan", Realm = "EU-RPPvP", RealmPicked = true, Faction = "H", Role = "d", Ticked = true, SentUnconfirmed = true });
            engine.NotOpen.Add(("EU-RPPvP", "H"));
            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);

            Assert.Equal("This list opens soon. Nothing to do.", form.GetCharacterStatusText("Pell Rowan"));
            Assert.Equal("On the list", form.GetCharacterStatusText("Mia Farwalker"));

            engine.NotOpen.Clear();
            engine.Settings.Characters[1].WasListed = true;
            engine.Settings.Characters[1].SentUnconfirmed = false;
            form.RefreshView();
            Assert.Equal("On the list", form.GetCharacterStatusText("Pell Rowan"));
        });
    }

    [Fact]
    public void FirstRun_SaysHowManyAccountFoldersWereRead()
    {
        var g = new GameInstallInfo(true, Path.Combine(Path.GetTempPath(), "wow", "_forever_"), "2.6.4", 16001, ["a", "b", "c"], null);
        Assert.Equal("Game folder found. Wuber 2.6.4 found. Characters from 2 of 3 account folders.", FirstRunWindow.GameFoundText(g, 2));
        Assert.Equal("Game folder found. Wuber 2.6.4 found.", FirstRunWindow.GameFoundText(g with { SavedFiles = ["a"] }, 1));
        Assert.Equal("Game folder found. Wuber 2.6.4 found. Your saved file could not be read.", FirstRunWindow.GameFoundText(g with { SavedFiles = ["a"] }, 0));
    }

    [Fact]
    public void MainWindow_CharacterWhoseRealmTypeThePlayerPicked_CanBeEditedAndTicked()
    {
        RunSta(() =>
        {
            var settings = new HelperSettings { Install = new string('a', 32) };
            settings.Characters.Add(new CharacterChoice { Name = "Rita Roleplay", Realm = "EU-PvP", RealmPicked = true, Faction = "H", Role = "d", Ticked = false });
            FakeEngine engine = CreateUnknownRealmEngine(settings);
            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);

            Assert.Equal("EU-PvP", RealmBox(form, "Rita Roleplay").SelectedItem);
            Assert.True(RealmBox(form, "Rita Roleplay").Enabled);
            Assert.True(form.GetCharacterSideComboBox("Rita Roleplay")!.Enabled);
            Assert.True(form.GetCharacterRoleComboBox("Rita Roleplay")!.Enabled);
            Assert.True(form.GetCharacterCheckBox("Rita Roleplay")!.Enabled);

            RealmBox(form, "Rita Roleplay").SelectedItem = "US-PvP";
            Application.DoEvents();
            Assert.Equal("US-PvP", Assert.Single(settings.Characters).Realm);
        });
    }

    [Fact]
    public void MainWindow_RealmTypeCopiedByAnOlderVersion_MustBePicked_UntilThenCanOnlyBeUnticked()
    {
        RunSta(() =>
        {
            var settings = new HelperSettings { Install = new string('a', 32) };
            // Saved by an older version, which copied another character's realm type: not the player's pick.
            settings.Characters.Add(new CharacterChoice { Name = "Rita Roleplay", Realm = "EU-PvP", Faction = "H", Role = "d", Ticked = true, WasListed = true });
            FakeEngine engine = CreateUnknownRealmEngine(settings);
            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);

            Assert.Equal("Pick one", RealmBox(form, "Rita Roleplay").SelectedItem);
            Assert.True(RealmBox(form, "Rita Roleplay").Enabled);
            CheckBox box = form.GetCharacterCheckBox("Rita Roleplay")!;
            Assert.True(box.Enabled);
            box.Checked = false;
            Application.DoEvents();
            Assert.False(settings.Characters[0].Ticked);
            Assert.True(settings.Characters[0].PendingOff);
            Assert.False(form.GetCharacterCheckBox("Rita Roleplay")!.Enabled);

            // Picking it (even the same one) makes it the player's.
            RealmBox(form, "Rita Roleplay").SelectedItem = "EU-PvP";
            Application.DoEvents();
            Assert.True(settings.Characters[0].RealmPicked);
            Assert.True(form.GetCharacterCheckBox("Rita Roleplay")!.Enabled);
        });
    }

    [Fact]
    public void MainWindow_ListedCharacter_RealmTypeChange_KeepsOldListingToTakeOff()
    {
        RunSta(() =>
        {
            var settings = new HelperSettings { Install = new string('a', 32) };
            settings.Characters.Add(new CharacterChoice { Name = "Rita Roleplay", Realm = "EU-PvP", Faction = "A", Role = "d", Ticked = true, WasListed = true });
            FakeEngine engine = CreateUnknownRealmEngine(settings);
            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);

            RealmBox(form, "Rita Roleplay").SelectedItem = "US-PvP";
            Application.DoEvents();
            CharacterChoice rita = Assert.Single(settings.Characters);
            Assert.Equal(("US-PvP", "A", "EU-PvP"), (rita.Realm, rita.PreviousFaction, rita.PreviousRealm));
            Assert.Equal("Waiting to send", form.GetCharacterStatusText("Rita Roleplay"));
        });
    }

    [Fact]
    public void MainWindow_CharacterSetupMissed_IsShownUnticked_AndSavedOncePicked()
    {
        RunSta(() =>
        {
            // Setup only saw the first account folder; the second one's character shows now.
            FakeEngine engine = CreateFirstRunEngine();
            engine.Settings.Characters.Add(new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "A", Role = "d", Ticked = true, WasListed = true });
            engine.MutableSnapshots.Add(new AccountSnapshot("12345#2", null, [new CharacterRecord("Tamsin Reedhollow", AccountSnapshot.UnknownRealmType, true, false)], Array.Empty<DriverSighting>()));
            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);

            CheckBox tamsin = form.GetCharacterCheckBox("Tamsin Reedhollow")!;
            Assert.False(tamsin.Checked);
            Assert.False(tamsin.Enabled); // nothing picked yet
            Assert.Equal("Pick realm type and side", form.GetCharacterStatusText("Tamsin Reedhollow"));
            Assert.DoesNotContain(engine.Settings.Characters, c => c.Name == "Tamsin Reedhollow");

            RealmBox(form, "Tamsin Reedhollow").SelectedItem = "US-PvP";
            Application.DoEvents();
            form.GetCharacterSideComboBox("Tamsin Reedhollow")!.SelectedItem = "Alliance";
            Application.DoEvents();

            CharacterChoice saved = Assert.Single(engine.Settings.Characters, c => c.Name == "Tamsin Reedhollow");
            Assert.Equal(("US-PvP", "A", false), (saved.Realm, saved.Faction, saved.Ticked));
            Assert.True(form.GetCharacterCheckBox("Tamsin Reedhollow")!.Enabled);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MainWindow_StartMinimized_OffByDefault_SavedWithSettings_WithOrWithoutStartWithWindows(bool startWithWindows)
    {
        RunSta(() =>
        {
            string path = Path.Combine(Path.GetTempPath(), $"wh-minimized-{Guid.NewGuid():N}.json");
            FakeEngine engine = CreateFirstRunEngine();
            engine.SettingsPath = path;
            var reg = new FakeStartupRegistry();
            reg.SetEnabled(startWithWindows);
            using var form = new MainWindow(engine, reg);
            ShowOffScreen(form);

            Assert.Equal("Start minimized", form.startMinimizedCheckBox.Text);
            Assert.False(form.startMinimizedCheckBox.Checked);
            Assert.True(form.startMinimizedCheckBox.Enabled);
            Assert.Contains("tray", form.GetStartMinimizedTip());
            Assert.True(TrayApp.ShouldShowWindowAtStart(engine.Settings));

            form.startMinimizedCheckBox.Checked = true;
            HelperSettings saved = HelperSettings.Load(path);
            Assert.True(saved.StartMinimized);
            Assert.False(TrayApp.ShouldShowWindowAtStart(saved));
            Assert.Equal(startWithWindows, reg.IsEnabled());
            using var reopened = new MainWindow(engine, reg);
            Assert.True(reopened.startMinimizedCheckBox.Checked);

            form.startMinimizedCheckBox.Checked = false;
            Assert.True(TrayApp.ShouldShowWindowAtStart(HelperSettings.Load(path)));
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
            Assert.Equal("\"List me\" is off in Wuber", main.GetCharacterStatusText("Hidden Bob"));
        });
    }

    private static string DescribeControl(Control c) =>
        string.IsNullOrEmpty(c.Name) ? $"{c.GetType().Name}('{c.Text}')" : c.Name;

    private static void ApplyFallbackFont(Control root, float scale)
    {
        root.Font = new Font("Arial", root.Font.Size * scale, root.Font.Style);
        foreach (Control child in root.Controls)
        {
            ApplyFallbackFont(child, scale);
        }
    }

    private static void AssertNoControlsClipped(Control container)
    {
        foreach (Control c in container.Controls)
        {
            if (!c.Visible) continue;
            string who = DescribeControl(c);
            Assert.True(c.Left >= 0 && c.Top >= 0, $"Control '{who}' starts outside parent ({c.Left},{c.Top})");
            Assert.True(c.Right <= container.ClientSize.Width + 1, $"Control '{who}' right {c.Right} exceeds parent width {container.ClientSize.Width}");
            // Rows below a scrolling list's edge are reached by scrolling: where this PC's screen is small, that is right.
            if (container is not ScrollList)
                Assert.True(c.Bottom <= container.ClientSize.Height + 1, $"Control '{who}' bottom {c.Bottom} exceeds parent height {container.ClientSize.Height}");

            if (c is Label lbl && !string.IsNullOrEmpty(lbl.Text))
            {
                Assert.True(lbl.Width >= lbl.PreferredSize.Width, $"Label '{who}' width {lbl.Width} < preferred {lbl.PreferredSize.Width}");
            }
            else if (c is Button btn && !string.IsNullOrEmpty(btn.Text))
            {
                Size measured = TextRenderer.MeasureText(btn.Text, btn.Font, Size.Empty, TextFormatFlags.NoPadding);
                Assert.True(btn.ClientSize.Width >= measured.Width, $"Button '{who}' width {btn.ClientSize.Width} < measured {measured.Width}");
            }
            else if (c is CheckBox chk && !string.IsNullOrEmpty(chk.Text))
            {
                Assert.True(chk.Width >= chk.PreferredSize.Width, $"CheckBox '{who}' width {chk.Width} < preferred {chk.PreferredSize.Width}");
            }

            if (c.HasChildren) AssertNoControlsClipped(c);
        }
    }

    [Fact]
    public void FirstRunWindow_NoControlClippedAt100And150PercentScaling()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            using var form100 = new FirstRunWindow(engine);
            ShowOffScreen(form100);
            Application.DoEvents();
            AssertNoControlsClipped(form100);
            AssertContentMarginsAtLeast20Px(form100);

            using var form150 = new FirstRunWindow(engine);
            form150.SuspendLayout();
            form150.Font = new Font(form150.Font.FontFamily, form150.Font.Size * 1.5f, form150.Font.Style);
            form150.Scale(new SizeF(1.5f, 1.5f));
            form150.ResumeLayout(true);
            ShowOffScreen(form150);
            Application.DoEvents();
            AssertNoControlsClipped(form150);
            AssertContentMarginsAtLeast20Px(form150);

            using var formWide = new FirstRunWindow(engine);
            formWide.SuspendLayout();
            ApplyFallbackFont(formWide, 1.15f);
            formWide.ResumeLayout(true);
            ShowOffScreen(formWide);
            Application.DoEvents();
            AssertNoControlsClipped(formWide);
            AssertContentMarginsAtLeast20Px(formWide);
        });
    }

    [Fact]
    public void MainWindow_NoControlClippedAt100And150PercentScaling()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            engine.Settings.Characters.Add(new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true });
            engine.Settings.Characters.Add(new CharacterChoice { Name = "Dan Oakhollow", Realm = "EU-PvE", Faction = "H", Role = "r", Ticked = false, WasListed = false });
            engine.Settings.Characters.Add(new CharacterChoice { Name = "Hidden Bob", Realm = "EU-PvE", Faction = "H", Role = "d" });
            engine.MutableHeldLists[("EU-PvE", "H")] = new RealmList(1, 1765093320, "EU-PvE", "H", [
                new("Mia Farwalker", "d", 1765091400, 3),
                new("Dan Oakhollow", "r", 0, 0),
                new("Zed Clicker", "c", 0, 0)
            ]);
            engine.MutableSendLog.Add($"{DateTimeOffset.UtcNow:yyyy-MM-ddTHH:mm:ssZ}\t200\t{{\"chars\":[{{}}],\"seen\":[{{}}]}}");

            using var form100 = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form100);
            Application.DoEvents();
            AssertNoControlsClipped(form100);
            AssertContentMarginsAtLeast20Px(form100);

            using var form150 = new MainWindow(engine, new FakeStartupRegistry());
            form150.SuspendLayout();
            form150.Font = new Font(form150.Font.FontFamily, form150.Font.Size * 1.5f, form150.Font.Style);
            form150.Scale(new SizeF(1.5f, 1.5f));
            form150.ResumeLayout(true);
            ShowOffScreen(form150);
            Application.DoEvents();
            AssertNoControlsClipped(form150);
            AssertContentMarginsAtLeast20Px(form150);

            using var formWide = new MainWindow(engine, new FakeStartupRegistry());
            formWide.SuspendLayout();
            ApplyFallbackFont(formWide, 1.15f);
            formWide.ResumeLayout(true);
            ShowOffScreen(formWide);
            Application.DoEvents();
            AssertNoControlsClipped(formWide);
            AssertContentMarginsAtLeast20Px(formWide);
        });
    }

    [Fact]
    public void BothWindows_FramelessThemeChromeAndAccessibility()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            using var firstRun = new FirstRunWindow(engine);
            using var main = new MainWindow(engine, new FakeStartupRegistry());

            foreach (ThemedForm form in new ThemedForm[] { firstRun, main })
            {
                Assert.Equal(FormBorderStyle.None, form.FormBorderStyle);
                Assert.True(form.ShowInTaskbar);
                Assert.NotNull(form.Icon);
                Assert.Equal("minimiseButton", form.minimiseButton.Name);
                Assert.Equal("Minimise", form.minimiseButton.AccessibleName);
                Assert.True(form.minimiseButton.TabStop);
                Assert.Equal("closeButton", form.closeButton.Name);
                Assert.Equal("Close", form.closeButton.AccessibleName);
                Assert.True(form.closeButton.TabStop);
                Assert.Same(form.closeButton, form.CancelButton);
            }
        });
    }

    [Fact]
    public void MainWindow_CloseButtonHidesToTray_UnlessAllowClose()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);
            Assert.True(form.Visible);

            form.closeButton.PerformClick();
            Application.DoEvents();
            Assert.False(form.Visible);
            Assert.False(form.IsDisposed);

            form.Show();
            form.AllowClose = true;
            form.closeButton.PerformClick();
            Application.DoEvents();
            Assert.True(form.IsDisposed);
        });
    }

    [Fact]
    public void FirstRunWindow_CloseButtonExitsWindow()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            using var form = new FirstRunWindow(engine);
            ShowOffScreen(form);
            Assert.True(form.Visible);
            Assert.False(form.IsDisposed);

            form.closeButton.PerformClick();
            Application.DoEvents();
            Assert.True(form.IsDisposed);
        });
    }

    [Fact]
    public void BothWindows_MinimiseButtonMinimises()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            using var firstRun = new FirstRunWindow(engine);
            using var main = new MainWindow(engine, new FakeStartupRegistry());

            foreach (ThemedForm form in new ThemedForm[] { firstRun, main })
            {
                ShowOffScreen(form);
                Assert.Equal(FormWindowState.Normal, form.WindowState);
                form.minimiseButton.PerformClick();
                Application.DoEvents();
                Assert.Equal(FormWindowState.Minimized, form.WindowState);
            }
        });
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private static IntPtr MakeLParam(int x, int y) => (IntPtr)((y << 16) | (x & 0xFFFF));

    [Fact]
    public void BothWindows_TitleBarDragMovesWindow_DoubleClickDoesNothing()
    {
        const int WM_LBUTTONDOWN = 0x0201;
        const int WM_MOUSEMOVE = 0x0200;
        const int WM_LBUTTONUP = 0x0202;
        const int WM_LBUTTONDBLCLK = 0x0203;
        const int WM_NCLBUTTONDBLCLK = 0x00A3;
        const int HTCAPTION = 0x0002;
        const int MK_LBUTTON = 0x0001;

        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            using var firstRun = new FirstRunWindow(engine);
            using var main = new MainWindow(engine, new FakeStartupRegistry());

            foreach (ThemedForm form in new ThemedForm[] { firstRun, main })
            {
                form.EnableManagedDragForTest(true);
                ShowOffScreen(form);
                Application.DoEvents();

                Point start = form.Location;
                _ = SendMessage(form.TitleBar.Handle, WM_LBUTTONDOWN, (IntPtr)MK_LBUTTON, MakeLParam(20, 10));
                _ = SendMessage(form.TitleBar.Handle, WM_MOUSEMOVE, (IntPtr)MK_LBUTTON, MakeLParam(65, 35));
                _ = SendMessage(form.TitleBar.Handle, WM_LBUTTONUP, IntPtr.Zero, MakeLParam(65, 35));
                Assert.Equal(new Point(start.X + 45, start.Y + 25), form.Location);

                Point beforeDblClick = form.Location;
                _ = SendMessage(form.TitleBar.Handle, WM_LBUTTONDBLCLK, (IntPtr)MK_LBUTTON, MakeLParam(20, 10));
                _ = SendMessage(form.Handle, WM_NCLBUTTONDBLCLK, (IntPtr)HTCAPTION, IntPtr.Zero);
                Assert.Equal(beforeDblClick, form.Location);
                Assert.Equal(FormWindowState.Normal, form.WindowState);
            }
        });
    }

    private static void AssertContentMarginsAtLeast20Px(ThemedForm form)
    {
        int titleBottom = form.TitleBar.Bounds.Bottom + form.TitleBar.Parent!.Top;
        foreach (Control leaf in WalkVisibleLeaves(form.ContentHost))
        {
            Point origin = Point.Empty;
            for (Control? cur = leaf; cur is not null && !ReferenceEquals(cur, form); cur = cur.Parent)
                origin.Offset(cur.Location);

            Rectangle r = new(origin, leaf.Size);
            string who = DescribeControl(leaf);
            Assert.True(r.Left >= 20, $"Control '{who}' left {r.Left} < 20");
            Assert.True(r.Top >= titleBottom + 20, $"Control '{who}' top {r.Top} < {titleBottom + 20}");
            Assert.True(form.ClientSize.Width - r.Right >= 20, $"Control '{who}' right margin {form.ClientSize.Width - r.Right} < 20");
            Assert.True(form.ClientSize.Height - r.Bottom >= 20, $"Control '{who}' bottom margin {form.ClientSize.Height - r.Bottom} < 20");
        }
    }

    private static IEnumerable<Control> WalkVisibleLeaves(Control root)
    {
        foreach (Control c in root.Controls)
        {
            if (!c.Visible) continue;
            if (c.HasChildren)
            {
                foreach (Control child in WalkVisibleLeaves(c)) yield return child;
            }
            else
            {
                yield return c;
            }
        }
    }

    [Fact]
    public void BothWindows_NoContentControlWithin20PxOfWindowEdgeAt100And150Percent()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            using var first100 = new FirstRunWindow(engine);
            ShowOffScreen(first100);
            Application.DoEvents();
            AssertContentMarginsAtLeast20Px(first100);

            using var first150 = new FirstRunWindow(engine);
            first150.SuspendLayout();
            first150.Font = new Font(first150.Font.FontFamily, first150.Font.Size * 1.5f, first150.Font.Style);
            first150.Scale(new SizeF(1.5f, 1.5f));
            first150.ResumeLayout(true);
            ShowOffScreen(first150);
            Application.DoEvents();
            AssertContentMarginsAtLeast20Px(first150);

            engine.Settings.Characters.Add(new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true });
            using var main100 = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(main100);
            Application.DoEvents();
            AssertContentMarginsAtLeast20Px(main100);

            using var main150 = new MainWindow(engine, new FakeStartupRegistry());
            main150.SuspendLayout();
            main150.Font = new Font(main150.Font.FontFamily, main150.Font.Size * 1.5f, main150.Font.Style);
            main150.Scale(new SizeF(1.5f, 1.5f));
            main150.ResumeLayout(true);
            ShowOffScreen(main150);
            Application.DoEvents();
            AssertContentMarginsAtLeast20Px(main150);
        });
    }

    [Fact]
    public void BothWindows_DwmBorderAcceptedSkipsPaintedBorder_RefusedKeepsPaintedBorder()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            Func<ThemedForm>[] factories = [
                () => new FirstRunWindow(engine),
                () => new MainWindow(engine, new FakeStartupRegistry())
            ];

            foreach (Func<ThemedForm> create in factories)
            {
                using (ThemedForm accepted = create())
                {
                    var seen = new Dictionary<int, int>();
                    accepted.SetDwmAttributeSetterForTest((IntPtr _, int attr, ref int val, int _) =>
                    {
                        seen[attr] = val;
                        return 0;
                    });
                    ShowOffScreen(accepted);
                    Application.DoEvents();

                    Assert.Equal(2, seen[33]);
                    Assert.Equal(WuberTheme.WindowBorderGoldColorRef, seen[34]);
                    Assert.False(accepted.PaintsSquareBorder);

                    using var bmp = new Bitmap(accepted.ClientSize.Width, accepted.ClientSize.Height);
                    accepted.DrawToBitmap(bmp, new Rectangle(0, 0, accepted.ClientSize.Width, accepted.ClientSize.Height));
                    Assert.NotEqual(WuberTheme.WindowBorderGold.ToArgb(), bmp.GetPixel(0, 0).ToArgb());
                }

                using (ThemedForm refused = create())
                {
                    refused.SetDwmAttributeSetterForTest((IntPtr _, int _, ref int _, int _) => unchecked((int)0x80070057));
                    ShowOffScreen(refused);
                    Application.DoEvents();

                    Assert.True(refused.PaintsSquareBorder);

                    using var bmp = new Bitmap(refused.ClientSize.Width, refused.ClientSize.Height);
                    refused.DrawToBitmap(bmp, new Rectangle(0, 0, refused.ClientSize.Width, refused.ClientSize.Height));
                    Assert.Equal(WuberTheme.WindowBorderGold.ToArgb(), bmp.GetPixel(0, 0).ToArgb());
                    Assert.Equal(WuberTheme.WindowBorderGold.ToArgb(), bmp.GetPixel(1, 1).ToArgb());
                }
            }
        });
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct TEST_POINT { public int X; public int Y; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct TEST_MINMAXINFO
    {
        public TEST_POINT ptReserved;
        public TEST_POINT ptMaxSize;
        public TEST_POINT ptMaxPosition;
        public TEST_POINT ptMinTrackSize;
        public TEST_POINT ptMaxTrackSize;
    }

    [Fact]
    public void BothWindows_MinMaxInfoAllowsGrowingPastSmallDesktopLimit()
    {
        const int WM_GETMINMAXINFO = 0x0024;
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            using var firstRun = new FirstRunWindow(engine);
            using var main = new MainWindow(engine, new FakeStartupRegistry());

            foreach (ThemedForm form in new ThemedForm[] { firstRun, main })
            {
                ShowOffScreen(form);
                Application.DoEvents();

                var mmi = new TEST_MINMAXINFO
                {
                    ptMaxTrackSize = new TEST_POINT { X = 1044, Y = 788 }
                };
                int size = System.Runtime.InteropServices.Marshal.SizeOf<TEST_MINMAXINFO>();
                IntPtr ptr = System.Runtime.InteropServices.Marshal.AllocHGlobal(size);
                try
                {
                    System.Runtime.InteropServices.Marshal.StructureToPtr(mmi, ptr, false);
                    _ = SendMessage(form.Handle, WM_GETMINMAXINFO, IntPtr.Zero, ptr);
                    TEST_MINMAXINFO updated = System.Runtime.InteropServices.Marshal.PtrToStructure<TEST_MINMAXINFO>(ptr);
                    Assert.True(updated.ptMaxTrackSize.X >= 4096, $"ptMaxTrackSize.X {updated.ptMaxTrackSize.X} < 4096");
                    Assert.True(updated.ptMaxTrackSize.Y >= 4096, $"ptMaxTrackSize.Y {updated.ptMaxTrackSize.Y} < 4096");
                }
                finally
                {
                    System.Runtime.InteropServices.Marshal.FreeHGlobal(ptr);
                }
            }
        });
    }

    [Fact]
    public void FirstRun_PreTickRules_DriverTicked_RiderClickerCrewUnticked()
    {
        RunSta(() =>
        {
            var settings = new HelperSettings { Install = new string('a', 32) };
            var game = new GameInstallInfo(true, Path.Combine(Path.GetTempPath(), "wow-fixture", "_forever_"), "2.6.1", 16001, Array.Empty<string>(), null);
            var snap = new AccountSnapshot("ACC1", "EU-PvE", [
                new CharacterRecord("Mia Farwalker", "EU-PvE", true, true, false),
                new CharacterRecord("Dan Oakhollow", "EU-PvE", true, false, false),
                new CharacterRecord("Crew Driver", "EU-PvE", true, true, true),
                new CharacterRecord("Crew Rider", "EU-PvE", true, false, true)
            ], Array.Empty<DriverSighting>());
            var engine = new FakeEngine(settings, game, [snap]);

            using var form = new FirstRunWindow(engine);
            ShowOffScreen(form);

            Assert.True(form.GetCharacterCheckBox("Mia Farwalker")!.Checked);
            Assert.False(form.GetCharacterCheckBox("Dan Oakhollow")!.Checked);
            Assert.False(form.GetCharacterCheckBox("Crew Driver")!.Checked);
            Assert.False(form.GetCharacterCheckBox("Crew Rider")!.Checked);
        });
    }

    [Fact]
    public void BothWindows_ClickerNoteAlwaysVisible()
    {
        const string expected = "Only pick Clicker if you want to help other players' Warlocks summon. Your own crew doesn't need listing.";
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            using var firstRun = new FirstRunWindow(engine);
            ShowOffScreen(firstRun);
            Assert.True(firstRun.clickerNoteLabel.Visible);
            Assert.Equal(expected, firstRun.clickerNoteLabel.Text);

            using var main = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(main);
            Assert.True(main.clickerNoteLabel.Visible);
            Assert.Equal(expected, main.clickerNoteLabel.Text);
        });
    }

    [Fact]
    public void FirstRun_ClickerConfirm_TickingClicker_BothAnswers()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            int promptCount = 0;
            bool acceptNext = false;
            using var form = new FirstRunWindow(engine, showClickerConfirm: dlg =>
            {
                promptCount++;
                ShowOffScreen(dlg);
                if (acceptNext) dlg.listAsClickerButton.PerformClick();
                else dlg.cancelButton.PerformClick();
                Application.DoEvents();
                return dlg.Confirmed;
            });
            ShowOffScreen(form);

            CheckBox cb = form.GetCharacterCheckBox("Dan Oakhollow")!;
            ComboBox role = form.GetCharacterRoleComboBox("Dan Oakhollow")!;
            Assert.False(cb.Checked);

            role.SelectedIndex = 2; // Clicker while unticked -> no prompt
            Assert.Equal(0, promptCount);

            acceptNext = false;
            cb.Checked = true;
            Assert.Equal(1, promptCount);
            Assert.False(cb.Checked);

            acceptNext = true;
            cb.Checked = true;
            Assert.Equal(2, promptCount);
            Assert.True(cb.Checked);
        });
    }

    [Fact]
    public void FirstRun_ClickerConfirm_PickingClickerWhenTicked_BothAnswers()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            int promptCount = 0;
            bool acceptNext = false;
            string? seenMsg = null;
            using var form = new FirstRunWindow(engine, showClickerConfirm: dlg =>
            {
                promptCount++;
                seenMsg = dlg.Controls.Find("confirmMessageLabel", true).FirstOrDefault()?.Text;
                ShowOffScreen(dlg);
                if (acceptNext) dlg.listAsClickerButton.PerformClick();
                else dlg.cancelButton.PerformClick();
                Application.DoEvents();
                return dlg.Confirmed;
            });
            ShowOffScreen(form);

            CheckBox cb = form.GetCharacterCheckBox("Mia Farwalker")!;
            ComboBox role = form.GetCharacterRoleComboBox("Mia Farwalker")!;
            Assert.True(cb.Checked);
            Assert.Equal(0, role.SelectedIndex); // Driver

            acceptNext = false;
            role.SelectedIndex = 2; // Clicker
            Assert.Equal(1, promptCount);
            Assert.Equal("List Mia Farwalker as a clicker? Other players' Warlocks will be able to ask them to help summon.", seenMsg);
            Assert.Equal(0, role.SelectedIndex);

            acceptNext = true;
            role.SelectedIndex = 2;
            Assert.Equal(2, promptCount);
            Assert.Equal(2, role.SelectedIndex);
        });
    }

    [Fact]
    public void MainWindow_ClickerConfirm_TickingClicker_BothAnswers()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            engine.Settings.Characters.Add(new CharacterChoice { Name = "Dan Oakhollow", Realm = "EU-PvE", Faction = "H", Role = "c", Ticked = false });

            int promptCount = 0;
            bool acceptNext = false;
            using var form = new MainWindow(engine, new FakeStartupRegistry(), showClickerConfirm: dlg =>
            {
                promptCount++;
                ShowOffScreen(dlg);
                if (acceptNext) dlg.listAsClickerButton.PerformClick();
                else dlg.cancelButton.PerformClick();
                Application.DoEvents();
                return dlg.Confirmed;
            });
            ShowOffScreen(form);

            CheckBox cb = form.GetCharacterCheckBox("Dan Oakhollow")!;
            Assert.False(cb.Checked);

            acceptNext = false;
            cb.Checked = true;
            Application.DoEvents();
            Assert.Equal(1, promptCount);
            Assert.False(form.GetCharacterCheckBox("Dan Oakhollow")!.Checked);
            Assert.Equal(0, engine.SyncCount);

            acceptNext = true;
            form.GetCharacterCheckBox("Dan Oakhollow")!.Checked = true;
            Application.DoEvents();
            Assert.Equal(2, promptCount);
            Assert.True(form.GetCharacterCheckBox("Dan Oakhollow")!.Checked);
            Assert.Equal(1, engine.SyncCount);
        });
    }

    [Fact]
    public void MainWindow_RoleAndSideBoxes_ShowSavedValues_WithSameChoicesAsFirstRun()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateEditEngine();
            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);
            Application.DoEvents();

            ComboBox side = form.GetCharacterSideComboBox("Mia Farwalker")!;
            ComboBox role = form.GetCharacterRoleComboBox("Mia Farwalker")!;
            Assert.Equal("DarkComboBox", side.GetType().Name);
            Assert.Equal("DarkComboBox", role.GetType().Name);
            Assert.Equal(["Horde", "Alliance"], side.Items.Cast<object>().Select(i => i.ToString()!).ToArray());
            Assert.Equal(["Driver", "Rider", "Clicker"], role.Items.Cast<object>().Select(i => i.ToString()!).ToArray());
            Assert.Equal(0, side.SelectedIndex);
            Assert.Equal(0, role.SelectedIndex);
            Assert.Equal(1, form.GetCharacterSideComboBox("Dan Oakhollow")!.SelectedIndex);
            Assert.Equal(1, form.GetCharacterRoleComboBox("Dan Oakhollow")!.SelectedIndex);

            using var first = new FirstRunWindow(CreateFirstRunEngine());
            ShowOffScreen(first);
            Assert.Equal(first.GetCharacterRoleComboBox("Mia Farwalker")!.Items.Cast<object>().Select(i => i.ToString()!).ToArray(),
                role.Items.Cast<object>().Select(i => i.ToString()!).ToArray());
        });
    }

    [Fact]
    public void MainWindow_ChangingRoleAndSide_IsSavedAtOnce_KeptAfterReload_AndSendsNothingItself()
    {
        RunSta(() =>
        {
            string dir = Path.Combine(Path.GetTempPath(), "wuber-win-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                FakeEngine engine = CreateEditEngine();
                engine.Settings.Characters.Single(c => c.Name == "Dan Oakhollow").Ticked = true;
                engine.SettingsPath = Path.Combine(dir, "settings.json");
                using var form = new MainWindow(engine, new FakeStartupRegistry());
                ShowOffScreen(form);
                Application.DoEvents();
                int savesBefore = engine.SaveCount;

                form.GetCharacterRoleComboBox("Dan Oakhollow")!.SelectedIndex = 0; // Driver
                Application.DoEvents();
                Assert.Equal(savesBefore + 1, engine.SaveCount);
                form.GetCharacterSideComboBox("Dan Oakhollow")!.SelectedIndex = 0; // Horde
                Application.DoEvents();
                Assert.Equal(savesBefore + 2, engine.SaveCount);

                HelperSettings reloaded = HelperSettings.Load(engine.SettingsPath);
                CharacterChoice dan = reloaded.Characters.Single(c => c.Name == "Dan Oakhollow");
                Assert.Equal(("d", "H"), (dan.Role, dan.Faction));
                // The window shows what was chosen after it redraws.
                Assert.Equal(0, form.GetCharacterRoleComboBox("Dan Oakhollow")!.SelectedIndex);
                Assert.Equal(0, form.GetCharacterSideComboBox("Dan Oakhollow")!.SelectedIndex);
                // The change waits for the next normal sync: no extra send now.
                Assert.Equal(0, engine.SyncCount);

                SendPayload payload = PayloadBuilder.Build(engine.ReadSnapshots(), reloaded, new Dictionary<(string Realm, string Faction), RealmList>());
                Assert.Contains(payload.Chars, c => c.Name == "Dan Oakhollow" && c.Role == "d" && c.Faction == "H");
            }
            finally { Directory.Delete(dir, true); }
        });
    }

    [Fact]
    public void MainWindow_SideChangeOfListedCharacter_ShowsWaitingToSend_AndKeepsOldSideToRemove()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateEditEngine();
            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);
            Application.DoEvents();
            Assert.Equal("On the list", form.GetCharacterStatusText("Mia Farwalker"));

            form.GetCharacterSideComboBox("Mia Farwalker")!.SelectedIndex = 1; // Alliance
            Application.DoEvents();

            CharacterChoice mia = engine.Settings.Characters.Single(c => c.Name == "Mia Farwalker");
            Assert.Equal("A", mia.Faction);
            Assert.Equal("H", mia.PreviousFaction);
            Assert.Equal("Waiting to send", form.GetCharacterStatusText("Mia Farwalker"));
            Assert.Equal(1, form.GetCharacterSideComboBox("Mia Farwalker")!.SelectedIndex);
        });
    }

    [Fact]
    public void MainWindow_RoleAndSideBoxes_StayEditable_TickOffWhenCharacterCannotBeListed()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateEditEngine();
            // "List me" is off in the game for this one; and one is saved under a realm type the game file no longer gives.
            engine.Settings.Characters.Add(new CharacterChoice { Name = "Lost Soul", Realm = "EU-PvE", Faction = "H", Role = "r", Ticked = false });
            engine.MutableSnapshots.Add(new AccountSnapshot("ACC2", AccountSnapshot.UnknownRealmType,
                [new CharacterRecord("Lost Soul", AccountSnapshot.UnknownRealmType, true, false)], Array.Empty<DriverSighting>()));
            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);
            Application.DoEvents();

            Assert.True(form.GetCharacterSideComboBox("Mia Farwalker")!.Enabled);
            Assert.True(form.GetCharacterRoleComboBox("Mia Farwalker")!.Enabled);
            // The boxes never lock; only the tick waits ("List me" off in the game, or a realm type still to pick).
            Assert.True(form.GetCharacterSideComboBox("Hidden Bob")!.Enabled);
            Assert.True(form.GetCharacterRoleComboBox("Hidden Bob")!.Enabled);
            Assert.False(form.GetCharacterCheckBox("Hidden Bob")!.Enabled);
            Assert.False(form.GetCharacterCheckBox("Lost Soul")!.Enabled);
            Assert.True(form.GetCharacterSideComboBox("Lost Soul")!.Enabled);
            Assert.True(form.GetCharacterRoleComboBox("Lost Soul")!.Enabled);
            Assert.True(RealmBox(form, "Lost Soul").Enabled);
        });
    }

    [Fact]
    public void MainWindow_RealmTypeIsABoxToo()
    {
        RunSta(() =>
        {
            using var form = new MainWindow(CreateEditEngine(), new FakeStartupRegistry());
            ShowOffScreen(form);
            Application.DoEvents();
            // Three boxes per character (realm type, side and role): the game often names no realm, so it can be corrected.
            Assert.Equal(9, GetAllControls(form).OfType<ComboBox>().Count());
            Assert.Equal("EU-PvE", RealmBox(form, "Mia Farwalker").SelectedItem);
            Assert.True(RealmBox(form, "Mia Farwalker").Enabled);
        });
    }

    [Fact]
    public void MainWindow_ClickerConfirm_PickingClickerRoleWhenTicked_BothAnswers_AndNoPromptWhenUnticked()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateEditEngine();
            int promptCount = 0;
            bool acceptNext = false;
            using var form = new MainWindow(engine, new FakeStartupRegistry(), showClickerConfirm: dlg =>
            {
                promptCount++;
                ShowOffScreen(dlg);
                if (acceptNext) dlg.listAsClickerButton.PerformClick();
                else dlg.cancelButton.PerformClick();
                Application.DoEvents();
                return dlg.Confirmed;
            });
            ShowOffScreen(form);
            Application.DoEvents();

            // Unticked: no prompt, the role is just saved.
            form.GetCharacterRoleComboBox("Dan Oakhollow")!.SelectedIndex = 2;
            Application.DoEvents();
            Assert.Equal(0, promptCount);
            Assert.Equal("c", engine.Settings.Characters.Single(c => c.Name == "Dan Oakhollow").Role);

            // Ticked (Mia is a ticked driver): declining puts the old role back.
            acceptNext = false;
            form.GetCharacterRoleComboBox("Mia Farwalker")!.SelectedIndex = 2;
            Application.DoEvents();
            Assert.Equal(1, promptCount);
            Assert.Equal("d", engine.Settings.Characters.Single(c => c.Name == "Mia Farwalker").Role);
            Assert.Equal(0, form.GetCharacterRoleComboBox("Mia Farwalker")!.SelectedIndex);

            acceptNext = true;
            form.GetCharacterRoleComboBox("Mia Farwalker")!.SelectedIndex = 2;
            Application.DoEvents();
            Assert.Equal(2, promptCount);
            Assert.Equal("c", engine.Settings.Characters.Single(c => c.Name == "Mia Farwalker").Role);
            Assert.Equal(2, form.GetCharacterRoleComboBox("Mia Farwalker")!.SelectedIndex);
            Assert.Equal(0, engine.SyncCount);
        });
    }

    [Fact]
    public void MainWindow_TickingClickerStillAsks_AfterRoleWasChangedToClicker()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateEditEngine();
            int promptCount = 0;
            using var form = new MainWindow(engine, new FakeStartupRegistry(), showClickerConfirm: dlg =>
            {
                promptCount++;
                ShowOffScreen(dlg);
                dlg.cancelButton.PerformClick();
                Application.DoEvents();
                return dlg.Confirmed;
            });
            ShowOffScreen(form);
            Application.DoEvents();

            form.GetCharacterRoleComboBox("Dan Oakhollow")!.SelectedIndex = 2; // unticked: saved without a prompt
            Application.DoEvents();
            form.GetCharacterCheckBox("Dan Oakhollow")!.Checked = true;
            Application.DoEvents();

            Assert.Equal(1, promptCount);
            Assert.False(form.GetCharacterCheckBox("Dan Oakhollow")!.Checked);
            Assert.Equal(0, engine.SyncCount);
        });
    }

    [Fact]
    public void MainWindow_TakenOffOnSite_ShowsExactTagWhenUnticked_HidesWhenTickedAgain()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            engine.Settings.Characters.Add(new CharacterChoice
            {
                Name = "Mia Farwalker",
                Realm = "EU-PvE",
                Faction = "H",
                Role = "d",
                Ticked = false,
                WasListed = false,
                TakenOffOnSite = true
            });

            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);
            Application.DoEvents();

            Control? tag = form.Controls.Find("statusTag_Mia Farwalker", true).SingleOrDefault();
            Assert.NotNull(tag);
            Assert.Equal("Taken off on wuber.io. Tick to list again.", tag!.Text);

            form.GetCharacterCheckBox("Mia Farwalker")!.Checked = true;
            Application.DoEvents();

            Control? tagAfter = form.Controls.Find("statusTag_Mia Farwalker", true).SingleOrDefault();
            Assert.NotNull(tagAfter);
            Assert.NotEqual("Taken off on wuber.io. Tick to list again.", tagAfter!.Text);
        });
    }

    [Fact]
    public void DarkComboBox_WmPaintWithJunkNonZeroWParam_DoesNotThrow()
    {
        RunSta(() =>
        {
            using var form = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ShowInTaskbar = false };
            var combo = new DarkComboBox();
            combo.Items.AddRange(["Horde", "Alliance"]);
            combo.SelectedIndex = 0;
            form.Controls.Add(combo);
            form.Show();
            _ = combo.Handle;

            Message m = Message.Create(combo.Handle, 0x000F, new IntPtr(0x12345678), IntPtr.Zero); // WM_PAINT
            combo.InvokeWndProcForTest(ref m);
        });
    }

    [Fact]
    public void FirstRun_ClickerHintLabel_WrapsAndFitsInsideWindow()
    {
        RunSta(() =>
        {
            var settings = new HelperSettings { Install = new string('a', 32) };
            var game = new GameInstallInfo(true, Path.Combine(Path.GetTempPath(), "wow-fixture", "_forever_"), "2.6.1", 16001, Array.Empty<string>(), null);
            var chars = Enumerable.Range(1, 7)
                .Select(i => new CharacterRecord($"Testchar {i switch { 1 => "One", 2 => "Two", 3 => "Three", 4 => "Four", 5 => "Five", 6 => "Six", _ => "Seven" }}", "EU-PvE", true, i <= 2))
                .ToArray();
            var snap = new AccountSnapshot("ACC1", "EU-PvE", chars, Array.Empty<DriverSighting>());
            var engine = new FakeEngine(settings, game, [snap]);

            using var form = new FirstRunWindow(engine);
            ShowOffScreen(form);
            Application.DoEvents();

            Assert.True(form.clickerNoteLabel.MaximumSize.Width > 0, "clickerNoteLabel must wrap with MaximumSize.Width > 0.");
            Assert.True(form.clickerNoteLabel.Right <= form.clickerNoteLabel.Parent!.ClientSize.Width,
                $"clickerNoteLabel clipped: Right={form.clickerNoteLabel.Right}, ParentWidth={form.clickerNoteLabel.Parent.ClientSize.Width}");
        });
    }

    [Fact]
    public void Program_LogUnhandledError_WritesToLogFile()
    {
        string logPath = Path.Combine(Path.GetTempPath(), "wh-err-" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            Program.LogUnhandledError("UI", new InvalidOperationException("boom"), logPath);
            Assert.True(File.Exists(logPath));
            string text = File.ReadAllText(logPath);
            Assert.Contains("[UI]", text, StringComparison.Ordinal);
            Assert.Contains("boom", text, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(logPath)) File.Delete(logPath);
        }
    }

    [Fact]
    public void PortalControl_CountBadge_FitsInsideCircleForAllCounts()
    {
        Assert.Equal("0", PortalControl.FormatBadgeCount(0));
        Assert.Equal("7", PortalControl.FormatBadgeCount(7));
        Assert.Equal("99", PortalControl.FormatBadgeCount(99));
        Assert.Equal("1.2k", PortalControl.FormatBadgeCount(1234));

        foreach (int size in new[] { 96, 144 })
        {
            foreach (int count in new[] { 0, 7, 99, 1234 })
            {
                string countText = PortalControl.FormatBadgeCount(count);
                PortalControl.BadgeLayout layout = PortalControl.ComputeBadgeLayout(size, size, countText, WuberTheme.HeadingFont.FontFamily);
                float cx = layout.Plate.X + layout.Plate.Width / 2f;
                float cy = layout.Plate.Y + layout.Plate.Height / 2f;
                float r = layout.Plate.Width / 2f;

                Assert.False(layout.NumberRect.IntersectsWith(layout.LabelRect), $"NumberRect and LabelRect overlap for count {count} at size {size}.");
                foreach (Rectangle rect in new[] { layout.NumberRect, layout.LabelRect })
                {
                    Point[] corners =
                    [
                        new Point(rect.Left, rect.Top),
                        new Point(rect.Right, rect.Top),
                        new Point(rect.Left, rect.Bottom),
                        new Point(rect.Right, rect.Bottom)
                    ];
                    foreach (Point p in corners)
                    {
                        float dx = p.X - cx, dy = p.Y - cy;
                        Assert.True(dx * dx + dy * dy <= r * r + 0.5f,
                            $"Corner ({p.X},{p.Y}) spilled outside plate circle (cx={cx}, cy={cy}, r={r}) for count={count}, size={size}.");
                    }
                }
            }
        }
    }

    [Fact]
    public void MainWindow_ColumnsAlignWithHeaders_StatusTagsEqualWidth_CardsAndLogoAligned()
    {
        RunSta(() =>
        {
            var settings = new HelperSettings { Install = new string('a', 32) };
            var snapChars = new List<CharacterRecord>();
            for (int i = 1; i <= 7; i++)
            {
                string name = $"Testchar {(char)('A' + i - 1)}";
                bool listMe = i <= 6;
                bool wasDriver = i == 1;
                snapChars.Add(new CharacterRecord(name, "EU-PvE", listMe, wasDriver));
                settings.Characters.Add(new CharacterChoice
                {
                    Name = name,
                    Realm = "EU-PvE",
                    Faction = i % 2 == 0 ? "A" : "H",
                    Role = wasDriver ? "d" : "r",
                    Ticked = i <= 5 && listMe,
                    WasListed = i <= 4 && listMe
                });
            }

            var game = new GameInstallInfo(true, Path.Combine(Path.GetTempPath(), "wow-fixture", "_forever_"), "2.6.1", 16001, Array.Empty<string>(), null);
            var engine = new FakeEngine(settings, game, [new AccountSnapshot("ACC1", "EU-PvE", snapChars, Array.Empty<DriverSighting>())]);
            engine.MutableHeldLists[("EU-PvE", "H")] = new RealmList(1, 1765093320, "EU-PvE", "H", [new ListEntry("Testchar A", "d", 1765091400, 3)]);

            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);
            Application.DoEvents();

            TableLayoutPanel charsTable = form.Controls.Find("charsTable", true).OfType<TableLayoutPanel>().Single();
            Assert.Equal(8, charsTable.RowCount); // 1 header + 7 rows
            int[] headerLefts = new int[5];
            for (int c = 0; c < 5; c++)
            {
                Control hdr = charsTable.GetControlFromPosition(c, 0)!;
                headerLefts[c] = hdr.Left;
            }
            for (int r = 1; r < 8; r++)
            {
                for (int c = 0; c < 5; c++)
                {
                    Control cell = charsTable.GetControlFromPosition(c, r)!;
                    Assert.Equal(headerLefts[c], cell.Left);
                }
            }

            var statusTags = form.Controls.OfType<Control>()
                .SelectMany(c => GetAllControls(form))
                .Where(c => c.Name.StartsWith("statusTag_", StringComparison.Ordinal))
                .Distinct()
                .ToList();
            Assert.Equal(7, statusTags.Count);
            int expectedStatusW = statusTags[0].Width;
            Assert.True(expectedStatusW >= TextRenderer.MeasureText("Not on the list", WuberTheme.EyebrowFont).Width);
            Assert.All(statusTags, t => Assert.Equal(expectedStatusW, t.Width));

            var cards = GetAllControls(form).OfType<CardPanel>().ToList();
            Assert.Equal(3, cards.Count);
            Assert.All(cards, card => Assert.Equal(cards[0].Left, card.Left));
            Assert.All(cards, card => Assert.Equal(cards[0].Padding, card.Padding));

            PictureBox logo = GetAllControls(form).OfType<PictureBox>().Single(p => p.Name == "headerLogo");
            Assert.True(logo.Height >= 50);
            Assert.Equal(cards[0].PointToScreen(Point.Empty).X, logo.PointToScreen(Point.Empty).X);

            Label sentLbl = GetAllControls(form).OfType<Label>().Single(l => l.Name == "sentSummaryLabel");
            Assert.Equal(sentLbl.PointToScreen(Point.Empty).X, form.seeSentButton.PointToScreen(Point.Empty).X);
            Assert.Equal(cards[0].PointToScreen(new Point(cards[0].Width, 0)).X,
                form.websiteButton.PointToScreen(new Point(form.websiteButton.Width, 0)).X);
        });
    }

    [Fact]
    public void MainWindow_LogoAndPortalBadge_ScaleWithDpi96_144_192()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            engine.Settings.Characters.Add(new CharacterChoice
            {
                Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true
            });
            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);
            Application.DoEvents();

            PictureBox logo = GetAllControls(form).OfType<PictureBox>().Single(p => p.Name == "headerLogo");
            PortalControl portal = GetAllControls(form).OfType<PortalControl>().Single();

            foreach (int dpi in new[] { 96, 144, 192 })
            {
                form.ApplyDpiScale(dpi);
                Application.DoEvents();

                int expectedLogo = WuberTheme.LogicalToDevicePx(56, dpi);
                int expectedPortal = WuberTheme.LogicalToDevicePx(96, dpi);
                Assert.InRange(Math.Abs(logo.Height - expectedLogo), 0, 1);
                Assert.InRange(Math.Abs(portal.Width - expectedPortal), 0, 1);

                foreach (int count in new[] { 0, 7, 99, 1234 })
                {
                    PortalControl.BadgeLayout layout = PortalControl.ComputeBadgeLayout(
                        portal.Width, portal.Height, PortalControl.FormatBadgeCount(count), WuberTheme.HeadingFont.FontFamily);
                    float cx = layout.Plate.X + layout.Plate.Width / 2f;
                    float cy = layout.Plate.Y + layout.Plate.Height / 2f;
                    float r = layout.Plate.Width / 2f;
                    foreach (Rectangle rect in new[] { layout.NumberRect, layout.LabelRect })
                    {
                        foreach (Point p in new[] {
                            new Point(rect.Left, rect.Top), new Point(rect.Right, rect.Top),
                            new Point(rect.Left, rect.Bottom), new Point(rect.Right, rect.Bottom) })
                        {
                            float dx = p.X - cx, dy = p.Y - cy;
                            Assert.True(dx * dx + dy * dy <= r * r + 0.5f,
                                $"Badge spilled outside plate at dpi={dpi}, count={count}.");
                        }
                    }
                }
            }
        });
    }

    [Fact]
    public void MainWindow_EmptyHeldLists_StillShowsRealmFactionZeroSummaryLine()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            engine.Settings.Characters.Add(new CharacterChoice
            {
                Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true
            });
            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);
            Application.DoEvents();

            Assert.Contains("List not fetched yet", form.GetListSummaryText(), StringComparison.Ordinal);
            Assert.DoesNotContain("0 drivers", form.GetListSummaryText(), StringComparison.Ordinal);

            engine.MutableHeldLists[("EU-PvE", "H")] = new RealmList(1, 1765093320, "EU-PvE", "H", Array.Empty<ListEntry>());
            engine.MutableLastFetchedAt = new DateTimeOffset(2026, 12, 8, 10, 54, 0, TimeSpan.Zero);
            form.RefreshView();
            Application.DoEvents();

            Assert.Contains("EU-PvE Horde: 0 drivers, 0 riders, 0 clickers", form.GetListSummaryText(), StringComparison.Ordinal);
            Assert.Contains("Fetched ", form.GetListSummaryText(), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void MainWindow_TitleMatchesAssemblyVersion()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);
            Application.DoEvents();

            Label titleLbl = GetAllControls(form).OfType<Label>().Single(l => l.Name == "headerTitleLabel");
            Assert.Equal($"Wuber Helper {Program.GetDisplayVersion()}", titleLbl.Text);
        });
    }

    [Fact]
    public void MainWindow_CachedDataLuaWith304_ShowsCountsBadgeAndFetchedTime()
    {
        RunSta(() =>
        {
            FakeEngine engine = CreateFirstRunEngine();
            engine.Settings.Characters.Add(new CharacterChoice
            {
                Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true
            });
            engine.MutableHeldLists[("EU-PvE", "H")] = new RealmList(1, 1765093320, "EU-PvE", "H", [
                new ListEntry("Mia Farwalker", "d", 1765091400, 3),
                new ListEntry("Dan Oakhollow", "r", 0, 0),
                new ListEntry("Tia Stonepath", "r", 0, 0),
                new ListEntry("Leo Ashgrove", "r", 0, 0),
                new ListEntry("Eva Brightwood", "r", 0, 0)
            ]);
            engine.MutableLastFetchedAt = new DateTimeOffset(2026, 12, 8, 10, 54, 0, TimeSpan.Zero);

            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);
            Application.DoEvents();

            Assert.Contains("EU-PvE Horde: 1 driver, 4 riders, 0 clickers", form.GetListSummaryText(), StringComparison.Ordinal);
            Assert.Contains("Fetched ", form.GetListSummaryText(), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void MainWindow_OpenWebsiteButton_OpensHelperPage()
    {
        RunSta(() =>
        {
            Assert.Equal("https://wuber.io/helper/", MainWindow.WebsiteUrl);
            FakeEngine engine = CreateFirstRunEngine();
            string? opened = null;
            using var form = new MainWindow(engine, new FakeStartupRegistry(), openUrl: u => opened = u);
            ShowOffScreen(form);
            Application.DoEvents();

            form.websiteButton.PerformClick();
            Application.DoEvents();
            Assert.Equal("https://wuber.io/helper/", opened);
        });
    }

    [Fact]
    public void MainWindow_DuplicateCharacterAcrossSnapshots_ListMeOffWinsAndUsesLastKnownListMeWhenAbsent()
    {
        RunSta(() =>
        {
            var settings = new HelperSettings
            {
                Install = new string('a', 32),
                Characters =
                [
                    new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, LastKnownListMe = true },
                    new CharacterChoice { Name = "Dan Oakhollow", Realm = "EU-PvE", Faction = "H", Role = "r", Ticked = false, LastKnownListMe = false }
                ]
            };
            var game = new GameInstallInfo(true, Path.Combine(Path.GetTempPath(), "wow-fixture", "_forever_"), "2.6.1", 16001, Array.Empty<string>(), null);
            var snap1 = new AccountSnapshot("ACC1", "EU-PvE", [new CharacterRecord("Mia Farwalker", "EU-PvE", true, true)], Array.Empty<DriverSighting>());
            var snap2 = new AccountSnapshot("ACC2", "EU-PvE", [new CharacterRecord("Mia Farwalker", "EU-PvE", false, true)], Array.Empty<DriverSighting>());
            var engine = new FakeEngine(settings, game, [snap1, snap2]);

            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);
            Application.DoEvents();

            Assert.Equal("\"List me\" is off in Wuber", form.GetCharacterStatusText("Mia Farwalker"));
            Assert.False(form.GetCharacterCheckBox("Mia Farwalker")!.Enabled);
            Assert.Equal("\"List me\" is off in Wuber", form.GetCharacterStatusText("Dan Oakhollow"));
            Assert.False(form.GetCharacterCheckBox("Dan Oakhollow")!.Enabled);
        });
    }

    [Fact]
    public void MainWindow_UntickWhilePaused_ShowsWaitingToSend_ResumeTriggersSync()
    {
        RunSta(() =>
        {
            var settings = new HelperSettings
            {
                Install = new string('a', 32),
                Paused = true,
                Characters =
                [
                    new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true }
                ]
            };
            var game = new GameInstallInfo(true, Path.Combine(Path.GetTempPath(), "wow-fixture", "_forever_"), "2.6.1", 16001, Array.Empty<string>(), null);
            var snap = new AccountSnapshot("ACC1", "EU-PvE", [new CharacterRecord("Mia Farwalker", "EU-PvE", true, true)], Array.Empty<DriverSighting>());
            var engine = new FakeEngine(settings, game, [snap]);

            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);
            Application.DoEvents();

            form.GetCharacterCheckBox("Mia Farwalker")!.Checked = false;
            Application.DoEvents();

            Assert.True(settings.Characters[0].PendingOff);
            Assert.Equal(0, engine.SyncCount);
            Assert.Equal("Waiting to send", form.GetCharacterStatusText("Mia Farwalker"));

            form.pauseButton.PerformClick();
            Application.DoEvents();

            Assert.False(settings.Paused);
            Assert.Equal(1, engine.SyncCount);
        });
    }

    [Fact]
    public void MainWindow_PendingForget_ShowsWaitingToSendAndSentLabelNote()
    {
        RunSta(() =>
        {
            var settings = new HelperSettings
            {
                Install = new string('a', 32),
                PendingForget = true,
                Characters =
                [
                    new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = false, WasListed = true }
                ]
            };
            var game = new GameInstallInfo(true, Path.Combine(Path.GetTempPath(), "wow-fixture", "_forever_"), "2.6.1", 16001, Array.Empty<string>(), null);
            var snap = new AccountSnapshot("ACC1", "EU-PvE", [new CharacterRecord("Mia Farwalker", "EU-PvE", true, true)], Array.Empty<DriverSighting>());
            var engine = new FakeEngine(settings, game, [snap]);

            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);
            Application.DoEvents();

            Assert.Equal("Waiting to send", form.GetCharacterStatusText("Mia Farwalker"));
            Assert.Contains("Take all my names off is waiting to send.", form.GetSentText(), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void MainWindow_TickedBeforeFirstSendSucceeds_ShowsWaitingToSend()
    {
        RunSta(() =>
        {
            var settings = new HelperSettings
            {
                Install = new string('a', 32),
                Characters =
                [
                    new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = false }
                ]
            };
            var game = new GameInstallInfo(true, Path.Combine(Path.GetTempPath(), "wow-fixture", "_forever_"), "2.6.1", 16001, Array.Empty<string>(), null);
            var snap = new AccountSnapshot("ACC1", "EU-PvE", [new CharacterRecord("Mia Farwalker", "EU-PvE", true, true)], Array.Empty<DriverSighting>());
            var engine = new FakeEngine(settings, game, [snap]);

            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);
            Application.DoEvents();

            Assert.Equal("Waiting to send", form.GetCharacterStatusText("Mia Farwalker"));

            settings.Characters[0].WasListed = true;
            form.RefreshView();
            Assert.Equal("On the list", form.GetCharacterStatusText("Mia Farwalker"));
        });
    }

    [Fact]
    public async Task TrayApp_MissingGameFolderAndZeroChars_RetriesPendingRemovals()
    {
        var settings = new HelperSettings
        {
            Install = new string('a', 32),
            PendingForget = true,
            Characters = []
        };
        Assert.True(TrayApp.ShouldRunPeriodicSync(settings));

        var hitForget = false;
        var handler = new DelegateHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/v1/forget") hitForget = true;
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true}""", System.Text.Encoding.UTF8, "application/json")
            };
        });
        using var client = new ListClient(handler, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
        string temp = Path.Combine(Path.GetTempPath(), "wuber-tray-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var coreEngine = new Engine(settings, client, new SendLog(Path.Combine(temp, "sent.log")), Path.Combine(temp, "settings.json"));
            var missingGame = new GameInstallInfo(false, null, null, null, Array.Empty<string>(), null);
            using var adapter = new CoreEngineAdapter(settings, client, coreEngine, missingGame);

            bool ok = await adapter.SyncAsync();
            Assert.True(ok);
            Assert.True(hitForget);
            Assert.False(settings.PendingForget);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public void AppManifest_VersionIs1080()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        string manifestPath = Path.Combine(repoRoot, "WuberHelper", "app.manifest");
        string xml = File.ReadAllText(manifestPath);
        Assert.Contains("version=\"1.1.7.0\"", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void MainWindow_TickedSentUnconfirmed_UntickQueuesPendingOffAndShowsWaitingToSend()
    {
        RunSta(() =>
        {
            var settings = new HelperSettings
            {
                Install = new string('a', 32),
                Paused = true,
                Characters =
                [
                    new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = false, SentUnconfirmed = true }
                ]
            };
            var game = new GameInstallInfo(true, Path.Combine(Path.GetTempPath(), "wow-fixture", "_forever_"), "2.6.1", 16001, Array.Empty<string>(), null);
            var snap = new AccountSnapshot("ACC1", "EU-PvE", [new CharacterRecord("Mia Farwalker", "EU-PvE", true, true)], Array.Empty<DriverSighting>());
            var engine = new FakeEngine(settings, game, [snap]);

            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);
            Application.DoEvents();

            Assert.Equal("Waiting to send", form.GetCharacterStatusText("Mia Farwalker"));

            form.GetCharacterCheckBox("Mia Farwalker")!.Checked = false;
            Application.DoEvents();

            Assert.True(settings.Characters[0].PendingOff);
            Assert.True(settings.HasPendingRemovals);
            Assert.Equal("Waiting to send", form.GetCharacterStatusText("Mia Farwalker"));
        });
    }

    [Fact]
    public void MainWindow_RemovalNotice_KeepItListed_KeepsTickedSetsRelistAndClearsNotice()
    {
        RunSta(() =>
        {
            var settings = new HelperSettings
            {
                Install = new string('a', 32),
                Characters =
                [
                    new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true, RemovalAsked = true }
                ]
            };
            var game = new GameInstallInfo(true, Path.Combine(Path.GetTempPath(), "wow-fixture", "_forever_"), "2.6.1", 16001, Array.Empty<string>(), null);
            var snap = new AccountSnapshot("ACC1", "EU-PvE", [new CharacterRecord("Mia Farwalker", "EU-PvE", true, true)], Array.Empty<DriverSighting>());
            var engine = new FakeEngine(settings, game, [snap]);

            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);
            Application.DoEvents();

            Assert.True(form.removalNoticeRow.Visible);
            Assert.Equal("Someone asked to remove Mia Farwalker from the list", form.removalNoticeLabel.Text);
            Assert.Equal("Keep it listed", form.keepListedButton.Text);
            Assert.Equal("Remove it", form.removeListedButton.Text);

            form.keepListedButton.PerformClick();
            Application.DoEvents();

            Assert.True(settings.Characters[0].Ticked);
            Assert.True(settings.Characters[0].PendingRelist);
            Assert.False(settings.Characters[0].RemovalAsked);
            Assert.False(form.removalNoticeRow.Visible);
            Assert.Equal(1, engine.SyncCount);

            SendPayload payload = PayloadBuilder.Build([snap], settings, new Dictionary<(string, string), RealmList>());
            PayloadChar sentChar = Assert.Single(payload.Chars);
            Assert.Equal("Mia Farwalker", sentChar.Name);
            Assert.True(sentChar.Relist);
        });
    }

    [Fact]
    public void MainWindow_RemovalNotice_RemoveIt_UnticksEmitsOwnerOffAndDismissesNotice()
    {
        RunSta(() =>
        {
            var settings = new HelperSettings
            {
                Install = new string('a', 32),
                Characters =
                [
                    new CharacterChoice { Name = "Mia Farwalker", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true, RemovalAsked = true }
                ]
            };
            var game = new GameInstallInfo(true, Path.Combine(Path.GetTempPath(), "wow-fixture", "_forever_"), "2.6.1", 16001, Array.Empty<string>(), null);
            var snap = new AccountSnapshot("ACC1", "EU-PvE", [new CharacterRecord("Mia Farwalker", "EU-PvE", true, true)], Array.Empty<DriverSighting>());
            var engine = new FakeEngine(settings, game, [snap]);

            using var form = new MainWindow(engine, new FakeStartupRegistry());
            ShowOffScreen(form);
            Application.DoEvents();

            Assert.True(form.removalNoticeRow.Visible);

            form.removeListedButton.PerformClick();
            Application.DoEvents();

            Assert.False(settings.Characters[0].Ticked);
            Assert.True(settings.Characters[0].PendingOff);
            Assert.True(settings.Characters[0].PendingOwnerOff);
            Assert.False(settings.Characters[0].RemovalAsked);
            Assert.False(form.removalNoticeRow.Visible);
            Assert.Equal(1, engine.SyncCount);

            SendPayload payload = PayloadBuilder.Build([snap], settings, new Dictionary<(string, string), RealmList>());
            Assert.Empty(payload.Chars);
            PayloadOff sentOff = Assert.Single(payload.Off);
            Assert.Equal("Mia Farwalker", sentOff.Name);
            Assert.True(sentOff.OwnerOff);
            string json = PayloadBuilder.Serialize(payload);
            Assert.Contains("\"owner_off\":true", json);
        });
    }

    private sealed class DelegateHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(fn(request));
    }

    private static IEnumerable<Control> GetAllControls(Control root)
    {
        foreach (Control c in root.Controls)
        {
            yield return c;
            foreach (Control child in GetAllControls(c)) yield return child;
        }
    }
}

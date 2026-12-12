using System.Drawing;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using WuberHelper.Core;
using WuberHelper.RealFolders;
using Xunit;

namespace WuberHelper.Tests;

/// <summary>
/// The real Helper (its own engine, folder search, file reader and writer; only the web is a stand-in) run from
/// first-time setup to the main window against game folders shaped like real ones (RealFolders/WtfTree.cs).
/// Every character must be on screen once, with the realm type and role its saved file gives it.
/// </summary>
[Collection("Windows")]
public sealed class RealFoldersWindowTests
{
    /// <summary>The list service: accepts every send and hands out a one-name list for any realm type and side.</summary>
    private sealed class FakeService : HttpMessageHandler
    {
        private readonly object _gate = new();
        private readonly List<string> _sendBodies = new();

        public IReadOnlyList<string> SendBodies { get { lock (_gate) return _sendBodies.ToList(); } }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post)
            {
                string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
                if (path == "/v1/send") lock (_gate) _sendBodies.Add(body);
                return Json("""{"ok":true}""");
            }
            string[] parts = path.Split('/');
            if (parts.Length == 5 && parts[2] == "list" && parts[4].EndsWith(".json", StringComparison.Ordinal))
                return Json($$"""{"v":1,"made":1765093320,"realm":"{{parts[3]}}","faction":"{{parts[4][..^5]}}","names":[["Wyn Tallowmere","d",1765091400,3]]}""");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Json(string json) =>
            new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private sealed class NoStartup : IStartupRegistry
    {
        public bool IsEnabled() => false;
        public void SetEnabled(bool enabled) { }
    }

    /// <summary>One Helper install pointed at one game folder. Its settings and send log live in the fixture's temp folder.</summary>
    private sealed class Helper : IDisposable
    {
        private readonly ListClient _client;
        public FakeService Service { get; } = new();
        public HelperSettings Settings { get; }
        public CoreEngineAdapter Engine { get; }
        public string SettingsPath { get; }

        public Helper(WtfTree tree, string? pickedFolder, bool searchFirst = true)
        {
            string home = Path.Combine(tree.Root, "helper-home");
            Directory.CreateDirectory(home);
            SettingsPath = Path.Combine(home, "settings.json");
            Settings = new HelperSettings { Install = new string('a', 32), GameFolder = pickedFolder };
            _client = new ListClient(Service, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"), "1.1.0");
            var log = new SendLog(Path.Combine(home, "sent.log"));
            var engine = new Engine(Settings, _client, log, SettingsPath);
            // Never this PC's own game: the registry and the default path are pointed at nothing.
            GameInstallInfo Search(string? folder) => GameFolders.Find(folder, () => null, tree.NoGameHere);
            Engine = new CoreEngineAdapter(Settings, _client, engine, searchFirst ? Search(pickedFolder) : GameInstallInfo.NotFound("not looked for yet"), SettingsPath, Search, log);
        }

        public void Dispose()
        {
            Engine.Dispose();
            _client.Dispose();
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
        Application.DoEvents();
    }

    private static void PumpUntil(Func<bool> done, string what)
    {
        DateTime giveUp = DateTime.UtcNow.AddSeconds(30);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < giveUp, "Timed out waiting for " + what);
            Application.DoEvents();
            Thread.Sleep(10);
        }
        Application.DoEvents();
    }

    private static bool Listable(Expected c) => c.Realm == AccountSnapshot.UnknownRealmType || ListRules.IsValidRealmType(c.Realm);

    private static void AssertEachOnce(IReadOnlyList<ShownCharacter> rows, IEnumerable<Expected> expected, string window)
    {
        List<string> shown = rows.Select(r => r.Name.ToLowerInvariant()).OrderBy(n => n, StringComparer.Ordinal).ToList();
        List<string> want = expected.Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.True(want.SequenceEqual(shown), $"{window} shows [{string.Join(", ", shown)}] but the game folder holds [{string.Join(", ", want)}]");
    }

    private static ShownCharacter Row(IReadOnlyList<ShownCharacter> rows, string name) =>
        rows.Single(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// First-time setup, then the main window, as a player would go through them: look at the rows, pick what the
    /// game did not name, tick everyone who can be ticked, press Join, and look at the main window.
    /// </summary>
    private static void SetupThenMainWindow(RealFolderScenario s) => RunSta(() =>
    {
        using var helper = new Helper(s.Tree, s.Tree.GameRoot);
        bool joined = false;
        using (var setup = new FirstRunWindow(helper.Engine, () => joined = true))
        {
            ShowOffScreen(setup);
            IReadOnlyList<ShownCharacter> rows = setup.ShownRows;
            AssertEachOnce(rows, s.Characters, "Setup");
            string line = "Game folder found. Wuber 2.6.4 found.";
            if (s.SavedFiles > 1) line += $" Characters from {s.ReadableFiles} of {s.SavedFiles} account folders.";
            Assert.Equal(line, setup.GameLineText);

            foreach (Expected want in s.Characters)
            {
                ShownCharacter row = Row(rows, want.Name);
                string realm = ListRules.IsValidRealmType(want.Realm) ? want.Realm
                    : want.Realm == AccountSnapshot.UnknownRealmType ? FirstRunWindow.PickRealm : FirstRunWindow.RealmNotListedYet;
                Assert.Equal((want.Name, realm, FirstRunWindow.PickSide, want.Driver ? "Driver" : "Rider", want.ListMe && Listable(want)),
                    (want.Name, row.RealmText, row.SideText, row.RoleText, row.CanTick));
            }
            Assert.True(setup.joinButton.Enabled);

            foreach (Expected want in s.Characters.Where(c => c.ListMe && Listable(c)))
            {
                if (want.Realm == AccountSnapshot.UnknownRealmType) setup.GetCharacterRealmComboBox(want.Name)!.SelectedItem = "EU-PvP";
                setup.GetCharacterSideComboBox(want.Name)!.SelectedItem = "Alliance";
                setup.GetCharacterCheckBox(want.Name)!.Checked = true;
            }
            Application.DoEvents();
            setup.joinButton.PerformClick();
            PumpUntil(() => joined, "the Join to finish");
            Assert.False(setup.pickNoteLabel.Visible, setup.pickNoteLabel.Text);
        }

        List<Expected> kept = s.Characters.Where(Listable).ToList();
        List<Expected> ticked = kept.Where(c => c.ListMe).ToList();
        string PickedRealm(Expected c) => ListRules.IsValidRealmType(c.Realm) ? c.Realm : "EU-PvP";

        // Saved once each, and saved to this fixture's settings file (not this PC's own).
        Assert.Equal(kept.Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal), helper.Settings.Characters.Select(c => c.Name.ToLowerInvariant()).OrderBy(n => n, StringComparer.Ordinal));
        Assert.True(File.Exists(helper.SettingsPath));

        // Sent once each, with the realm type, side and role shown in setup.
        string body = Assert.Single(helper.Service.SendBodies);
        using (JsonDocument doc = JsonDocument.Parse(body))
        {
            var sent = doc.RootElement.GetProperty("chars").EnumerateArray()
                .Select(e => (Name: e.GetProperty("name").GetString()!, Realm: e.GetProperty("realm").GetString()!, Side: e.GetProperty("faction").GetString()!, Role: e.GetProperty("role").GetString()!))
                .Select(c => (Name: c.Name.ToLowerInvariant(), c.Realm, c.Side, c.Role))
                .OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
            Assert.Equal(ticked.OrderBy(c => c.Name, StringComparer.Ordinal).Select(c => (c.Name, PickedRealm(c), "A", c.Driver ? "d" : "r")).ToList(), sent);
            Assert.Equal(0, doc.RootElement.GetProperty("off").GetArrayLength());
        }

        // The list came back and was written where the game reads it.
        string data = File.ReadAllText(s.Tree.HelperDataFile);
        Assert.Contains("Wyn Tallowmere|d|1765091400|3", data, StringComparison.Ordinal);

        using var main = new MainWindow(helper.Engine, new NoStartup());
        ShowOffScreen(main);
        IReadOnlyList<ShownCharacter> mainRows = main.ShownRows;
        AssertEachOnce(mainRows, kept, "The main window");
        foreach (Expected want in kept)
        {
            ShownCharacter row = Row(mainRows, want.Name);
            bool picked = want.ListMe;
            string realm = picked || ListRules.IsValidRealmType(want.Realm) ? PickedRealm(want) : FirstRunWindow.PickRealm;
            Assert.Equal((want.Name, realm, picked ? "Alliance" : FirstRunWindow.PickSide, want.Driver ? "Driver" : "Rider", want.ListMe, want.ListMe ? "On the list" : "\"List me\" is off in Wuber"),
                (want.Name, row.RealmText, row.SideText, row.RoleText, row.Ticked, row.Status));
        }

        // Looking again (the window redraws every minute) changes nothing and sends nothing.
        main.RefreshView();
        Application.DoEvents();
        AssertEachOnce(main.ShownRows, kept, "The main window, drawn again,");
        Assert.Single(helper.Service.SendBodies);
    });

    [Fact]
    public void SeveralAccounts_NumberedAndNamed_OnAnotherDrive()
    {
        using RealFolderScenario s = RealFolderScenarios.SeveralAccounts();
        SetupThenMainWindow(s);
    }

    [LinksFact]
    public void AccountFoldersThatAreJunctionsAndLinks()
    {
        using RealFolderScenario s = RealFolderScenarios.Junctions();
        SetupThenMainWindow(s);
    }

    [Fact]
    public void AccountFolderCopiedToASecondAccount()
    {
        using RealFolderScenario s = RealFolderScenarios.CopiedAccount();
        SetupThenMainWindow(s);
    }

    [Fact]
    public void OddAndMissingValues()
    {
        using RealFolderScenario s = RealFolderScenarios.OddAndMissingValues();
        SetupThenMainWindow(s);
    }

    [Fact]
    public void OldWuberSavedFiles()
    {
        using RealFolderScenario s = RealFolderScenarios.OldWuberFiles();
        SetupThenMainWindow(s);
    }

    [Fact]
    public void VeryLargeFiles()
    {
        using RealFolderScenario s = RealFolderScenarios.VeryLargeFiles();
        SetupThenMainWindow(s);
    }

    [Fact]
    public void ReadOnlyFiles_TheListStillReachesTheGame_AndTheSavedFilesAreLeftAlone()
    {
        using RealFolderScenario s = RealFolderScenarios.ReadOnlyFiles();
        string savedBefore = File.ReadAllText(s.Tree.SavedFile("LOCKED"));
        SetupThenMainWindow(s);
        Assert.Equal(savedBefore, File.ReadAllText(s.Tree.SavedFile("LOCKED")));
        Assert.True(File.GetAttributes(s.Tree.SavedFile("LOCKED")).HasFlag(FileAttributes.ReadOnly));
    }

    [Fact]
    public void SettingsFromTheVersionThatSavedACopiedCharacterTwice_ShowItOnce()
    {
        using RealFolderScenario s = RealFolderScenarios.CopiedAccount();
        RunSta(() =>
        {
            using var helper = new Helper(s.Tree, s.Tree.GameRoot);
            // What setup saved before: the character with its realm type, and its twin from the copied folder with nothing picked.
            helper.Settings.Characters.AddRange([
                new CharacterChoice { Name = "ivo brightwater", Realm = "EU-PvE", RealmPicked = true, Faction = "H", Role = "d", Ticked = true, WasListed = true },
                new CharacterChoice { Name = "ivo brightwater", Realm = string.Empty, Faction = string.Empty, Role = "d" },
                new CharacterChoice { Name = "lena duskmoor", Realm = "EU-PvP", RealmPicked = true, Faction = "H", Role = "r", Ticked = true, WasListed = true },
                new CharacterChoice { Name = "lena duskmoor", Realm = string.Empty, Faction = string.Empty, Role = "r" },
                new CharacterChoice { Name = "juna marrowick", Realm = "US-PvE", RealmPicked = true, Faction = "H", Role = "d", Ticked = true, WasListed = true },
            ]);

            using var main = new MainWindow(helper.Engine, new NoStartup());
            ShowOffScreen(main);

            AssertEachOnce(main.ShownRows, s.Characters, "The main window");
            Assert.All(main.ShownRows, r => Assert.Equal("On the list", r.Status));
        });
    }

    [Fact]
    public void FirstSavedFile_ThatAppearsAfterTheHelperStarted_ShowsInSetupWithoutARestart()
    {
        using WtfTree tree = new();
        RunSta(() =>
        {
            // Wuber is installed but the player has not logged in with it yet: no saved file anywhere.
            using var helper = new Helper(tree, tree.GameRoot);
            using (var before = new FirstRunWindow(helper.Engine))
            {
                ShowOffScreen(before);
                Assert.Empty(before.ShownRows);
                Assert.False(before.joinButton.Enabled);

                // They play, log out, and come back to the window that is still open.
                tree.Account("12345#1", SavedLua.Text([new SavedChar("ivo brightwater", "EU-PvE", Drive: true), new SavedChar("lena duskmoor")]));
                typeof(Form).GetMethod("OnActivated", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(before, [EventArgs.Empty]);
                Application.DoEvents();
                Assert.Equal(["ivo brightwater", "lena duskmoor"], before.ShownRows.Select(r => r.Name).ToArray());
                Assert.True(before.joinButton.Enabled);
            }

            // Or they closed it and open it again from the tray.
            tree.Account("12345#2", SavedLua.Text([new SavedChar("oren ashfield", "US-PvP", Drive: true)]));
            using var again = new FirstRunWindow(helper.Engine);
            ShowOffScreen(again);
            Assert.Equal(["ivo brightwater", "lena duskmoor", "oren ashfield"], again.ShownRows.Select(r => r.Name).ToArray());
            Assert.Equal("Game folder found. Wuber 2.6.4 found. Characters from 2 of 2 account folders.", again.GameLineText);
        });
    }

    [Fact]
    public void SecondAccountFolder_ThatAppearsAfterSetup_ShowsInTheMainWindowWithoutARestart()
    {
        using WtfTree tree = new();
        tree.Account("12345#1", SavedLua.Text([new SavedChar("ivo brightwater", "EU-PvE", Drive: true)]));
        RunSta(() =>
        {
            using var helper = new Helper(tree, tree.GameRoot);
            helper.Settings.Characters.Add(new CharacterChoice { Name = "ivo brightwater", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true });
            using var main = new MainWindow(helper.Engine, new NoStartup());
            ShowOffScreen(main);
            Assert.Equal(["ivo brightwater"], main.ShownRows.Select(r => r.Name).ToArray());

            // A second subscription is played for the first time while the Helper keeps running.
            tree.Account("12345#2", SavedLua.Text([new SavedChar("oren ashfield", "US-PvP", Drive: true), new SavedChar("ivo brightwater", "EU-PvE", Drive: true)]));
            main.RefreshView();
            Application.DoEvents();

            Assert.Equal(["ivo brightwater", "oren ashfield"], main.ShownRows.Select(r => r.Name).ToArray());
            ShownCharacter oren = Row(main.ShownRows, "oren ashfield");
            Assert.Equal(("US-PvP", FirstRunWindow.PickSide, "Driver", false), (oren.RealmText, oren.SideText, oren.RoleText, oren.Ticked));
            Assert.Equal(2, helper.Engine.GameInfo.SavedFiles.Count);
        });
    }

    [Fact]
    public void WuberPutIntoTheGameFolder_AfterTheHelperStarted_IsFoundWithoutARestart()
    {
        using WtfTree tree = new(installWuber: false);
        RunSta(() =>
        {
            using var helper = new Helper(tree, tree.GameRoot);
            using (var before = new FirstRunWindow(helper.Engine))
            {
                ShowOffScreen(before);
                Assert.Equal("Game folder not found.", before.GameLineText);
            }

            tree.InstallWuber();
            tree.Account("12345#1", SavedLua.Text([new SavedChar("ivo brightwater", "EU-PvE", Drive: true)]));
            using var again = new FirstRunWindow(helper.Engine);
            ShowOffScreen(again);

            Assert.Equal("Game folder found. Wuber 2.6.4 found.", again.GameLineText);
            Assert.Equal(["ivo brightwater"], again.ShownRows.Select(r => r.Name).ToArray());
        });
    }

    [Fact]
    public void FolderPickedInSetup_DeepInsideAGameOnAnotherDrive_FindsTheGameAndItsCharacters()
    {
        using RealFolderScenario s = RealFolderScenarios.SeveralAccounts();
        RunSta(() =>
        {
            using var helper = new Helper(s.Tree, pickedFolder: null);
            Assert.False(helper.Engine.GameInfo.Found);

            // What the "Show me your World of Warcraft folder" button does with the folder the player picked.
            helper.Engine.UpdateGameFolder(Path.Combine(s.Tree.Client, "Interface", "AddOns"));
            using var setup = new FirstRunWindow(helper.Engine);
            ShowOffScreen(setup);

            Assert.True(helper.Engine.GameInfo.Found);
            AssertEachOnce(setup.ShownRows, s.Characters, "Setup");
        });
    }
}

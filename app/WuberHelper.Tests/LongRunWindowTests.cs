using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Tests;

/// <summary>
/// Helper 1.1.4: the window is redrawn for days while it sits in the tray. A redraw must not leave window or drawing
/// handles behind, and the portal must not turn while nobody can see it.
/// </summary>
[Collection("Windows")]
public sealed class LongRunWindowTests
{
    [DllImport("user32.dll")] private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);
    private const uint GdiObjects = 0, UserObjects = 1;

    private static (uint Gdi, uint User) Handles()
    {
        IntPtr me = System.Diagnostics.Process.GetCurrentProcess().Handle;
        return (GetGuiResources(me, GdiObjects), GetGuiResources(me, UserObjects));
    }

    private sealed class Engine(HelperSettings settings) : IHelperEngine
    {
        public HelperSettings Settings { get; } = settings;
        public GameInstallInfo GameInfo { get; } = GameInstallInfo.NotFound("not looked for");
        public IReadOnlyDictionary<(string Realm, string Faction), RealmList> HeldLists { get; } = new Dictionary<(string Realm, string Faction), RealmList>();
        public DateTimeOffset? LastFetchedAt => null;
        public IReadOnlyList<string> ReadSendLog() => [];
        public void SetPaused(bool paused) => Settings.Paused = paused;
        public int Syncs, Saves;
        public Task<bool> SyncAsync(CancellationToken ct = default) { Syncs++; return Task.FromResult(true); }
        public Task<bool> RefreshAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<ApiResponse> ForgetAsync(CancellationToken ct = default) => Task.FromResult(new ApiResponse(true, 200, null));
        public void UpdateGameFolder(string? folder) { }
        public IReadOnlyList<AccountSnapshot> ReadSnapshots() => [];
        public void SaveSettings() => Saves++;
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
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    private static HelperSettings ThreeCharacters()
    {
        var settings = new HelperSettings { Install = "test" };
        settings.Characters.Add(new CharacterChoice { Name = "ivo brightwater", Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, RealmPicked = true });
        settings.Characters.Add(new CharacterChoice { Name = "lena duskmoor", Realm = "EU-PvP", Faction = "A", Role = "r", RealmPicked = true });
        settings.Characters.Add(new CharacterChoice { Name = "pim oakhollow", Realm = "EU-PvE", Faction = "A", Role = "c", RealmPicked = true });
        return settings;
    }

    [Fact]
    public void MainWindow_RedrawnManyTimes_LeavesNoHandlesBehind()
    {
        RunSta(() =>
        {
            using var window = new MainWindow(new Engine(ThreeCharacters()), new NoStartup());
            window.StartPosition = FormStartPosition.Manual;
            window.Location = new Point(-20000, -20000);
            window.Show();
            window.Hide(); // in the tray, where it spends most of its life
            for (int i = 0; i < 3; i++) { window.RefreshView(); Application.DoEvents(); }
            (uint gdi, uint user) = Handles();

            for (int i = 0; i < 40; i++) { window.RefreshView(); Application.DoEvents(); }
            Application.DoEvents();
            (uint gdiAfter, uint userAfter) = Handles();

            // Each redraw makes about 20 controls; before 1.1.4 the old ones kept their windows, about 800 here.
            Assert.True(userAfter <= user + 10, $"window handles grew from {user} to {userAfter} over 40 redraws");
            Assert.True(gdiAfter <= gdi + 10, $"drawing handles grew from {gdi} to {gdiAfter} over 40 redraws");
            Assert.Equal(3, window.ShownRows.Count);
        });
    }

    [Fact]
    public void MainWindow_Redraw_KeepsTheRowsAndChangesOnlyWhatDiffers()
    {
        RunSta(() =>
        {
            HelperSettings settings = ThreeCharacters();
            var engine = new Engine(settings);
            using var window = new MainWindow(engine, new NoStartup());
            window.StartPosition = FormStartPosition.Manual;
            window.Location = new Point(-20000, -20000);
            window.Show();
            Application.DoEvents();
            CheckBox ivo = window.GetCharacterCheckBox("ivo brightwater")!;
            ComboBox lenaRole = window.GetCharacterRoleComboBox("lena duskmoor")!;
            ComboBox pimSide = window.GetCharacterSideComboBox("pim oakhollow")!;
            int saves = engine.Saves, syncs = engine.Syncs;

            // Redrawn with nothing new: the same boxes, and setting them is not taken for the player's own clicks.
            for (int i = 0; i < 5; i++) { window.RefreshView(); Application.DoEvents(); }
            Assert.Same(ivo, window.GetCharacterCheckBox("ivo brightwater"));
            Assert.Same(lenaRole, window.GetCharacterRoleComboBox("lena duskmoor"));
            Assert.Equal((saves, syncs), (engine.Saves, engine.Syncs));

            // Changed elsewhere (a sync, the saved files): the same boxes show the new state, still without a save or sync.
            settings.Characters[0].Ticked = false;
            settings.Characters[1].Role = "c";
            settings.Characters[2].Faction = "H";
            window.RefreshView();
            Application.DoEvents();
            Assert.Same(ivo, window.GetCharacterCheckBox("ivo brightwater"));
            Assert.False(ivo.Checked);
            Assert.Equal("Clicker", lenaRole.SelectedItem);
            Assert.Equal("Horde", pimSide.SelectedItem);
            Assert.Equal((saves, syncs), (engine.Saves, engine.Syncs));
            IReadOnlyList<ShownCharacter> rows = window.ShownRows;
            Assert.Equal(["Clicker", "Horde"], new[] { rows[1].RoleText, rows[2].SideText });

            // The player's own pick still counts as one.
            lenaRole.SelectedIndex = 1;
            Application.DoEvents();
            Assert.Equal("r", settings.Characters[1].Role);
            Assert.True(engine.Saves > saves);
            window.AllowClose = true;
            window.Close();
        });
    }

    [Fact]
    public void MainWindow_Redraw_AddsAndTakesOffRowsInOrder()
    {
        RunSta(() =>
        {
            HelperSettings settings = ThreeCharacters();
            using var window = new MainWindow(new Engine(settings), new NoStartup());
            window.StartPosition = FormStartPosition.Manual;
            window.Location = new Point(-20000, -20000);
            window.Show();
            Application.DoEvents();
            CheckBox lena = window.GetCharacterCheckBox("lena duskmoor")!;
            CheckBox pim = window.GetCharacterCheckBox("pim oakhollow")!;

            settings.Characters.RemoveAt(1); // lena
            settings.Characters.Insert(0, new CharacterChoice { Name = "rook ashvale", Realm = "EU-PvP", Faction = "A", Role = "r", RealmPicked = true });
            window.RefreshView();
            Application.DoEvents();

            Assert.Equal(["rook ashvale", "ivo brightwater", "pim oakhollow"],
                window.ShownRows.Select(r => r.Name.ToLowerInvariant()).ToArray());
            Assert.Null(window.GetCharacterCheckBox("lena duskmoor"));
            Assert.True(lena.IsDisposed, "a row taken off is freed");
            Assert.Same(pim, window.GetCharacterCheckBox("pim oakhollow"));
            TableLayoutPanel table = window.Controls.Find("charsTable", true).OfType<TableLayoutPanel>().Single();
            Assert.Equal(4, table.RowCount); // the headings and three rows
            Assert.Same(window.GetCharacterCheckBox("rook ashvale"), table.GetControlFromPosition(0, 1));
            Assert.Same(pim, table.GetControlFromPosition(0, 3));
            Assert.Equal(5 * 4, table.Controls.Count);
            window.AllowClose = true;
            window.Close();
        });
    }

    [Fact]
    public void Portal_TurnsOnlyWhileItsWindowIsOnScreen()
    {
        RunSta(() =>
        {
            using var form = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ShowInTaskbar = false };
            var portal = new PortalControl(crestMode: false);
            form.Controls.Add(portal);
            Assert.False(portal.Animating); // not shown yet

            form.Show();
            Application.DoEvents();
            Assert.True(portal.Animating);

            form.Hide(); // closed to the tray
            Assert.False(portal.Animating);

            form.Show();
            Assert.True(portal.Animating);

            form.WindowState = FormWindowState.Minimized;
            Assert.False(portal.Animating);
            form.WindowState = FormWindowState.Normal;
            Assert.True(portal.Animating);

            portal.SetState(5, paused: true);
            Assert.False(portal.Animating);
            portal.SetState(5, paused: false);
            Assert.True(portal.Animating);
            form.Close();
        });
    }

    [Fact]
    public void ErrorLog_PastItsLimit_KeepsOneOldCopyAndStartsAgain()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wh-err-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(dir);
        try
        {
            string log = Path.Combine(dir, "error.log");
            string old = Path.Combine(dir, "error.old.log");
            File.WriteAllText(old, "the oldest copy");
            File.WriteAllText(log, new string('e', (int)Program.ErrorLogMaxBytes));

            Program.LogUnhandledError("UI", new InvalidOperationException("after the limit"), log);

            Assert.True(new FileInfo(old).Length >= Program.ErrorLogMaxBytes, "the full log becomes the one old copy");
            string fresh = File.ReadAllText(log);
            Assert.Contains("after the limit", fresh, StringComparison.Ordinal);
            Assert.True(fresh.Length < 10_000);

            // Under the limit it simply grows.
            Program.LogUnhandledError("UI", new InvalidOperationException("second"), log);
            Assert.Contains("after the limit", File.ReadAllText(log), StringComparison.Ordinal);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

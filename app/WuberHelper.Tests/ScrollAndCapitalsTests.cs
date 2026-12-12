using System.Drawing;
using System.Windows.Forms;
using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Tests;

/// <summary>Many characters: only their list scrolls, and names are shown with capitals but saved as they are.</summary>
[Collection("Windows")]
public sealed class ScrollAndCapitalsTests
{
    private sealed class Engine(IReadOnlyList<AccountSnapshot> snapshots) : IHelperEngine
    {
        public HelperSettings Settings { get; } = new() { Install = new string('a', 32) };
        public GameInstallInfo GameInfo { get; } = new(true, Path.Combine(Path.GetTempPath(), "wow-fixture", "_forever_"), "2.6.4", 16001, Array.Empty<string>(), null);
        public IReadOnlyDictionary<(string Realm, string Faction), RealmList> HeldLists { get; } = new Dictionary<(string Realm, string Faction), RealmList>();
        public DateTimeOffset? LastFetchedAt => null;
        public IReadOnlyList<string> ReadSendLog() => Array.Empty<string>();
        public void SetPaused(bool paused) => Settings.Paused = paused;
        public Task<bool> SyncAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> RefreshAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<ApiResponse> ForgetAsync(CancellationToken ct = default) => Task.FromResult(new ApiResponse(true, 200, null));
        public void UpdateGameFolder(string? folder) { }
        public IReadOnlyList<AccountSnapshot> ReadSnapshots() => snapshots;
        public void SaveSettings() { }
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

    private static string Surname(int i) => $"{(char)('a' + i / 26)}{(char)('a' + i % 26)}brook";

    private static Engine WithCharacters(int count) => new([
        new AccountSnapshot("ACC1", "EU-PvE",
            Enumerable.Range(0, count).Select(i => new CharacterRecord("mia " + Surname(i), "EU-PvE", true, true)).ToList(),
            Array.Empty<DriverSighting>())
    ]);

    /// <summary>A screen off to the side, so no test window is ever seen.</summary>
    private static Rectangle Screen(int width, int height) => new(-20000, -20000, width, height);

    /// <summary>
    /// 1080p at 150% has 1280 x 672 units of room above the taskbar. With <paramref name="scaled"/> the window is drawn
    /// half as large again, as the other scaling tests do, on a 1920 x 1008 screen; without it the same room is given
    /// in this PC's own units.
    /// </summary>
    private static Rectangle Open(ThemedForm form, bool scaled)
    {
        if (scaled)
        {
            form.SuspendLayout();
            form.Font = new Font(form.Font.FontFamily, form.Font.Size * 1.5f, form.Font.Style);
            form.Scale(new SizeF(1.5f, 1.5f));
            form.ResumeLayout(true);
        }
        Rectangle area = scaled ? Screen(1920, 1008) : Screen(1280 * form.DeviceDpi / 96, 672 * form.DeviceDpi / 96);
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(area.Left + 100, area.Top + 200); // where Windows might put it: low on the screen
        form.ShowInTaskbar = false;
        form.SetWorkingAreaForTest(area);
        form.Show();
        Application.DoEvents();
        return area;
    }

    private static string Measure(Form form, Rectangle area)
    {
        ScrollList list = List(form);
        return $"screen {area} real {System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea} window {form.Bounds} list {list.Size} cap {list.MaxViewHeight} :: "
            + string.Join("; ", All(form).Where(c => c is CardPanel || c.Name == "windowShell" || c is Button).Select(c => $"{c.GetType().Name} {c.Name} {c.Bounds}"));
    }

    private static IEnumerable<Control> All(Control root) => root.Controls.Cast<Control>().SelectMany(c => All(c).Prepend(c));

    private static ScrollList List(Form form) => All(form).OfType<ScrollList>().Single();

    private static Rectangle OnScreen(Control c) => c.RectangleToScreen(c.ClientRectangle);

    /// <summary>The window's whole content, at the size it was laid out.</summary>
    private static Control Shell(Form form) => All(form).Single(c => c.Name == "windowShell");

    // Windows will not make a window taller than this PC's own screen. Where that screen is smaller than the one the
    // test pretends to have (a build server), the window itself is cut and only its content can be measured.
    private static bool CutByThisPcsScreen(Form form) => form.Height < Shell(form).Height;

    private static void AssertFits(Form form, Rectangle area)
    {
        Assert.True(Shell(form).Height <= area.Height, Measure(form, area));
        if (!CutByThisPcsScreen(form)) Assert.True(area.Contains(form.Bounds), Measure(form, area));
    }

    private static void AssertInView(Rectangle area, params Control[] controls)
    {
        foreach (Control c in controls)
        {
            Form form = c.FindForm()!;
            Control outermost = CutByThisPcsScreen(form) ? Shell(form) : form;
            Assert.True(c.Visible, c.Name + " is hidden");
            if (outermost == form) Assert.True(area.Contains(OnScreen(c)), $"{c.Name} '{c.Text}' is off the screen :: {Measure(form, area)}");
            for (Control? p = c.Parent; p is not null; p = p == outermost ? null : p.Parent)
                Assert.True(OnScreen(p).Contains(OnScreen(c)), $"{c.Name} '{c.Text}' is cut off by {p.GetType().Name} :: {Measure(form, area)}");
        }
    }

    private static void AssertLastRowCanBeReached(ScrollList list, Control lastBox)
    {
        Assert.True(list.Scrolls);
        Assert.True(list.VerticalScroll.Visible);
        Control table = list.Controls[0];
        Assert.False(list.HorizontalScroll.Visible, $"list {list.Size} client {list.ClientSize} table {table.Bounds} preferred {table.GetPreferredSize(Size.Empty)} bar {SystemInformation.GetVerticalScrollBarWidthForDpi(list.DeviceDpi)} dpi {list.DeviceDpi} parent {list.Parent!.Size}");
        Assert.False(OnScreen(list).Contains(OnScreen(lastBox)));
        list.ScrollControlIntoView(lastBox);
        Application.DoEvents();
        Assert.True(OnScreen(list).Contains(OnScreen(lastBox)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Setup_FortyCharactersAt1080p150_JoinIsOnScreenAndOnlyTheListScrolls(bool scaled)
    {
        RunSta(() =>
        {
            using var form = new FirstRunWindow(WithCharacters(40));
            Rectangle area = Open(form, scaled);

            AssertFits(form, area);
            AssertInView(area, form.joinButton, form.closeButton, form.minimiseButton);
            AssertLastRowCanBeReached(List(form), form.GetCharacterCheckBox("mia " + Surname(39))!);
            AssertInView(area, form.joinButton);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MainWindow_FortyCharactersAt1080p150_ButtonsAreOnScreenAndOnlyTheListScrolls(bool scaled)
    {
        RunSta(() =>
        {
            using var form = new MainWindow(WithCharacters(40), new NoStartup());
            Rectangle area = Open(form, scaled);

            AssertFits(form, area);
            AssertInView(area, form.pauseButton, form.forgetButton, form.websiteButton, form.seeSentButton, form.closeButton);
            form.RefreshView(); // rows built after the scaling, as every later redraw builds them
            Application.DoEvents();
            ScrollList list = List(form);
            AssertLastRowCanBeReached(list, form.GetCharacterCheckBox("mia " + Surname(39))!);

            // The minute redraw leaves the player where they had scrolled to.
            Point before = list.AutoScrollPosition;
            Assert.NotEqual(0, before.Y);
            form.RefreshView();
            Application.DoEvents();
            Assert.Equal(before, list.AutoScrollPosition);

            // A line that appears above the list takes its room from the list, not from the buttons.
            form.ShowUpdate(new HelperRelease("9.0.0", "https://wuber.io/helper/"), () => { });
            Application.DoEvents();
            AssertInView(area, form.getUpdateButton, form.pauseButton, form.websiteButton);
        });
    }

    [Fact]
    public void BothWindows_AFewCharacters_HaveNoScrollBar()
    {
        RunSta(() =>
        {
            using var setup = new FirstRunWindow(WithCharacters(3));
            Open(setup, scaled: false);
            using var main = new MainWindow(WithCharacters(3), new NoStartup());
            Open(main, scaled: false);
            foreach (ScrollList list in new[] { List(setup), List(main) })
            {
                Assert.False(list.Scrolls);
                Assert.False(list.VerticalScroll.Visible);
                Assert.False(list.HorizontalScroll.Visible);
            }
        });
    }

    [Fact]
    public void InAScrollingList_TheWheelOverABoxMovesTheListAndKeepsThePick()
    {
        RunSta(() =>
        {
            using var form = new MainWindow(WithCharacters(40), new NoStartup());
            Open(form, scaled: false);
            var box = (DarkComboBox)form.GetCharacterRoleComboBox("mia " + Surname(0))!;
            int picked = box.SelectedIndex;
            box.Focus();

            box.InvokeMouseWheelForTest(new HandledMouseEventArgs(MouseButtons.None, 0, 5, 5, -SystemInformation.MouseWheelScrollDelta));
            Application.DoEvents();

            Assert.Equal(picked, box.SelectedIndex);
            Assert.True(List(form).AutoScrollPosition.Y < 0);
        });
    }

    [Theory]
    [InlineData("mia farwalker", "Mia Farwalker")]
    [InlineData("Dan OakHollow", "Dan OakHollow")]
    [InlineData("éli o'brook-vale", "Éli O'brook-vale")]
    public void Names_AreShownWithACapitalOnEachPart(string saved, string shown) =>
        Assert.Equal(shown, CharacterName.Display(saved));

    [Fact]
    public void BothWindows_ShowCapitalsEverywhere_AndSaveTheNameAsItWas()
    {
        RunSta(() =>
        {
            var engine = new Engine([new AccountSnapshot("ACC1", "EU-PvE", [
                new CharacterRecord("mia farwalker", "EU-PvE", true, true),
                new CharacterRecord("dan oakhollow", "EU-PvE", false, false)
            ], Array.Empty<DriverSighting>())]);
            var asked = new List<string>();
            bool Refuse(ClickerConfirmDialog dlg)
            {
                asked.Add(All(dlg).Single(c => c.Name == "confirmMessageLabel").Text);
                return false;
            }

            using var setup = new FirstRunWindow(engine, showClickerConfirm: Refuse);
            Open(setup, scaled: false);
            Assert.Equal("Mia Farwalker", setup.GetCharacterCheckBox("mia farwalker")!.Text);
            Assert.Equal("Dan Oakhollow (\"List me\" is off in Wuber)", setup.GetCharacterCheckBox("dan oakhollow")!.Text);
            setup.GetCharacterRoleComboBox("mia farwalker")!.SelectedItem = "Clicker";
            Assert.StartsWith("List Mia Farwalker as a clicker?", Assert.Single(asked));
            setup.joinButton.PerformClick(); // ticked, with no side picked: the note names who is missing one
            Assert.Contains("for Mia Farwalker,", setup.pickNoteLabel.Text);
            setup.GetCharacterSideComboBox("mia farwalker")!.SelectedItem = "Horde";
            setup.joinButton.PerformClick();
            Application.DoEvents();
            Assert.Equal(["mia farwalker", "dan oakhollow"], engine.Settings.Characters.Select(c => c.Name));

            using var main = new MainWindow(engine, new NoStartup(), showClickerConfirm: Refuse);
            Open(main, scaled: false);
            Assert.Equal(["Mia Farwalker", "Dan Oakhollow"], main.ShownRows.Select(r => r.Name));
            Assert.Equal("Mia Farwalker", main.GetCharacterCheckBox("mia farwalker")!.Text);
            main.GetCharacterRoleComboBox("mia farwalker")!.SelectedItem = "Clicker";
            Assert.StartsWith("List Mia Farwalker as a clicker?", asked[^1]);
            Assert.Equal(2, asked.Count);
            Assert.Equal(["mia farwalker", "dan oakhollow"], engine.Settings.Characters.Select(c => c.Name));
        });
    }
}

using System.Text.Json;
using WuberHelper.Core;

namespace WuberHelper;

public sealed class MainWindow : ThemedForm
{
    internal const int HeaderLogoLogicalPx = 56;
    internal const string WebsiteUrl = "https://wuber.io/helper/";
    private readonly IHelperEngine _engine;
    private readonly IStartupRegistry _startup;
    private readonly Func<string, bool> _confirm;
    private readonly Action<string> _openUrl;
    private readonly Func<ClickerConfirmDialog, bool> _showClickerConfirm;
    private readonly LampBadge _lamp = new();
    private readonly PortalControl _portal = new(crestMode: false);
    private readonly PictureBox _headerLogo = new() { Name = "headerLogo", Image = WuberTheme.LoadImage("WuberHelper.Resources.logo-96.png"), SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(HeaderLogoLogicalPx, HeaderLogoLogicalPx), Margin = new Padding(0, 0, 12, 0), Anchor = AnchorStyles.Left };
    private readonly Label _gameLabel = new() { AutoSize = true, ForeColor = WuberTheme.Muted, Margin = new Padding(0) };
    private readonly TableLayoutPanel _charsTable = new() { Name = "charsTable", AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 5, Margin = new Padding(0) };
    private readonly ScrollList _charsList;
    private readonly Dictionary<string, DarkCheckBox> _charBoxes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _charStatuses = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DarkComboBox> _sideBoxes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DarkComboBox> _roleBoxes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DarkComboBox> _realmBoxes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ShownCharacter> _shownRows = new();
    private readonly Label _listSummaryLabel = new() { AutoSize = true, ForeColor = WuberTheme.Text, Margin = new Padding(0, 0, 0, 4) };
    private readonly Label _sentLabel = new() { Name = "sentSummaryLabel", AutoSize = true, Font = WuberTheme.UiFont, ForeColor = WuberTheme.Muted, Margin = new Padding(0, 0, 0, 8), Anchor = AnchorStyles.Left };

    internal bool AllowClose;
    private HelperRelease? _update;
    private Action? _dismissUpdate;
    internal TableLayoutPanel updateRow { get; } = new() { Name = "updateRow", AutoSize = true, ColumnCount = 3, Margin = new Padding(0, 0, 0, 12), Visible = false };
    internal Label updateLabel { get; } = new() { Name = "updateLabel", AutoSize = true, ForeColor = WuberTheme.Gold, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 10, 0) };
    internal Button getUpdateButton { get; } = new() { Name = "getUpdateButton", Text = "Get it", Margin = new Padding(0, 0, 8, 0) };
    internal Button dismissUpdateButton { get; } = new() { Name = "dismissUpdateButton", Text = "Not now", Margin = new Padding(0) };
    public Button pauseButton { get; } = new() { Name = "pauseButton", Text = "Pause", Margin = new Padding(0, 0, 8, 0) };
    public Button forgetButton { get; } = new() { Name = "forgetButton", Text = "Take all my names off", Margin = new Padding(0, 0, 8, 0) };
    public Button websiteButton { get; } = new() { Name = "websiteButton", Text = "Open the website", Margin = new Padding(0) };
    public Button seeSentButton { get; } = new() { Name = "seeSentButton", Text = "See exactly what was sent", Margin = new Padding(0), Anchor = AnchorStyles.Left };
    public CheckBox startWithWindowsCheckBox { get; } = new DarkCheckBox { Name = "startWithWindowsCheckBox", Text = "Start with Windows", Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 16, 0) };
    public CheckBox startMinimizedCheckBox { get; } = new DarkCheckBox { Name = "startMinimizedCheckBox", Text = "Start minimized", Anchor = AnchorStyles.Left, Margin = new Padding(0, 4, 16, 0) };
    private readonly ToolTip _toolTip = new();

    public Label clickerNoteLabel { get; } = new()
    {
        Name = "clickerNoteLabel",
        Text = "Only pick Clicker if you want to help other players' Warlocks summon. Your own crew doesn't need listing.",
        AutoSize = true,
        ForeColor = WuberTheme.Dim,
        Margin = new Padding(0, 8, 0, 0)
    };

    public MainWindow(IHelperEngine engine, IStartupRegistry startupRegistry, Func<string, bool>? confirmAction = null, Action<string>? openUrl = null, Func<ClickerConfirmDialog, bool>? showClickerConfirm = null)
    {
        _engine = engine;
        _startup = startupRegistry;
        _confirm = confirmAction ?? (msg => MessageBox.Show(this, msg, "Wuber Helper", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes);
        _openUrl = openUrl ?? (_ => { });
        _showClickerConfirm = showClickerConfirm ?? (dlg => dlg.ShowDialog(this) == DialogResult.OK && dlg.Confirmed);

        WuberTheme.StyleGhostButton(pauseButton, 34);
        WuberTheme.StyleGhostButton(forgetButton, 34);
        WuberTheme.StyleGhostButton(seeSentButton, 34);
        WuberTheme.StyleGoldButton(websiteButton, 34);
        WuberTheme.StyleGoldButton(getUpdateButton, 34);
        WuberTheme.StyleGhostButton(dismissUpdateButton, 34);
        getUpdateButton.Click += (_, _) => { if (_update is not null) _openUrl(_update.Url); };
        dismissUpdateButton.Click += (_, _) =>
        {
            _dismissUpdate?.Invoke();
            ShowUpdate(null, null);
        };
        updateRow.Controls.Add(updateLabel, 0, 0);
        updateRow.Controls.Add(getUpdateButton, 1, 0);
        updateRow.Controls.Add(dismissUpdateButton, 2, 0);

        startWithWindowsCheckBox.Checked = _startup.IsEnabled();
        startWithWindowsCheckBox.CheckedChanged += (_, _) =>
        {
            _startup.SetEnabled(startWithWindowsCheckBox.Checked);
            _engine.Settings.StartWithWindows = startWithWindowsCheckBox.Checked;
            _engine.SaveSettings();
        };
        startMinimizedCheckBox.Checked = _engine.Settings.StartMinimized;
        startMinimizedCheckBox.CheckedChanged += (_, _) =>
        {
            _engine.Settings.StartMinimized = startMinimizedCheckBox.Checked;
            _engine.SaveSettings();
        };
        _toolTip.SetToolTip(startMinimizedCheckBox, "Opens as a tray icon only, with no window: when Windows starts it and when you open it.");
        Disposed += (_, _) => _toolTip.Dispose();
        pauseButton.Click += async (_, _) =>
        {
            _engine.SetPaused(!_engine.Settings.Paused);
            RefreshView();
            if (!_engine.Settings.Paused && _engine.Settings.HasPendingRemovals)
            {
                await _engine.SyncAsync();
                RefreshView();
            }
        };
        forgetButton.Click += async (_, _) =>
        {
            if (!_confirm("Take all your names off the Wuber list?")) return;
            await _engine.ForgetAsync();
            RefreshView();
        };
        websiteButton.Click += (_, _) => _openUrl(WebsiteUrl);
        seeSentButton.Click += (_, _) => ShowSendLog();

        var titleLbl = new Label { Name = "headerTitleLabel", Text = $"Wuber Helper {Program.GetDisplayVersion()}", AutoSize = true, Font = WuberTheme.HeadingFont, ForeColor = WuberTheme.Text, Margin = new Padding(0, 0, 0, 2), Anchor = AnchorStyles.Left };
        var titleStack = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Margin = new Padding(0), Anchor = AnchorStyles.Left };
        titleStack.Controls.Add(titleLbl, 0, 0);
        titleStack.Controls.Add(_gameLabel, 0, 1);
        var brandRow = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0), Anchor = AnchorStyles.Left };
        brandRow.Controls.Add(_headerLogo, 0, 0);
        brandRow.Controls.Add(titleStack, 1, 0);

        _lamp.Anchor = AnchorStyles.Right;
        var header = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0, 0, 0, 12) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(brandRow, 0, 0);
        header.Controls.Add(_lamp, 1, 0);

        var charsInner = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 1, Margin = new Padding(0) };
        charsInner.Controls.Add(WuberTheme.Eyebrow("YOUR CHARACTERS"), 0, 0);
        _charsList = new ScrollList(_charsTable) { Name = "charsList" };
        CharacterList = _charsList;
        charsInner.Controls.Add(_charsList, 0, 1);
        charsInner.Controls.Add(clickerNoteLabel, 0, 2);
        _charsTable.SizeChanged += (_, _) =>
        {
            if (_charsTable.Width > 0) clickerNoteLabel.MaximumSize = new Size(Math.Max(320, _charsTable.Width), 0);
        };
        var charsCard = new CardPanel(WuberTheme.PanelBg, WuberTheme.Brass) { Margin = new Padding(0, 0, 0, 12) };
        charsCard.Controls.Add(charsInner);

        var meterLeft = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Margin = new Padding(0, 0, 18, 0), Anchor = AnchorStyles.Left };
        meterLeft.Controls.Add(WuberTheme.Eyebrow("THE LIST ON THIS PC"), 0, 0);
        meterLeft.Controls.Add(_listSummaryLabel, 0, 1);
        meterLeft.Controls.Add(new Label { Text = "Restart the game once so it finds the Wuber list. After that, /reload is enough.", AutoSize = true, ForeColor = WuberTheme.Dim, Margin = new Padding(0) }, 0, 2);
        _portal.Anchor = AnchorStyles.None;
        var meterGrid = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0) };
        meterGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        meterGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        meterGrid.Controls.Add(meterLeft, 0, 0);
        meterGrid.Controls.Add(_portal, 1, 0);

        var meterCard = new CardPanel(WuberTheme.MeterBg, WuberTheme.Gold) { Margin = new Padding(0, 0, 0, 12) };
        meterCard.Controls.Add(meterGrid);

        var sentInner = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 1, Margin = new Padding(0) };
        sentInner.Controls.Add(_sentLabel, 0, 0);
        sentInner.Controls.Add(seeSentButton, 0, 1);
        var sentCard = new CardPanel(WuberTheme.Panel2Bg, WuberTheme.Iron) { Margin = new Padding(0, 0, 0, 12) };
        sentCard.Controls.Add(sentInner);

        var btnGroup = new TableLayoutPanel { AutoSize = true, ColumnCount = 3, Margin = new Padding(0), Anchor = AnchorStyles.Right };
        btnGroup.Controls.Add(pauseButton, 0, 0);
        btnGroup.Controls.Add(forgetButton, 1, 0);
        btnGroup.Controls.Add(websiteButton, 2, 0);
        var bottomBar = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0) };
        bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var startOptions = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Margin = new Padding(0), Anchor = AnchorStyles.Left };
        startOptions.Controls.Add(startWithWindowsCheckBox, 0, 0);
        startOptions.Controls.Add(startMinimizedCheckBox, 0, 1);
        bottomBar.Controls.Add(startOptions, 0, 0);
        bottomBar.Controls.Add(btnGroup, 1, 0);

        var root = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Margin = new Padding(0) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(header, 0, 0);
        root.Controls.Add(updateRow, 0, 1);
        root.Controls.Add(charsCard, 0, 2);
        root.Controls.Add(meterCard, 0, 3);
        root.Controls.Add(sentCard, 0, 4);
        root.Controls.Add(bottomBar, 0, 5);
        SetContent(root);
        FormClosing += (_, e) => { if (!AllowClose) { e.Cancel = true; Hide(); } };
        RefreshView();
    }

    /// <summary>Shows the "a new version is out" line, or hides it when there is nothing newer.</summary>
    internal void ShowUpdate(HelperRelease? release, Action? dismiss)
    {
        _update = release;
        _dismissUpdate = dismiss;
        updateLabel.Text = release is null ? string.Empty : $"Wuber Helper {release.Latest} is out:";
        updateRow.Visible = release is not null;
    }

    internal void ApplyDpiScale(int dpi)
    {
        int logoPx = WuberTheme.LogicalToDevicePx(HeaderLogoLogicalPx, dpi);
        if (_headerLogo.Width != logoPx || _headerLogo.Height != logoPx)
            _headerLogo.Size = new Size(logoPx, logoPx);
        _portal.ApplyDpiScale(dpi);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDpiScale(DeviceDpi);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyDpiScale(e.DeviceDpiNew);
    }

    internal string GetStartMinimizedTip() => _toolTip.GetToolTip(startMinimizedCheckBox) ?? string.Empty;
    /// <summary>Every character row on screen, top to bottom.</summary>
    internal IReadOnlyList<ShownCharacter> ShownRows => _shownRows.ToList();
    public string GetListSummaryText() => _listSummaryLabel.Text;
    public string GetSentText() => _sentLabel.Text;
    public CheckBox? GetCharacterCheckBox(string name) => _charBoxes.GetValueOrDefault(name);
    public string? GetCharacterStatusText(string name) => _charStatuses.GetValueOrDefault(name);
    public ComboBox? GetCharacterSideComboBox(string name) => _sideBoxes.GetValueOrDefault(name);
    public ComboBox? GetCharacterRoleComboBox(string name) => _roleBoxes.GetValueOrDefault(name);
    public ComboBox? GetCharacterRealmComboBox(string name) => _realmBoxes.GetValueOrDefault(name);

    // A side or role change is saved at once and goes out with the next normal sync; the table is redrawn after the click has finished.
    private void SaveCharacterEdit()
    {
        _engine.SaveSettings();
        if (IsHandleCreated) BeginInvoke(() => { if (!IsDisposed) RefreshView(); });
        else RefreshView();
    }

    public void RefreshView()
    {
        bool paused = _engine.Settings.Paused;
        _lamp.SetPaused(paused);
        pauseButton.Text = paused ? "Resume" : "Pause";

        // The saved files are read once per redraw (they can be large), and before the game line: reading looks at the game folder again.
        IReadOnlyList<CharacterRecord> fileChars = CharacterMerge.Merge(_engine.ReadSnapshots());
        GameInstallInfo g = _engine.GameInfo;
        _gameLabel.Text = g.Found ? $"Game folder found. Wuber {g.WuberVersion ?? ""} found.".Replace("  ", " ") : "Game folder not found.";

        // What the saved files now say about a character the player has not placed yet (realm type, side) is filled in.
        if (_engine.Settings.FillFromFiles(fileChars)) _engine.SaveSettings();

        var listMeMap = new Dictionary<(string Name, string Realm), bool>();
        foreach (CharacterRecord rec in fileChars)
        {
            var key = (rec.Name.ToLowerInvariant(), rec.RealmType);
            listMeMap[key] = listMeMap.TryGetValue(key, out bool prev) ? prev && rec.ListMe : rec.ListMe;
        }
        IDisposable rebuilding = _charsList.Rebuild();
        _charsTable.Controls.Clear();
        _charsTable.ColumnStyles.Clear();
        _charsTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 4; i++) _charsTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _charBoxes.Clear();
        _charStatuses.Clear();
        _sideBoxes.Clear();
        _roleBoxes.Clear();
        _realmBoxes.Clear();
        _shownRows.Clear();

        string[] headers = ["CHARACTER", "REALM TYPE", "SIDE", "ROLE", "STATUS"];
        for (int c = 0; c < headers.Length; c++)
        {
            _charsTable.Controls.Add(new Label
            {
                Text = headers[c],
                AutoSize = true,
                Font = WuberTheme.EyebrowFont,
                ForeColor = WuberTheme.Dim,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 0, c == headers.Length - 1 ? 0 : 14, 6)
            }, c, 0);
        }

        // A character saved twice by an older version (account folders that were junctions) still shows once.
        List<CharacterChoice> shownChars = CharacterMerge.DistinctChoices(_engine.Settings.Characters);
        // Characters in a saved file that setup did not list (another account folder, a new character): shown unticked
        // with what the file says about them (realm type, side) and nothing else picked, and saved once the player
        // picks or ticks something for them.
        var savedNames = new HashSet<string>(_engine.Settings.Characters.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
        var newChars = new HashSet<CharacterChoice>();
        foreach (CharacterRecord rec in fileChars)
        {
            bool known = ListRules.IsValidRealmType(rec.RealmType);
            if (!known && rec.RealmType != AccountSnapshot.UnknownRealmType) continue; // a realm type the list does not carry yet
            if (!savedNames.Add(rec.Name)) continue;
            var fresh = new CharacterChoice
            {
                Name = rec.Name,
                Realm = known ? rec.RealmType : string.Empty,
                Faction = rec.Faction ?? string.Empty,
                Role = rec.WasDriver && !rec.IsCrew ? "d" : "r",
                LastKnownListMe = rec.ListMe
            };
            shownChars.Add(fresh);
            newChars.Add(fresh);
        }
        int statusWidth = TextRenderer.MeasureText("Not on the list", WuberTheme.EyebrowFont).Width + 16;
        foreach (CharacterChoice c in shownChars)
        {
            bool listMe = CharacterMerge.TryListMe(listMeMap, c, out bool lm) ? lm : c.LastKnownListMe;
            string s = GetCharacterStatus(c, listMe);
            int w = TextRenderer.MeasureText(s, WuberTheme.EyebrowFont).Width + 16;
            if (w > statusWidth) statusWidth = w;
        }

        int row = 1;
        foreach (CharacterChoice c in shownChars)
        {
            bool listMe = CharacterMerge.TryListMe(listMeMap, c, out bool lm) ? lm : c.LastKnownListMe;
            // The game often names no realm and never the side, so the player's own picks are what counts; until both are
            // picked the character can only be unticked.
            // A realm type counts when the player picked it, the game file names it, or the file has no word on the character.
            bool realmPicked = ListRules.IsValidRealmType(c.Realm)
                && (c.RealmPicked || CharacterMerge.FileNamesRealm(listMeMap, c) || !CharacterMerge.FileHasName(listMeMap, c.Name));
            bool picked = realmPicked && ListRules.IsValidFaction(c.Faction);
            string status = GetCharacterStatus(c, listMe, picked);
            // A character seen for the first time is saved when the player picks something for it.
            void KeepIfNew()
            {
                if (newChars.Remove(c)) _engine.Settings.Characters.Add(c);
            }

            string shownName = CharacterName.Display(c.Name);
            var cb = new DarkCheckBox { Text = shownName, Enabled = listMe && (picked || c.Ticked), Checked = listMe && c.Ticked, Anchor = AnchorStyles.Left, Margin = new Padding(0, 3, 14, 3) };
            bool reverting = false;
            cb.CheckedChanged += async (_, _) =>
            {
                if (reverting) return;
                if (cb.Checked && c.Role == "c")
                {
                    using var dlg = new ClickerConfirmDialog(shownName);
                    if (!_showClickerConfirm(dlg))
                    {
                        reverting = true;
                        cb.Checked = false;
                        reverting = false;
                        return;
                    }
                }
                KeepIfNew(); // a character whose realm type and side the file says can be ticked with nothing picked by hand
                c.Ticked = cb.Checked;
                if (cb.Checked) _engine.Settings.PendingForget = false;
                c.PendingOff = !cb.Checked && (c.WasListed || c.SentUnconfirmed || c.PendingOff);
                _engine.SaveSettings();
                if (!_engine.Settings.Paused) await _engine.SyncAsync();
                RefreshView();
            };

            // Realm type, side and role can always be changed after setup: the game often names no realm and never the side.
            var realmBox = new DarkComboBox { Name = $"realmBox_{c.Name}", Anchor = AnchorStyles.Left, Margin = new Padding(0, 2, 14, 4) };
            if (!realmPicked) realmBox.Items.Add(FirstRunWindow.PickRealm);
            foreach (string rt in ListRules.RealmTypes) realmBox.Items.Add(rt);
            realmBox.SelectedIndex = realmPicked ? realmBox.Items.IndexOf(c.Realm) : 0;
            realmBox.SizeToItems(96);
            var sideBox = new DarkComboBox { Name = $"sideBox_{c.Name}", Margin = new Padding(0, 2, 14, 4) };
            bool sidePicked = ListRules.IsValidFaction(c.Faction);
            if (!sidePicked) sideBox.Items.Add(FirstRunWindow.PickSide);
            sideBox.Items.AddRange(["Horde", "Alliance"]);
            sideBox.SelectedIndex = !sidePicked ? 0 : c.Faction == "A" ? 1 : 0;
            sideBox.SizeToItems(96);
            var roleBox = new DarkComboBox { Name = $"roleBox_{c.Name}", Margin = new Padding(0, 2, 14, 4) };
            roleBox.Items.AddRange(["Driver", "Rider", "Clicker"]);
            roleBox.SelectedIndex = c.Role switch { "d" => 0, "c" => 2, _ => 1 };
            roleBox.SizeToItems(96);

            int shownRealm = realmBox.SelectedIndex;
            realmBox.SelectedIndexChanged += (_, _) =>
            {
                if (realmBox.SelectedIndex < 0 || realmBox.SelectedIndex == shownRealm) return;
                if (realmBox.SelectedItem is not string rt || !ListRules.IsValidRealmType(rt)) return;
                shownRealm = realmBox.SelectedIndex;
                _engine.Settings.KeepEachCharacterOnce(); // before the change: afterwards a saved twin would be left behind
                KeepIfNew();
                c.ChangeRealm(rt);
                SaveCharacterEdit();
            };
            int shownSide = sideBox.SelectedIndex;
            sideBox.SelectedIndexChanged += (_, _) =>
            {
                if (sideBox.SelectedIndex < 0 || sideBox.SelectedIndex == shownSide) return;
                string? side = (sideBox.SelectedItem as string) switch { "Horde" => "H", "Alliance" => "A", _ => null };
                if (side is null) return;
                shownSide = sideBox.SelectedIndex;
                _engine.Settings.KeepEachCharacterOnce(); // before the change: afterwards a saved twin would be left on the old side
                KeepIfNew();
                c.ChangeSide(side);
                SaveCharacterEdit();
            };
            int shownRole = roleBox.SelectedIndex;
            bool revertingRole = false;
            roleBox.SelectedIndexChanged += (_, _) =>
            {
                if (revertingRole || roleBox.SelectedIndex < 0 || roleBox.SelectedIndex == shownRole) return;
                if (roleBox.SelectedIndex == 2 && cb.Checked)
                {
                    using var dlg = new ClickerConfirmDialog(shownName);
                    if (!_showClickerConfirm(dlg))
                    {
                        revertingRole = true;
                        roleBox.SelectedIndex = shownRole;
                        revertingRole = false;
                        return;
                    }
                }
                shownRole = roleBox.SelectedIndex;
                _engine.Settings.KeepEachCharacterOnce();
                KeepIfNew();
                c.ChangeRole(shownRole switch { 0 => "d", 2 => "c", _ => "r" });
                SaveCharacterEdit();
            };

            TagLabel statusTag = !listMe
                ? WuberTheme.CreateTag(status, ColorTranslator.FromHtml("#13131F"), WuberTheme.Dim, WuberTheme.Iron)
                : (status == "On the list"
                    ? WuberTheme.CreateTag(status, ColorTranslator.FromHtml("#2D2610"), WuberTheme.Gold, ColorTranslator.FromHtml("#4D4020"))
                    : WuberTheme.CreateTag(status, ColorTranslator.FromHtml("#1B1B2A"), WuberTheme.Muted, WuberTheme.Iron));
            statusTag.Name = $"statusTag_{c.Name}";
            statusTag.MinimumSize = new Size(statusWidth, 0);
            statusTag.Anchor = AnchorStyles.Left;
            statusTag.Margin = new Padding(0, 3, 0, 3);

            _charsTable.Controls.Add(cb, 0, row);
            _charsTable.Controls.Add(realmBox, 1, row);
            _charsTable.Controls.Add(sideBox, 2, row);
            _charsTable.Controls.Add(roleBox, 3, row);
            _charsTable.Controls.Add(statusTag, 4, row);
            _charBoxes[c.Name] = cb;
            _charStatuses[c.Name] = status;
            _sideBoxes[c.Name] = sideBox;
            _roleBoxes[c.Name] = roleBox;
            _realmBoxes[c.Name] = realmBox;
            _shownRows.Add(new ShownCharacter(shownName, realmBox.SelectedItem as string ?? string.Empty, sideBox.SelectedItem as string ?? string.Empty,
                roleBox.SelectedItem as string ?? string.Empty, cb.Enabled, cb.Checked, status));
            row++;
        }
        _charsTable.RowCount = row;
        rebuilding.Dispose();

        int totalNames = 0;
        List<string> listLines;
        if (_engine.HeldLists.Count == 0 && _engine.LastFetchedAt is null)
        {
            listLines = ["List not fetched yet."];
        }
        else
        {
            var summaryPairs = _engine.HeldLists.Keys
                .Concat(_engine.Settings.Characters
                    .Where(c => ListRules.IsValidRealmType(c.Realm) && ListRules.IsValidFaction(c.Faction))
                    .Select(c => (c.Realm, c.Faction)))
                .Distinct()
                .OrderBy(p => p.Item1, StringComparer.Ordinal)
                .ThenBy(p => p.Item2, StringComparer.Ordinal)
                .ToList();
            listLines = summaryPairs.Select(pair =>
            {
                if (_engine.HeldLists.TryGetValue(pair, out RealmList? l))
                {
                    totalNames += l.Names.Count;
                    int d = l.Names.Count(n => n.Role == "d"), r = l.Names.Count(n => n.Role == "r"), cl = l.Names.Count(n => n.Role == "c");
                    return $"{l.Realm} {(l.Faction == "A" ? "Alliance" : "Horde")}: {d} {(d == 1 ? "driver" : "drivers")}, {r} {(r == 1 ? "rider" : "riders")}, {cl} {(cl == 1 ? "clicker" : "clickers")}";
                }
                return $"{pair.Item1} {(pair.Item2 == "A" ? "Alliance" : "Horde")}: 0 drivers, 0 riders, 0 clickers";
            }).ToList();
        }
        string fetched = _engine.LastFetchedAt is DateTimeOffset ft ? $"Fetched {ft.LocalDateTime:HH:mm}. " : string.Empty;
        listLines.Add($"{fetched}The game loads it at your next login or /reload.");
        _listSummaryLabel.Text = string.Join(Environment.NewLine, listLines);
        _portal.SetState(totalNames, paused);

        string lastSent = FormatLastSent(_engine.ReadSendLog().LastOrDefault());
        _sentLabel.Text = _engine.Settings.PendingForget
            ? (lastSent == "Nothing sent yet."
                ? "Take all my names off is waiting to send."
                : $"Take all my names off is waiting to send. {lastSent}")
            : lastSent;
    }

    private string GetCharacterStatus(CharacterChoice c, bool listMe, bool picked = true)
    {
        bool waitingToSend = _engine.Settings.PendingForget || c.PendingOff || c.PreviousFaction is not null || (!c.Ticked && (c.WasListed || c.SentUnconfirmed)) || (c.Ticked && listMe && !c.WasListed);
        if (waitingToSend) return "Waiting to send";
        if (!listMe) return "\"List me\" is off in Wuber";
        if (!picked || !ListRules.IsValidRealmType(c.Realm) || !ListRules.IsValidFaction(c.Faction)) return "Pick realm type and side";
        if (c.WasListed) return "On the list";
        if (c.TakenOffOnSite && !c.Ticked) return "Taken off on wuber.io. Tick to list again.";
        return "Not on the list";
    }

    private static string FormatLastSent(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return "Nothing sent yet.";
        string[] parts = line.Split('\t', 3);
        if (parts.Length < 3 || !DateTimeOffset.TryParse(parts[0], out DateTimeOffset dt)) return "Nothing sent yet.";
        try
        {
            using JsonDocument doc = JsonDocument.Parse(parts[2]);
            if (doc.RootElement.TryGetProperty("text", out _)) return $"Last sent at {dt.LocalDateTime:HH:mm}: your feedback";
            int chars = doc.RootElement.TryGetProperty("chars", out var ce) && ce.ValueKind == JsonValueKind.Array ? ce.GetArrayLength() : 0;
            int seen = doc.RootElement.TryGetProperty("seen", out var se) && se.ValueKind == JsonValueKind.Array ? se.GetArrayLength() : 0;
            string seenLabel = seen == 1 ? "driver you heard who is on the list" : "drivers you heard who are on the list";
            return $"Last sent at {dt.LocalDateTime:HH:mm}: {chars} of your names, {seen} {seenLabel}";
        }
        catch (JsonException) { return $"Last sent at {dt.LocalDateTime:HH:mm}"; }
    }

    private void ShowSendLog()
    {
        IReadOnlyList<string> lines = _engine.ReadSendLog();
        using var dlg = new Form { Text = "See exactly what was sent", Width = 640, Height = 360, StartPosition = FormStartPosition.CenterParent };
        WuberTheme.ApplyDarkChrome(dlg);
        var box = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
            BackColor = WuberTheme.InputBg, ForeColor = WuberTheme.Text, BorderStyle = BorderStyle.FixedSingle,
            Font = WuberTheme.MonoFont,
            Text = lines.Count == 0 ? "Nothing sent yet." : string.Join(Environment.NewLine, lines)
        };
        dlg.Controls.Add(box);
        dlg.ShowDialog(this);
    }
}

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
    private CharacterChoice? _removalAskedChar;
    internal TableLayoutPanel removalNoticeRow { get; } = new() { Name = "removalNoticeRow", AutoSize = true, ColumnCount = 3, Margin = new Padding(0, 0, 0, 12), Visible = false };
    internal Label removalNoticeLabel { get; } = new() { Name = "removalNoticeLabel", AutoSize = true, ForeColor = WuberTheme.Gold, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 10, 0) };
    internal Button keepListedButton { get; } = new() { Name = "keepListedButton", Text = "Keep it listed", Margin = new Padding(0, 0, 8, 0) };
    internal Button removeListedButton { get; } = new() { Name = "removeListedButton", Text = "Remove it", Margin = new Padding(0) };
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
        WuberTheme.StyleGoldButton(keepListedButton, 34);
        WuberTheme.StyleGhostButton(removeListedButton, 34);
        getUpdateButton.Click += (_, _) => { if (_update is not null) _openUrl(_update.Url); };
        dismissUpdateButton.Click += (_, _) =>
        {
            _dismissUpdate?.Invoke();
            ShowUpdate(null, null);
        };
        updateRow.Controls.Add(updateLabel, 0, 0);
        updateRow.Controls.Add(getUpdateButton, 1, 0);
        updateRow.Controls.Add(dismissUpdateButton, 2, 0);
        keepListedButton.Click += async (_, _) => await KeepRemovalAskedAsync();
        removeListedButton.Click += async (_, _) => await RemoveRemovalAskedAsync();
        removalNoticeRow.Controls.Add(removalNoticeLabel, 0, 0);
        removalNoticeRow.Controls.Add(keepListedButton, 1, 0);
        removalNoticeRow.Controls.Add(removeListedButton, 2, 0);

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
        root.Controls.Add(removalNoticeRow, 0, 2);
        root.Controls.Add(charsCard, 0, 3);
        root.Controls.Add(meterCard, 0, 4);
        root.Controls.Add(sentCard, 0, 5);
        root.Controls.Add(bottomBar, 0, 6);
        SetContent(root);
        FormClosing += (_, e) => { if (!AllowClose) { e.Cancel = true; Hide(); } };
        AddTableHeaders();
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

    private async Task KeepRemovalAskedAsync()
    {
        CharacterChoice? c = _removalAskedChar;
        if (c is null) return;
        c.KeepListed();
        _engine.Settings.PendingForget = false;
        _engine.SaveSettings();
        RefreshView();
        if (!_engine.Settings.Paused)
        {
            await _engine.SyncAsync();
            RefreshView();
        }
    }

    private async Task RemoveRemovalAskedAsync()
    {
        CharacterChoice? c = _removalAskedChar;
        if (c is null) return;
        c.RemoveFromList();
        _engine.SaveSettings();
        RefreshView();
        if (!_engine.Settings.Paused)
        {
            await _engine.SyncAsync();
            RefreshView();
        }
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
        _charBoxes.Clear();
        _charStatuses.Clear();
        _sideBoxes.Clear();
        _roleBoxes.Clear();
        _realmBoxes.Clear();
        _shownRows.Clear();

        // A character saved twice by an older version (account folders that were junctions) still shows once.
        List<CharacterChoice> shownChars = CharacterMerge.DistinctChoices(_engine.Settings.Characters);
        _removalAskedChar = shownChars.FirstOrDefault(c => c.RemovalAsked);
        if (_removalAskedChar is not null)
        {
            removalNoticeLabel.Text = $"Someone asked to remove {CharacterName.Display(_removalAskedChar.Name)} from the list";
            removalNoticeRow.Visible = true;
        }
        else
        {
            removalNoticeLabel.Text = string.Empty;
            removalNoticeRow.Visible = false;
        }
        // Characters in a saved file that setup did not list (another account folder, a new character): shown unticked
        // with what the file says about them (realm type, side) and nothing else picked, and saved once the player
        // picks or ticks something for them.
        var savedNames = new HashSet<string>(_engine.Settings.Characters.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
        var newChars = new HashSet<CharacterChoice>();
        foreach (CharacterRecord rec in fileChars)
        {
            bool known = ListRules.IsValidRealmType(rec.RealmType);
            if (!known && rec.RealmType != AccountSnapshot.UnknownRealmType) continue; // a realm type this Helper does not know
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
        int statusWidth = StatusWidth("Not on the list");
        foreach (CharacterChoice c in shownChars)
        {
            bool listMe = CharacterMerge.TryListMe(listMeMap, c, out bool lm) ? lm : c.LastKnownListMe;
            statusWidth = Math.Max(statusWidth, StatusWidth(GetCharacterStatus(c, listMe)));
        }

        // The rows are made once per character and kept: a redraw only changes what is different on them. Making the
        // boxes again on every redraw took most of a second, and the window is redrawn for days.
        _charsTable.SuspendLayout();
        ScrollList.Rebuilding rebuilding = _charsList.Rebuild();
        bool changed = false;
        try
        {
            var wanted = new List<CharacterRow>(shownChars.Count);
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

                if (!_rows.TryGetValue(c.Name, out CharacterRow? r))
                {
                    r = CreateRow(c.Name);
                    _rows[c.Name] = r;
                }
                r.Choice = c;
                // A character seen for the first time is saved when the player picks something for it.
                r.IsNew = newChars.Contains(c);
                changed |= UpdateRow(r, listMe, realmPicked, picked, status, statusWidth);
                wanted.Add(r);

                _charBoxes[c.Name] = r.Box;
                _charStatuses[c.Name] = status;
                _sideBoxes[c.Name] = r.Side;
                _roleBoxes[c.Name] = r.Role;
                _realmBoxes[c.Name] = r.Realm;
                _shownRows.Add(new ShownCharacter(r.ShownName, r.Realm.SelectedItem as string ?? string.Empty, r.Side.SelectedItem as string ?? string.Empty,
                    r.Role.SelectedItem as string ?? string.Empty, r.Box.Enabled, r.Box.Checked, status));
            }
            changed |= PlaceRows(wanted);
        }
        finally
        {
            // A redraw that changed no text or size on the rows lays nothing out again: that layout was most of what was left.
            _charsTable.ResumeLayout(changed);
            rebuilding.Changed = changed;
            rebuilding.Dispose();
        }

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

        string lastSent = FormatLastSent(_engine.ReadLastSent());
        _sentLabel.Text = _engine.Settings.PendingForget
            ? (lastSent == "Nothing sent yet."
                ? "Take all my names off is waiting to send."
                : $"Take all my names off is waiting to send. {lastSent}")
            : lastSent;
    }

    private static readonly string[] TableHeaders = ["CHARACTER", "REALM TYPE", "SIDE", "ROLE", "STATUS"];
    private static readonly Dictionary<string, int> StatusWidths = new(StringComparer.Ordinal);

    // The status tags all get the width of the longest one. The tag font never changes, so each text is measured once.
    private static int StatusWidth(string status)
    {
        if (!StatusWidths.TryGetValue(status, out int w))
        {
            w = TextRenderer.MeasureText(status, WuberTheme.EyebrowFont).Width + 16;
            StatusWidths[status] = w;
        }
        return w;
    }

    private void AddTableHeaders()
    {
        _charsTable.SuspendLayout();
        _charsTable.ColumnStyles.Clear();
        _charsTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 4; i++) _charsTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int c = 0; c < TableHeaders.Length; c++)
        {
            _charsTable.Controls.Add(new Label
            {
                Text = TableHeaders[c],
                AutoSize = true,
                Font = WuberTheme.EyebrowFont,
                ForeColor = WuberTheme.Dim,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 0, c == TableHeaders.Length - 1 ? 0 : 14, 6)
            }, c, 0);
        }
        _charsTable.RowCount = 1;
        _charsTable.ResumeLayout(false);
    }

    /// <summary>One character's row: its tick box, three pickers and status tag, kept from one redraw to the next.</summary>
    private sealed class CharacterRow(string key, DarkCheckBox box, DarkComboBox realm, DarkComboBox side, DarkComboBox role, TagLabel status)
    {
        public string Key { get; } = key;
        public DarkCheckBox Box { get; } = box;
        public DarkComboBox Realm { get; } = realm;
        public DarkComboBox Side { get; } = side;
        public DarkComboBox Role { get; } = role;
        public TagLabel Status { get; } = status;
        public CharacterChoice Choice { get; set; } = null!;
        public string ShownName { get; set; } = string.Empty;
        public bool IsNew { get; set; }
        /// <summary>True while the redraw itself sets the boxes: those changes are not the player's.</summary>
        public bool Updating { get; set; }
        public int ShownRealm { get; set; }
        public int ShownSide { get; set; }
        public int ShownRole { get; set; }
        public Control[] Controls => [Box, Realm, Side, Role, Status];
    }

    private readonly Dictionary<string, CharacterRow> _rows = new(StringComparer.OrdinalIgnoreCase);
    private List<CharacterRow> _rowOrder = new();

    private void KeepIfNew(CharacterRow r)
    {
        if (!r.IsNew) return;
        r.IsNew = false;
        _engine.Settings.Characters.Add(r.Choice);
    }

    private CharacterRow CreateRow(string name)
    {
        var cb = new DarkCheckBox { Anchor = AnchorStyles.Left, Margin = new Padding(0, 3, 14, 3) };
        var realmBox = new DarkComboBox { Name = $"realmBox_{name}", Anchor = AnchorStyles.Left, Margin = new Padding(0, 2, 14, 4) };
        var sideBox = new DarkComboBox { Name = $"sideBox_{name}", Margin = new Padding(0, 2, 14, 4) };
        var roleBox = new DarkComboBox { Name = $"roleBox_{name}", Margin = new Padding(0, 2, 14, 4) };
        var statusTag = WuberTheme.CreateTag(string.Empty, StatusOffBg, WuberTheme.Dim, WuberTheme.Iron);
        statusTag.Name = $"statusTag_{name}";
        statusTag.Anchor = AnchorStyles.Left;
        statusTag.Margin = new Padding(0, 3, 0, 3);
        var r = new CharacterRow(name, cb, realmBox, sideBox, roleBox, statusTag);

        cb.CheckedChanged += async (_, _) =>
        {
            if (r.Updating) return;
            CharacterChoice c = r.Choice;
            if (cb.Checked && c.Role == "c")
            {
                using var dlg = new ClickerConfirmDialog(r.ShownName);
                if (!_showClickerConfirm(dlg))
                {
                    r.Updating = true;
                    cb.Checked = false;
                    r.Updating = false;
                    return;
                }
            }
            KeepIfNew(r); // a character whose realm type and side the file says can be ticked with nothing picked by hand
            c.Ticked = cb.Checked;
            if (cb.Checked)
            {
                _engine.Settings.PendingForget = false;
                c.PendingOwnerOff = false;
            }
            else
            {
                c.RemovalAsked = false;
                c.PendingRelist = false;
            }
            c.PendingOff = !cb.Checked && (c.WasListed || c.SentUnconfirmed || c.PendingOff);
            _engine.SaveSettings();
            if (!_engine.Settings.Paused) await _engine.SyncAsync();
            RefreshView();
        };

        // Realm type, side and role can always be changed after setup: the game often names no realm and never the side.
        realmBox.SelectedIndexChanged += (_, _) =>
        {
            if (r.Updating || realmBox.SelectedIndex < 0 || realmBox.SelectedIndex == r.ShownRealm) return;
            if (realmBox.SelectedItem is not string rt || !ListRules.IsValidRealmType(rt)) return;
            r.ShownRealm = realmBox.SelectedIndex;
            _engine.Settings.KeepEachCharacterOnce(); // before the change: afterwards a saved twin would be left behind
            KeepIfNew(r);
            r.Choice.ChangeRealm(rt);
            SaveCharacterEdit();
        };
        sideBox.SelectedIndexChanged += (_, _) =>
        {
            if (r.Updating || sideBox.SelectedIndex < 0 || sideBox.SelectedIndex == r.ShownSide) return;
            string? side = (sideBox.SelectedItem as string) switch { "Horde" => "H", "Alliance" => "A", _ => null };
            if (side is null) return;
            r.ShownSide = sideBox.SelectedIndex;
            _engine.Settings.KeepEachCharacterOnce(); // before the change: afterwards a saved twin would be left on the old side
            KeepIfNew(r);
            r.Choice.ChangeSide(side);
            SaveCharacterEdit();
        };
        roleBox.SelectedIndexChanged += (_, _) =>
        {
            if (r.Updating || roleBox.SelectedIndex < 0 || roleBox.SelectedIndex == r.ShownRole) return;
            if (roleBox.SelectedIndex == 2 && cb.Checked)
            {
                using var dlg = new ClickerConfirmDialog(r.ShownName);
                if (!_showClickerConfirm(dlg))
                {
                    r.Updating = true;
                    roleBox.SelectedIndex = r.ShownRole;
                    r.Updating = false;
                    return;
                }
            }
            r.ShownRole = roleBox.SelectedIndex;
            _engine.Settings.KeepEachCharacterOnce();
            KeepIfNew(r);
            r.Choice.ChangeRole(r.ShownRole switch { 0 => "d", 2 => "c", _ => "r" });
            SaveCharacterEdit();
        };
        return r;
    }

    private static readonly Color StatusOffBg = ColorTranslator.FromHtml("#13131F");
    private static readonly Color StatusOnBg = ColorTranslator.FromHtml("#2D2610");
    private static readonly Color StatusOnBorder = ColorTranslator.FromHtml("#4D4020");
    private static readonly Color StatusOtherBg = ColorTranslator.FromHtml("#1B1B2A");
    private static readonly string[] SideItems = ["Horde", "Alliance"];
    private static readonly string[] SideItemsUnpicked = [FirstRunWindow.PickSide, "Horde", "Alliance"];
    private static readonly string[] RoleItems = ["Driver", "Rider", "Clicker"];
    private static readonly string[] RealmItems = [.. ListRules.RealmTypes];
    private static readonly string[] RealmItemsUnpicked = [FirstRunWindow.PickRealm, .. ListRules.RealmTypes];

    // Sets the row to what the character now says. Only what differs is touched, so an unchanged row costs next to nothing.
    /// <returns>True when the row needs laying out again: a text, a list of choices or a size changed. A tick, a pick or
    /// a colour only repaints the box it is on.</returns>
    private static bool UpdateRow(CharacterRow r, bool listMe, bool realmPicked, bool picked, string status, int statusWidth)
    {
        CharacterChoice c = r.Choice;
        bool changed = false;
        r.Updating = true;
        try
        {
            r.ShownName = CharacterName.Display(c.Name);
            if (r.Box.Text != r.ShownName) { r.Box.Text = r.ShownName; changed = true; }
            bool enabled = listMe && (picked || c.Ticked);
            if (r.Box.Enabled != enabled) r.Box.Enabled = enabled;
            bool ticked = listMe && c.Ticked;
            if (r.Box.Checked != ticked) r.Box.Checked = ticked;

            changed |= SetItems(r.Realm, realmPicked ? RealmItems : RealmItemsUnpicked);
            SetIndex(r.Realm, realmPicked ? r.Realm.Items.IndexOf(c.Realm) : 0);
            r.ShownRealm = r.Realm.SelectedIndex;
            bool sidePicked = ListRules.IsValidFaction(c.Faction);
            changed |= SetItems(r.Side, sidePicked ? SideItems : SideItemsUnpicked);
            SetIndex(r.Side, !sidePicked ? 0 : c.Faction == "A" ? 1 : 0);
            r.ShownSide = r.Side.SelectedIndex;
            changed |= SetItems(r.Role, RoleItems);
            SetIndex(r.Role, c.Role switch { "d" => 0, "c" => 2, _ => 1 });
            r.ShownRole = r.Role.SelectedIndex;

            if (!listMe) changed |= r.Status.SetLook(status, StatusOffBg, WuberTheme.Dim, WuberTheme.Iron);
            else if (status == "On the list") changed |= r.Status.SetLook(status, StatusOnBg, WuberTheme.Gold, StatusOnBorder);
            else changed |= r.Status.SetLook(status, StatusOtherBg, WuberTheme.Muted, WuberTheme.Iron);
            var min = new Size(statusWidth, 0);
            if (r.Status.MinimumSize != min) { r.Status.MinimumSize = min; changed = true; }
        }
        finally { r.Updating = false; }
        return changed;
    }

    private static bool SetItems(DarkComboBox box, string[] items)
    {
        if (box.Items.Count == items.Length)
        {
            bool same = true;
            for (int i = 0; i < items.Length && same; i++) same = Equals(box.Items[i], items[i]);
            if (same) return false;
        }
        box.BeginUpdate();
        box.Items.Clear();
        box.Items.AddRange(items);
        box.EndUpdate();
        box.SizeToItems(96);
        return true;
    }

    private static void SetIndex(ComboBox box, int index)
    {
        if (box.SelectedIndex != index) box.SelectedIndex = index;
    }

    // Puts the rows in the table in the order given. When it is the order already there, nothing moves; rows of
    // characters no longer shown are taken off and freed after the current message (the click that asked for the
    // redraw can belong to one of them).
    /// <returns>True when rows were added, taken off or moved.</returns>
    private bool PlaceRows(List<CharacterRow> wanted)
    {
        if (wanted.SequenceEqual(_rowOrder)) return false;
        var keep = new HashSet<CharacterRow>(wanted);
        var gone = new List<Control>();
        foreach (CharacterRow old in _rowOrder)
        {
            foreach (Control ctrl in old.Controls) _charsTable.Controls.Remove(ctrl);
            if (keep.Contains(old)) continue;
            _rows.Remove(old.Key);
            gone.AddRange(old.Controls);
        }
        int row = 1;
        foreach (CharacterRow r in wanted)
        {
            Control[] cells = r.Controls;
            for (int col = 0; col < cells.Length; col++) _charsTable.Controls.Add(cells[col], col, row);
            row++;
        }
        _charsTable.RowCount = row;
        _rowOrder = wanted;
        WuberTheme.DisposeAfterMessage(_charsTable, gone);
        return true;
    }

    internal const string ListOpensSoon = "This list opens soon. Nothing to do.";

    private string GetCharacterStatus(CharacterChoice c, bool listMe, bool picked = true)
    {
        // Sent, but the service has no list for this realm type yet: the next sends carry the character until it has.
        if (c.Ticked && listMe && c.SentUnconfirmed && !_engine.Settings.PendingForget && c.PreviousFaction is null && _engine.IsListNotOpen(c.Realm, c.Faction))
            return ListOpensSoon;
        bool waitingToSend = _engine.Settings.PendingForget || c.PendingOff || c.PendingOwnerOff || c.PreviousFaction is not null || (!c.Ticked && (c.WasListed || c.SentUnconfirmed)) || (c.Ticked && listMe && !c.WasListed);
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

    internal static string FormatSendLogLines(IReadOnlyList<string> lines) =>
        lines.Count == 0 ? "Nothing sent yet." : string.Join(Environment.NewLine, lines.Select(SendLog.MaskInstallId));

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
            Text = FormatSendLogLines(lines)
        };
        dlg.Controls.Add(box);
        dlg.ShowDialog(this);
    }
}

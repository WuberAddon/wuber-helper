using WuberHelper.Core;

namespace WuberHelper;

/// <summary>One character row as a window shows it.</summary>
internal sealed record ShownCharacter(string Name, string RealmText, string SideText, string RoleText, bool CanTick, bool Ticked, string Status);

public sealed class FirstRunWindow : ThemedForm
{
    internal const string RealmNotListedYet = "Not listed yet on this realm type";

    private sealed record CharRow(CharacterRecord Record, DarkCheckBox Tick, DarkComboBox? Realm, DarkComboBox Faction, DarkComboBox Role);

    // Nothing is guessed: a box starts on what the saved file says (the realm type, and the side a newer Wuber saves),
    // else on "Pick one". The game often names no realm, and an older Wuber saved no side.
    internal const string PickRealm = "Pick one", PickSide = "Pick one";

    private readonly IHelperEngine _engine;
    private readonly Action? _onJoined;
    private readonly Func<ClickerConfirmDialog, bool> _showClickerConfirm;
    private readonly Label _gameLabel = new() { AutoSize = true, ForeColor = WuberTheme.Muted, Margin = new Padding(0, 6, 0, 0) };
    private readonly Button _browseButton = new() { Text = "Show me your World of Warcraft folder", Margin = new Padding(0, 8, 0, 0) };
    private readonly TableLayoutPanel _rowsPanel = new() { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 4, Margin = new Padding(0) };
    private readonly ScrollList _rowsList;
    private readonly List<CharRow> _rows = new();
    private readonly Dictionary<string, DarkCheckBox> _boxes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DarkComboBox> _roleBoxes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DarkComboBox> _realmBoxes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DarkComboBox> _sideBoxes = new(StringComparer.OrdinalIgnoreCase);

    public Label pickNoteLabel { get; } = new()
    {
        Name = "pickNoteLabel",
        AutoSize = true,
        Visible = false,
        ForeColor = WuberTheme.Gold,
        Margin = new Padding(0, 8, 0, 0)
    };

    public Label clickerNoteLabel { get; } = new()
    {
        Name = "clickerNoteLabel",
        Text = "Only pick Clicker if you want to help other players' Warlocks summon. Your own crew doesn't need listing.",
        AutoSize = true,
        ForeColor = WuberTheme.Dim,
        Margin = new Padding(0, 8, 0, 0)
    };
    public Button joinButton { get; } = new() { Name = "joinButton", Text = "Join the Wuber list", Margin = new Padding(0, 4, 0, 0) };

    public FirstRunWindow(IHelperEngine engine, Action? onJoined = null, Func<ClickerConfirmDialog, bool>? showClickerConfirm = null)
    {
        _engine = engine;
        _onJoined = onJoined;
        _showClickerConfirm = showClickerConfirm ?? (dlg => dlg.ShowDialog(this) == DialogResult.OK && dlg.Confirmed);

        WuberTheme.StyleGhostButton(_browseButton, 34);
        WuberTheme.StyleGoldButton(joinButton, 36);
        _browseButton.Click += (_, _) => PickFolder();
        joinButton.Click += async (_, _) => await JoinAsync();

        var heroLeft = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 18, 0) };
        heroLeft.Controls.AddRange([
            WuberTheme.Eyebrow("First-run setup"),
            new Label { Text = "Join the Wuber list", AutoSize = true, Font = WuberTheme.HeadingFont, ForeColor = WuberTheme.Text },
            _gameLabel, _browseButton
        ]);
        var heroGrid = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0) };
        heroGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heroGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heroGrid.Controls.Add(heroLeft, 0, 0);
        heroGrid.Controls.Add(new PortalControl(crestMode: true) { Margin = new Padding(12, 0, 0, 0) }, 1, 0);

        var heroCard = new CardPanel(WuberTheme.HeaderBg, WuberTheme.Brass) { Margin = new Padding(0, 0, 0, 12) };
        heroCard.Controls.Add(heroGrid);

        var tableInner = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 1, Margin = new Padding(0) };
        tableInner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _rowsList = new ScrollList(_rowsPanel) { Name = "rowsList" };
        CharacterList = _rowsList;
        tableInner.Controls.Add(_rowsList, 0, 0);
        tableInner.Controls.Add(clickerNoteLabel, 0, 1);
        tableInner.Controls.Add(pickNoteLabel, 0, 2);
        _rowsPanel.SizeChanged += (_, _) => UpdateClickerNoteWidth();

        var tableCard = new CardPanel(WuberTheme.PanelBg, WuberTheme.Brass) { Margin = new Padding(0, 0, 0, 12) };
        tableCard.Controls.Add(tableInner);

        var note = new Label { Text = "Listed riders are found first when a driver opens.", AutoSize = true, ForeColor = WuberTheme.Muted, Margin = new Padding(0, 0, 0, 12) };

        var root = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Margin = new Padding(0) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.Controls.Add(heroCard, 0, 0);
        root.Controls.Add(tableCard, 0, 1);
        root.Controls.Add(note, 0, 2);
        root.Controls.Add(joinButton, 0, 3);
        SetContent(root);
        Populate();
        // A new player opens this before the game has saved anything. When they come back to the window after
        // playing, their characters are there: with no rows yet there are no picks to lose by looking again.
        Activated += (_, _) => { if (_rows.Count == 0) Populate(); };
    }

    /// <summary>The line under the heading that says what was found on this PC.</summary>
    internal string GameLineText => _gameLabel.Text;

    /// <summary>Every character row on screen, top to bottom.</summary>
    internal IReadOnlyList<ShownCharacter> ShownRows => _rows.Select(r => new ShownCharacter(
        CharacterName.Display(r.Record.Name),
        r.Realm is null ? RealmNotListedYet : r.Realm.SelectedItem as string ?? string.Empty,
        r.Faction.SelectedItem as string ?? string.Empty,
        r.Role.SelectedItem as string ?? string.Empty,
        r.Tick.Enabled, r.Tick.Checked, string.Empty)).ToList();

    public CheckBox? GetCharacterCheckBox(string name) => _boxes.GetValueOrDefault(name);
    public ComboBox? GetCharacterRoleComboBox(string name) => _roleBoxes.GetValueOrDefault(name);
    public ComboBox? GetCharacterRealmComboBox(string name) => _realmBoxes.GetValueOrDefault(name);
    public ComboBox? GetCharacterSideComboBox(string name) => _sideBoxes.GetValueOrDefault(name);
    private void PickFolder()
    {
        using var dlg = new FolderBrowserDialog { Description = "Show me your World of Warcraft folder" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _engine.UpdateGameFolder(dlg.SelectedPath);
        Populate();
    }

    private void Populate()
    {
        IDisposable rebuilding = _rowsList.Rebuild();
        WuberTheme.ClearAndDispose(_rowsPanel);
        _rows.Clear();
        _boxes.Clear();
        _roleBoxes.Clear();
        _realmBoxes.Clear();
        _sideBoxes.Clear();
        pickNoteLabel.Visible = false;

        // Read first: reading looks at the game folder again, and may find more than was there when the Helper started.
        IReadOnlyList<AccountSnapshot> snapshots = _engine.ReadSnapshots();
        GameInstallInfo g = _engine.GameInfo;
        _gameLabel.Text = g.Found ? GameFoundText(g, snapshots.Count) : "Game folder not found.";
        _browseButton.Visible = !g.Found;

        string[] headers = ["CHARACTER", "REALM TYPE", "HORDE OR ALLIANCE?", "DRIVER, RIDER OR CLICKER?"];
        for (int c = 0; c < headers.Length; c++)
        {
            _rowsPanel.Controls.Add(new Label
            {
                Text = headers[c], AutoSize = true, Font = WuberTheme.EyebrowFont, ForeColor = WuberTheme.Dim,
                Margin = new Padding(0, 0, c == headers.Length - 1 ? 0 : 14, 8)
            }, c, 0);
        }

        int rowIdx = 1;
        foreach (CharacterRecord ch in CharacterMerge.Merge(snapshots))
        {
            bool unknownRealm = ch.RealmType == AccountSnapshot.UnknownRealmType;
            // A realm type the game named that this Helper does not know (one newer than it is): that is certain, not a guess.
            bool unsupportedRealm = !unknownRealm && !ListRules.IsValidRealmType(ch.RealmType);
            string shownName = CharacterName.Display(ch.Name);
            var cb = new DarkCheckBox
            {
                Text = ch.ListMe ? shownName : $"{shownName} (\"List me\" is off in Wuber)",
                Enabled = ch.ListMe && !unsupportedRealm,
                Checked = ch.ListMe && !unsupportedRealm && ch.WasDriver && !ch.IsCrew,
                Margin = new Padding(0, 4, 14, 4)
            };
            Control realmCtrl;
            DarkComboBox? realmBox = null;
            if (unsupportedRealm)
            {
                realmCtrl = WuberTheme.CreateTag(RealmNotListedYet, WuberTheme.Night, WuberTheme.Muted, WuberTheme.Iron);
                realmCtrl.Margin = new Padding(0, 4, 14, 4);
            }
            else
            {
                // Always a box the player can change: the game often names no realm, and a named one can still be corrected.
                realmBox = new DarkComboBox { Name = $"realmBox_{ch.Name}", Margin = new Padding(0, 2, 12, 4) };
                if (unknownRealm) realmBox.Items.Add(PickRealm);
                foreach (string rt in ListRules.RealmTypes) realmBox.Items.Add(rt);
                realmBox.SelectedIndex = unknownRealm ? 0 : realmBox.Items.IndexOf(ch.RealmType);
                realmBox.SizeToItems(96);
                realmBox.SelectedIndexChanged += (_, _) => pickNoteLabel.Visible = false;
                realmCtrl = realmBox;
            }

            var fac = new DarkComboBox { Name = $"sideBox_{ch.Name}", Enabled = !unsupportedRealm, Margin = new Padding(0, 2, 12, 4) };
            fac.Items.AddRange([PickSide, "Horde", "Alliance"]);
            // The side the saved file says, when it says one; the player can still change it.
            fac.SelectedIndex = ch.Faction switch { "H" => 1, "A" => 2, _ => 0 };
            fac.SizeToItems(96);
            fac.SelectedIndexChanged += (_, _) => pickNoteLabel.Visible = false;

            var role = new DarkComboBox { Enabled = !unsupportedRealm, Margin = new Padding(0, 2, 0, 4) };
            role.Items.AddRange(["Driver", "Rider", "Clicker"]);
            int prevRoleIndex = ch.WasDriver ? 0 : 1;
            role.SelectedIndex = prevRoleIndex;
            role.SizeToItems(96);

            bool reverting = false;
            cb.CheckedChanged += (_, _) =>
            {
                if (reverting) return;
                if (cb.Checked && role.SelectedIndex == 2)
                {
                    using var dlg = new ClickerConfirmDialog(shownName);
                    if (!_showClickerConfirm(dlg))
                    {
                        reverting = true;
                        cb.Checked = false;
                        reverting = false;
                    }
                }
            };
            role.SelectedIndexChanged += (_, _) =>
            {
                if (reverting) return;
                if (cb.Checked && role.SelectedIndex == 2)
                {
                    using var dlg = new ClickerConfirmDialog(shownName);
                    if (!_showClickerConfirm(dlg))
                    {
                        reverting = true;
                        role.SelectedIndex = prevRoleIndex;
                        reverting = false;
                        return;
                    }
                }
                prevRoleIndex = role.SelectedIndex;
            };

            _rowsPanel.Controls.Add(cb, 0, rowIdx);
            _rowsPanel.Controls.Add(realmCtrl, 1, rowIdx);
            _rowsPanel.Controls.Add(fac, 2, rowIdx);
            _rowsPanel.Controls.Add(role, 3, rowIdx);
            _rows.Add(new CharRow(ch, cb, realmBox, fac, role));
            _boxes[ch.Name] = cb;
            _roleBoxes[ch.Name] = role;
            _sideBoxes[ch.Name] = fac;
            if (realmBox is not null) _realmBoxes[ch.Name] = realmBox;
            rowIdx++;
        }
        rebuilding.Dispose();
        joinButton.Enabled = _rows.Count > 0;
        UpdateClickerNoteWidth();
    }

    private void UpdateClickerNoteWidth()
    {
        int w = Math.Max(_rowsPanel.Width, _rowsPanel.PreferredSize.Width);
        if (w > 0)
        {
            clickerNoteLabel.MaximumSize = new Size(Math.Max(320, w), 0);
            pickNoteLabel.MaximumSize = new Size(Math.Max(320, w), 0);
        }
    }

    internal static string GameFoundText(GameInstallInfo g, int filesRead)
    {
        string text = $"Game folder found. Wuber {g.WuberVersion ?? ""} found.".Replace("  ", " ");
        int found = g.SavedFiles.Count;
        if (found > 1) text += $" Characters from {filesRead} of {found} account folders.";
        else if (found == 1 && filesRead == 0) text += " Your saved file could not be read.";
        return text;
    }

    private static string? PickedRealm(CharRow r) =>
        r.Realm?.SelectedItem is string s && ListRules.IsValidRealmType(s) ? s : null;

    private static string? PickedSide(CharRow r) => r.Faction.SelectedIndex switch { 1 => "H", 2 => "A", _ => null };

    private async Task JoinAsync()
    {
        // A ticked character needs its realm type and side: the Helper does not guess them.
        List<string> missing = _rows
            .Where(r => r.Record.ListMe && r.Tick.Checked && (PickedRealm(r) is null || PickedSide(r) is null))
            .Select(r => CharacterName.Display(r.Record.Name)).ToList();
        if (missing.Count > 0)
        {
            pickNoteLabel.Text = $"Pick the realm type and Horde or Alliance for {string.Join(", ", missing)}, then press Join again.";
            pickNoteLabel.Visible = true;
            return;
        }
        joinButton.Enabled = false;
        _engine.Settings.Characters.Clear();
        foreach (CharRow r in _rows)
        {
            if (r.Realm is null) continue; // a realm type this Helper does not know
            _engine.Settings.Characters.Add(new CharacterChoice
            {
                Name = r.Record.Name,
                // An unticked character may be left unpicked; it can be picked later in the main window.
                Realm = PickedRealm(r) ?? string.Empty,
                RealmPicked = PickedRealm(r) is not null,
                Faction = PickedSide(r) ?? string.Empty,
                Role = r.Role.SelectedIndex switch { 0 => "d", 2 => "c", _ => "r" },
                Ticked = r.Record.ListMe && r.Tick.Checked
            });
        }
        _engine.SaveSettings();
        await _engine.SyncAsync();
        _onJoined?.Invoke();
    }
}

using WuberHelper.Core;

namespace WuberHelper;

public sealed class FirstRunWindow : ThemedForm
{
    private sealed record CharRow(CharacterRecord Record, DarkCheckBox Tick, DarkComboBox Faction, DarkComboBox Role);

    private readonly IHelperEngine _engine;
    private readonly Action? _onJoined;
    private readonly Func<ClickerConfirmDialog, bool> _showClickerConfirm;
    private readonly Label _gameLabel = new() { AutoSize = true, ForeColor = WuberTheme.Muted, Margin = new Padding(0, 6, 0, 0) };
    private readonly Button _browseButton = new() { Text = "Show me your World of Warcraft folder", Margin = new Padding(0, 8, 0, 0) };
    private readonly TableLayoutPanel _rowsPanel = new() { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 4, Margin = new Padding(0) };
    private readonly List<CharRow> _rows = new();
    private readonly Dictionary<string, DarkCheckBox> _boxes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DarkComboBox> _roleBoxes = new(StringComparer.OrdinalIgnoreCase);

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
        tableInner.Controls.Add(_rowsPanel, 0, 0);
        tableInner.Controls.Add(clickerNoteLabel, 0, 1);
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
    }

    public CheckBox? GetCharacterCheckBox(string name) => _boxes.GetValueOrDefault(name);
    public ComboBox? GetCharacterRoleComboBox(string name) => _roleBoxes.GetValueOrDefault(name);

    private void PickFolder()
    {
        using var dlg = new FolderBrowserDialog { Description = "Show me your World of Warcraft folder" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _engine.UpdateGameFolder(dlg.SelectedPath);
        Populate();
    }

    private void Populate()
    {
        _rowsPanel.Controls.Clear();
        _rows.Clear();
        _boxes.Clear();
        _roleBoxes.Clear();

        GameInstallInfo g = _engine.GameInfo;
        _gameLabel.Text = g.Found ? $"Game folder found. Wuber {g.WuberVersion ?? ""} found.".Replace("  ", " ") : "Game folder not found.";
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
        foreach (CharacterRecord ch in _engine.ReadSnapshots().SelectMany(s => s.Characters))
        {
            bool supportedRealm = ListRules.IsValidRealmType(ch.RealmType);
            var cb = new DarkCheckBox
            {
                Text = ch.ListMe ? ch.Name : $"{ch.Name} (\"List me\" is off in Wuber)",
                Enabled = ch.ListMe && supportedRealm,
                Checked = ch.ListMe && supportedRealm && ch.WasDriver && !ch.IsCrew,
                Margin = new Padding(0, 4, 14, 4)
            };
            Control realmCtrl = WuberTheme.CreateTag(
                supportedRealm ? ch.RealmType
                    : ch.RealmType == AccountSnapshot.UnknownRealmType ? "Unknown realm type" : "Not listed yet on this realm type",
                WuberTheme.Night, WuberTheme.Muted, WuberTheme.Iron);
            realmCtrl.Margin = new Padding(0, 4, 14, 4);

            var fac = new DarkComboBox { Enabled = ch.ListMe && supportedRealm, Margin = new Padding(0, 2, 12, 4) };
            fac.Items.AddRange(["Horde", "Alliance"]);
            fac.SelectedIndex = 0;
            fac.SizeToItems(96);

            var role = new DarkComboBox { Enabled = ch.ListMe && supportedRealm, Margin = new Padding(0, 2, 0, 4) };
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
                    using var dlg = new ClickerConfirmDialog(ch.Name);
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
                    using var dlg = new ClickerConfirmDialog(ch.Name);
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
            _rows.Add(new CharRow(ch, cb, fac, role));
            _boxes[ch.Name] = cb;
            _roleBoxes[ch.Name] = role;
            rowIdx++;
        }
        joinButton.Enabled = _rows.Count > 0;
        UpdateClickerNoteWidth();
    }

    private void UpdateClickerNoteWidth()
    {
        int w = Math.Max(_rowsPanel.Width, _rowsPanel.PreferredSize.Width);
        if (w > 0) clickerNoteLabel.MaximumSize = new Size(Math.Max(320, w), 0);
    }

    private async Task JoinAsync()
    {
        joinButton.Enabled = false;
        _engine.Settings.Characters.Clear();
        foreach (CharRow r in _rows)
        {
            if (!ListRules.IsValidRealmType(r.Record.RealmType)) continue;
            _engine.Settings.Characters.Add(new CharacterChoice
            {
                Name = r.Record.Name,
                Realm = r.Record.RealmType,
                Faction = r.Faction.SelectedIndex == 1 ? "A" : "H",
                Role = r.Role.SelectedIndex switch { 0 => "d", 2 => "c", _ => "r" },
                Ticked = r.Record.ListMe && r.Tick.Checked
            });
        }
        _engine.SaveSettings();
        await _engine.SyncAsync();
        _onJoined?.Invoke();
    }
}

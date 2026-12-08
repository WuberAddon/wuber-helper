using WuberHelper.Core;

namespace WuberHelper;

public sealed class FirstRunWindow : Form
{
    private sealed record CharRow(CharacterRecord Record, CheckBox Tick, ComboBox Faction, ComboBox Role);

    private readonly IHelperEngine _engine;
    private readonly Action? _onJoined;
    private readonly Label _gameLabel = new() { AutoSize = true, Margin = new Padding(0, 0, 0, 8) };
    private readonly Button _browseButton = new() { Text = "Show me your World of Warcraft folder", AutoSize = true, Margin = new Padding(0, 0, 0, 8) };
    private readonly TableLayoutPanel _rowsPanel = new() { AutoSize = true, ColumnCount = 4, Margin = new Padding(0, 6, 0, 8) };
    private readonly List<CharRow> _rows = new();
    private readonly Dictionary<string, CheckBox> _boxes = new(StringComparer.OrdinalIgnoreCase);

    public Button joinButton { get; } = new() { Name = "joinButton", Text = "Join the Wuber list", AutoSize = true, Padding = new Padding(10, 4, 10, 4) };

    public FirstRunWindow(IHelperEngine engine, Action? onJoined = null)
    {
        _engine = engine;
        _onJoined = onJoined;
        Text = "Wuber Helper";
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        Padding = new Padding(16);

        var root = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        _browseButton.Click += (_, _) => PickFolder();
        joinButton.Click += async (_, _) => await JoinAsync();
        var note = new Label { Text = "Listed riders are found first when a driver opens.", AutoSize = true, Margin = new Padding(0, 4, 0, 10) };

        root.Controls.AddRange([_gameLabel, _browseButton, _rowsPanel, note, joinButton]);
        Controls.Add(root);
        Populate();
    }

    public CheckBox? GetCharacterCheckBox(string name) => _boxes.GetValueOrDefault(name);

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

        GameInstallInfo g = _engine.GameInfo;
        _gameLabel.Text = g.Found ? $"Game folder found. Wuber {g.WuberVersion ?? ""} found.".Replace("  ", " ") : "Game folder not found.";
        _browseButton.Visible = !g.Found;

        _rowsPanel.Controls.Add(new Label { Text = "Character", AutoSize = true, Font = new Font(Font, FontStyle.Bold) }, 0, 0);
        _rowsPanel.Controls.Add(new Label { Text = "Realm type", AutoSize = true, Font = new Font(Font, FontStyle.Bold) }, 1, 0);
        _rowsPanel.Controls.Add(new Label { Text = "Horde or Alliance?", AutoSize = true, Font = new Font(Font, FontStyle.Bold) }, 2, 0);
        _rowsPanel.Controls.Add(new Label { Text = "Driver, rider or clicker?", AutoSize = true, Font = new Font(Font, FontStyle.Bold) }, 3, 0);

        int rowIdx = 1;
        foreach (CharacterRecord ch in _engine.ReadSnapshots().SelectMany(s => s.Characters))
        {
            bool supportedRealm = ListRules.IsValidRealmType(ch.RealmType);
            var cb = new CheckBox
            {
                Text = ch.ListMe ? ch.Name : $"{ch.Name} (\"List me\" is off in Wuber)",
                AutoSize = true,
                Enabled = ch.ListMe && supportedRealm,
                Checked = ch.ListMe && supportedRealm && ch.WasDriver
            };
            var realmLbl = new Label { Text = supportedRealm ? ch.RealmType : "Not listed yet on this realm type", AutoSize = true, Padding = new Padding(6, 4, 10, 0) };
            var fac = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 95, Enabled = ch.ListMe && supportedRealm };
            fac.Items.AddRange(["Horde", "Alliance"]);
            fac.SelectedIndex = 0;

            var role = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 95, Enabled = ch.ListMe && supportedRealm };
            role.Items.AddRange(["Driver", "Rider", "Clicker"]);
            role.SelectedIndex = ch.WasDriver ? 0 : 1;

            _rowsPanel.Controls.Add(cb, 0, rowIdx);
            _rowsPanel.Controls.Add(realmLbl, 1, rowIdx);
            _rowsPanel.Controls.Add(fac, 2, rowIdx);
            _rowsPanel.Controls.Add(role, 3, rowIdx);
            _rows.Add(new CharRow(ch, cb, fac, role));
            _boxes[ch.Name] = cb;
            rowIdx++;
        }
        joinButton.Enabled = _rows.Count > 0;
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

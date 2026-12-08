using System.Text.Json;
using WuberHelper.Core;

namespace WuberHelper;

public sealed class MainWindow : Form
{
    private readonly IHelperEngine _engine;
    private readonly IStartupRegistry _startup;
    private readonly Func<string, bool> _confirm;
    private readonly Action<string> _openUrl;
    private readonly Label _statusLabel = new() { AutoSize = true };
    private readonly Label _gameLabel = new() { AutoSize = true, Margin = new Padding(0, 4, 0, 8) };
    private readonly FlowLayoutPanel _charsPanel = new() { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
    private readonly Label _listSummaryLabel = new() { AutoSize = true };
    private readonly Label _sentLabel = new() { AutoSize = true };

    internal bool AllowClose;
    public Button pauseButton { get; } = new() { Name = "pauseButton", Text = "Pause", AutoSize = true };
    public Button forgetButton { get; } = new() { Name = "forgetButton", Text = "Take all my names off", AutoSize = true };
    public Button websiteButton { get; } = new() { Name = "websiteButton", Text = "Open the website", AutoSize = true };
    public Button seeSentButton { get; } = new() { Name = "seeSentButton", Text = "See exactly what was sent", AutoSize = true };
    public CheckBox startWithWindowsCheckBox { get; } = new() { Name = "startWithWindowsCheckBox", Text = "Start with Windows", AutoSize = true };

    public MainWindow(IHelperEngine engine, IStartupRegistry startupRegistry, Func<string, bool>? confirmAction = null, Action<string>? openUrl = null)
    {
        _engine = engine;
        _startup = startupRegistry;
        _confirm = confirmAction ?? (msg => MessageBox.Show(this, msg, "Wuber Helper", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes);
        _openUrl = openUrl ?? (_ => { });

        Text = "Wuber Helper";
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        Padding = new Padding(16);

        var header = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        header.Controls.Add(new Label { Text = "Wuber Helper 1.0.0", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 0, 20, 0) });
        header.Controls.Add(_statusLabel);

        startWithWindowsCheckBox.Checked = _startup.IsEnabled();
        startWithWindowsCheckBox.CheckedChanged += (_, _) =>
        {
            _startup.SetEnabled(startWithWindowsCheckBox.Checked);
            _engine.Settings.StartWithWindows = startWithWindowsCheckBox.Checked;
            _engine.SaveSettings();
        };
        pauseButton.Click += (_, _) => { _engine.SetPaused(!_engine.Settings.Paused); RefreshView(); };
        forgetButton.Click += async (_, _) =>
        {
            if (!_confirm("Take all your names off the Wuber list?")) return;
            await _engine.ForgetAsync();
            RefreshView();
        };
        websiteButton.Click += (_, _) => _openUrl("https://wuber.io/");
        seeSentButton.Click += (_, _) => ShowSendLog();

        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 10, 0, 0) };
        actions.Controls.AddRange([pauseButton, forgetButton, websiteButton]);

        var root = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        root.Controls.AddRange([
            header, _gameLabel,
            SectionHeader("YOUR CHARACTERS"), _charsPanel,
            SectionHeader("THE LIST ON THIS PC"), _listSummaryLabel,
            new Label { Text = "Restart the game once so it finds the Wuber list. After that, /reload is enough.", AutoSize = true, Margin = new Padding(0, 2, 0, 8) },
            _sentLabel, seeSentButton, startWithWindowsCheckBox, actions
        ]);
        Controls.Add(root);
        FormClosing += (_, e) => { if (!AllowClose) { e.Cancel = true; Hide(); } };
        RefreshView();
    }

    public string GetListSummaryText() => _listSummaryLabel.Text;
    public string GetSentText() => _sentLabel.Text;
    public CheckBox? GetCharacterCheckBox(string name) =>
        _charsPanel.Controls.OfType<CheckBox>().FirstOrDefault(cb => cb.Text.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase));

    private Label SectionHeader(string text) => new() { Text = text, AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, 8, 0, 4) };

    public void RefreshView()
    {
        _statusLabel.Text = _engine.Settings.Paused ? "paused" : "connected";
        pauseButton.Text = _engine.Settings.Paused ? "Resume" : "Pause";

        GameInstallInfo g = _engine.GameInfo;
        _gameLabel.Text = g.Found ? $"Game folder found. Wuber {g.WuberVersion ?? ""} found.".Replace("  ", " ") : "Game folder not found.";

        var listMeMap = _engine.ReadSnapshots().SelectMany(s => s.Characters).ToDictionary(c => (c.Name.ToLowerInvariant(), c.RealmType), c => c.ListMe);
        _charsPanel.Controls.Clear();
        foreach (CharacterChoice c in _engine.Settings.Characters)
        {
            bool listMe = !listMeMap.TryGetValue((c.Name.ToLowerInvariant(), c.Realm), out bool lm) || lm;
            string fac = c.Faction == "A" ? "Alliance" : "Horde";
            string role = c.Role switch { "d" => "Driver", "c" => "Clicker", _ => "Rider" };
            string state = !listMe ? "\"List me\" is off in Wuber" : (c.WasListed ? "on the list" : "not on the list");
            var cb = new CheckBox { Text = $"{c.Name}   {c.Realm}   {fac}   {role}   {state}", AutoSize = true, Enabled = listMe, Checked = listMe && c.Ticked };
            cb.CheckedChanged += async (_, _) =>
            {
                c.Ticked = cb.Checked;
                _engine.SaveSettings();
                if (!_engine.Settings.Paused) await _engine.SyncAsync();
                RefreshView();
            };
            _charsPanel.Controls.Add(cb);
        }

        List<string> listLines = _engine.HeldLists.Values.Select(l =>
        {
            int d = l.Names.Count(n => n.Role == "d"), r = l.Names.Count(n => n.Role == "r"), cl = l.Names.Count(n => n.Role == "c");
            return $"{l.Realm} {(l.Faction == "A" ? "Alliance" : "Horde")}: {d} {(d == 1 ? "driver" : "drivers")}, {r} {(r == 1 ? "rider" : "riders")}, {cl} {(cl == 1 ? "clicker" : "clickers")}";
        }).ToList();
        string fetched = _engine.LastFetchedAt is DateTimeOffset ft ? $"Fetched {ft.LocalDateTime:HH:mm}. " : string.Empty;
        listLines.Add($"{fetched}The game loads it at your next login or /reload.");
        _listSummaryLabel.Text = string.Join(Environment.NewLine, listLines);

        _sentLabel.Text = FormatLastSent(_engine.ReadSendLog().LastOrDefault());
    }

    private static string FormatLastSent(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return "Nothing sent yet.";
        string[] parts = line.Split('\t', 3);
        if (parts.Length < 3 || !DateTimeOffset.TryParse(parts[0], out DateTimeOffset dt)) return "Nothing sent yet.";
        try
        {
            using JsonDocument doc = JsonDocument.Parse(parts[2]);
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
        var box = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
            Font = new Font(FontFamily.GenericMonospace, 9f),
            Text = lines.Count == 0 ? "Nothing sent yet." : string.Join(Environment.NewLine, lines)
        };
        dlg.Controls.Add(box);
        dlg.ShowDialog(this);
    }
}

using System.Text.Json;
using WuberHelper.Core;

namespace WuberHelper;

public sealed class MainWindow : Form
{
    private readonly IHelperEngine _engine;
    private readonly IStartupRegistry _startup;
    private readonly Func<string, bool> _confirm;
    private readonly Action<string> _openUrl;
    private readonly LampBadge _lamp = new();
    private readonly PortalControl _portal = new(crestMode: false);
    private readonly Label _gameLabel = new() { AutoSize = true, ForeColor = WuberTheme.Muted, Margin = new Padding(0, 4, 0, 10) };
    private readonly FlowLayoutPanel _charsPanel = new() { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
    private readonly Label _listSummaryLabel = new() { AutoSize = true, ForeColor = WuberTheme.Text, Margin = new Padding(0, 0, 0, 4) };
    private readonly Label _sentLabel = new() { AutoSize = true, Font = WuberTheme.MonoFont, ForeColor = WuberTheme.Muted, Margin = new Padding(0, 0, 0, 6) };

    internal bool AllowClose;
    public Button pauseButton { get; } = new() { Name = "pauseButton", Text = "Pause", AutoSize = true, Height = 32 };
    public Button forgetButton { get; } = new() { Name = "forgetButton", Text = "Take all my names off", AutoSize = true, Height = 32 };
    public Button websiteButton { get; } = new() { Name = "websiteButton", Text = "Open the website", AutoSize = true, Height = 32 };
    public Button seeSentButton { get; } = new() { Name = "seeSentButton", Text = "See exactly what was sent", AutoSize = true, Height = 30 };
    public CheckBox startWithWindowsCheckBox { get; } = new() { Name = "startWithWindowsCheckBox", Text = "Start with Windows", AutoSize = true, ForeColor = WuberTheme.Text, Margin = new Padding(0, 6, 18, 0) };

    public MainWindow(IHelperEngine engine, IStartupRegistry startupRegistry, Func<string, bool>? confirmAction = null, Action<string>? openUrl = null)
    {
        _engine = engine;
        _startup = startupRegistry;
        _confirm = confirmAction ?? (msg => MessageBox.Show(this, msg, "Wuber Helper", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes);
        _openUrl = openUrl ?? (_ => { });

        WuberTheme.ApplyDarkChrome(this);
        Text = "Wuber Helper";
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        Padding = new Padding(18);

        WuberTheme.StyleGhostButton(pauseButton);
        WuberTheme.StyleGhostButton(forgetButton);
        WuberTheme.StyleGhostButton(seeSentButton);
        WuberTheme.StyleGoldButton(websiteButton);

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

        var crest = new PictureBox { Image = WuberTheme.LoadImage("WuberHelper.Resources.logo-96.png"), SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(30, 30), Margin = new Padding(0, 0, 10, 0) };
        var titleBlock = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 24, 0) };
        titleBlock.Controls.Add(new Label { Text = "Wuber Helper 1.0.0", AutoSize = true, Font = WuberTheme.UiBold, ForeColor = WuberTheme.Text });
        titleBlock.Controls.Add(new Label { Text = "Night & iron dispatch companion", AutoSize = true, UseMnemonic = false, Font = WuberTheme.MonoFont, ForeColor = WuberTheme.Dim });

        var brandRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        brandRow.Controls.AddRange([crest, titleBlock]);

        var header = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 4) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(brandRow, 0, 0);
        header.Controls.Add(_lamp, 1, 0);

        var charsCard = new CardPanel(WuberTheme.PanelBg, WuberTheme.Brass) { Margin = new Padding(0, 0, 0, 12), MinimumSize = new Size(560, 0) };
        var charsInner = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        charsInner.Controls.AddRange([WuberTheme.Eyebrow("YOUR CHARACTERS"), _charsPanel]);
        charsCard.Controls.Add(charsInner);

        var meterLeft = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 16, 0) };
        meterLeft.Controls.AddRange([
            WuberTheme.Eyebrow("THE LIST ON THIS PC"),
            _listSummaryLabel,
            new Label { Text = "Restart the game once so it finds the Wuber list. After that, /reload is enough.", AutoSize = true, ForeColor = WuberTheme.Dim }
        ]);
        var meterGrid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0) };
        meterGrid.Controls.Add(meterLeft, 0, 0);
        meterGrid.Controls.Add(_portal, 1, 0);

        var meterCard = new CardPanel(WuberTheme.MeterBg, WuberTheme.Gold) { Margin = new Padding(0, 0, 0, 12), MinimumSize = new Size(560, 0) };
        meterCard.Controls.Add(meterGrid);

        var sentCard = new CardPanel(WuberTheme.Panel2Bg, WuberTheme.Iron) { Margin = new Padding(0, 0, 0, 12), MinimumSize = new Size(560, 0) };
        var sentInner = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        sentInner.Controls.AddRange([_sentLabel, seeSentButton]);
        sentCard.Controls.Add(sentInner);

        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        actions.Controls.AddRange([startWithWindowsCheckBox, pauseButton, forgetButton, websiteButton]);

        var root = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        root.Controls.AddRange([header, _gameLabel, charsCard, meterCard, sentCard, actions]);
        Controls.Add(root);
        FormClosing += (_, e) => { if (!AllowClose) { e.Cancel = true; Hide(); } };
        RefreshView();
    }

    public string GetListSummaryText() => _listSummaryLabel.Text;
    public string GetSentText() => _sentLabel.Text;
    public CheckBox? GetCharacterCheckBox(string name) =>
        _charsPanel.Controls.OfType<CheckBox>().FirstOrDefault(cb => cb.Text.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase));

    public void RefreshView()
    {
        bool paused = _engine.Settings.Paused;
        _lamp.SetPaused(paused);
        pauseButton.Text = paused ? "Resume" : "Pause";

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
            var cb = new CheckBox
            {
                Text = $"{c.Name}   {c.Realm}   {fac}   {role}   {state}",
                AutoSize = true, ForeColor = listMe ? WuberTheme.Text : WuberTheme.Dim,
                Enabled = listMe, Checked = listMe && c.Ticked, Margin = new Padding(0, 2, 0, 2)
            };
            cb.CheckedChanged += async (_, _) =>
            {
                c.Ticked = cb.Checked;
                _engine.SaveSettings();
                if (!_engine.Settings.Paused) await _engine.SyncAsync();
                RefreshView();
            };
            _charsPanel.Controls.Add(cb);
        }

        int totalNames = 0;
        List<string> listLines = _engine.HeldLists.Values.Select(l =>
        {
            totalNames += l.Names.Count;
            int d = l.Names.Count(n => n.Role == "d"), r = l.Names.Count(n => n.Role == "r"), cl = l.Names.Count(n => n.Role == "c");
            return $"{l.Realm} {(l.Faction == "A" ? "Alliance" : "Horde")}: {d} {(d == 1 ? "driver" : "drivers")}, {r} {(r == 1 ? "rider" : "riders")}, {cl} {(cl == 1 ? "clicker" : "clickers")}";
        }).ToList();
        string fetched = _engine.LastFetchedAt is DateTimeOffset ft ? $"Fetched {ft.LocalDateTime:HH:mm}. " : string.Empty;
        listLines.Add($"{fetched}The game loads it at your next login or /reload.");
        _listSummaryLabel.Text = string.Join(Environment.NewLine, listLines);
        _portal.SetState(totalNames, paused);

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

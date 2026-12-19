using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using WuberHelper.Core;

namespace WuberHelper.Linux;

/// <summary>First-run setup: the same choices, in the same order, as FirstRunWindow in the Windows Helper.</summary>
public sealed class FirstRunWindow : Window
{
    private const string PickOne = "Pick one", RealmNotListedYet = "Not listed yet on this realm type";
    private const string ClickerNote = "Only pick Clicker if you want to help other players' Warlocks summon. Your own crew doesn't need listing.";

    private sealed record CharRow(CharacterRecord Record, CheckBox Tick, ComboBox? Realm, ComboBox Faction, ComboBox Role);

    private readonly IHelperEngine _engine;
    private readonly Action _onJoined;
    private readonly TextBlock _gameLabel = Ui.Text(string.Empty, "muted");
    private readonly Button _browseButton;
    private readonly Grid _rowsGrid = new() { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto") };
    private readonly TextBlock _pickNote = Ui.Text(string.Empty, "", 640);
    private readonly Button _joinButton;
    private readonly List<CharRow> _rows = new();

    public FirstRunWindow(IHelperEngine engine, Action onJoined)
    {
        _engine = engine;
        _onJoined = onJoined;
        Title = "Wuber Helper";
        Icon = Ui.Icon();
        SizeToContent = SizeToContent.WidthAndHeight;
        MaxHeight = 900;
        _browseButton = Ui.Button("Show me your World of Warcraft folder", click: () => _ = PickFolderAsync());
        _joinButton = Ui.Button("Join the Wuber list", gold: true, () => _ = JoinAsync());
        _pickNote.Foreground = Ui.Brush("#F9C53E");
        _pickNote.IsVisible = false;

        var heroLeft = Ui.Column(Ui.Eyebrow("First-run setup"), Ui.Text("Join the Wuber list", "heading"), _gameLabel, _browseButton);
        heroLeft.Spacing = 6;
        var hero = new DockPanel();
        hero.Children.Add(new Image { Source = Ui.Image("logo-96.png"), Width = 96, Height = 96, Margin = new Thickness(12, 0, 0, 0), [DockPanel.DockProperty] = Dock.Right });
        hero.Children.Add(heroLeft);

        var table = Ui.Column(
            new ScrollViewer { Content = _rowsGrid, MaxHeight = 420, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto },
            Ui.Text(ClickerNote, "dim", 640), _pickNote);
        table.Spacing = 8;

        Content = new StackPanel
        {
            Margin = new Thickness(18),
            Children =
            {
                Ui.Card("#0D0D19", "#5C4B22", hero),
                Ui.Card("#14141F", "#5C4B22", table),
                Ui.Text("Listed riders are found first when a driver opens.", "muted"),
                _joinButton
            },
            Spacing = 0
        };
        _joinButton.Margin = new Thickness(0, 12, 0, 0);
        Populate();
        // A new player opens this before the game has saved anything; when they come back after playing, their characters are there.
        Activated += (_, _) => { if (_rows.Count == 0) Populate(); };
    }

    private async Task PickFolderAsync()
    {
        IReadOnlyList<IStorageFolder> picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Show me your World of Warcraft folder" });
        if (picked.Count == 0 || picked[0].TryGetLocalPath() is not string path) return;
        _engine.UpdateGameFolder(path);
        Populate();
    }

    private void Populate()
    {
        _rowsGrid.Children.Clear();
        _rowsGrid.RowDefinitions.Clear();
        _rows.Clear();
        _pickNote.IsVisible = false;

        // Read first: reading looks at the game folder again.
        IReadOnlyList<AccountSnapshot> snapshots = _engine.ReadSnapshots();
        GameInstallInfo g = _engine.GameInfo;
        _gameLabel.Text = g.Found ? HelperText.GameFound(g, snapshots.Count) : "Game folder not found. Start World of Warcraft and come back here, or show me the folder.";
        _browseButton.IsVisible = !g.Found;

        AddRow(new[] { "CHARACTER", "REALM TYPE", "HORDE OR ALLIANCE?", "DRIVER, RIDER OR CLICKER?" }.Select(h => (Control)Ui.Text(h, "eyebrow head")).ToArray());
        foreach (CharacterRecord ch in CharacterMerge.Merge(snapshots))
        {
            bool unknownRealm = ch.RealmType == AccountSnapshot.UnknownRealmType;
            bool unsupportedRealm = !unknownRealm && !ListRules.IsValidRealmType(ch.RealmType);
            string shownName = CharacterName.Display(ch.Name);
            var tick = new CheckBox
            {
                Content = ch.ListMe ? shownName : $"{shownName} (\"List me\" is off in Wuber)",
                IsEnabled = ch.ListMe && !unsupportedRealm,
                IsChecked = ch.ListMe && !unsupportedRealm && ch.WasDriver && !ch.IsCrew
            };
            ComboBox? realm = null;
            Control realmCell;
            if (unsupportedRealm)
            {
                realmCell = Ui.Tag(RealmNotListedYet, "#0B0B16", "#A7A4BA", "#2A2A3A");
            }
            else
            {
                realm = new ComboBox { ItemsSource = (unknownRealm ? [PickOne] : Array.Empty<string>()).Concat(ListRules.RealmTypes).ToList() };
                realm.SelectedItem = unknownRealm ? PickOne : ch.RealmType;
                realm.SelectionChanged += (_, _) => _pickNote.IsVisible = false;
                realmCell = realm;
            }
            var side = new ComboBox { ItemsSource = new[] { PickOne, "Horde", "Alliance" }, IsEnabled = !unsupportedRealm };
            side.SelectedIndex = ch.Faction switch { "H" => 1, "A" => 2, _ => 0 };
            side.SelectionChanged += (_, _) => _pickNote.IsVisible = false;
            var role = new ComboBox { ItemsSource = new[] { "Driver", "Rider", "Clicker" }, IsEnabled = !unsupportedRealm, SelectedIndex = ch.WasDriver ? 0 : 1 };

            int shownRole = role.SelectedIndex;
            bool reverting = false;
            tick.IsCheckedChanged += async (_, _) =>
            {
                if (reverting || tick.IsChecked != true || role.SelectedIndex != 2) return;
                if (await Ui.ConfirmClicker(this, shownName)) return;
                reverting = true;
                tick.IsChecked = false;
                reverting = false;
            };
            role.SelectionChanged += async (_, _) =>
            {
                if (reverting || role.SelectedIndex == shownRole) return;
                if (tick.IsChecked == true && role.SelectedIndex == 2 && !await Ui.ConfirmClicker(this, shownName))
                {
                    reverting = true;
                    role.SelectedIndex = shownRole;
                    reverting = false;
                    return;
                }
                shownRole = role.SelectedIndex;
            };

            AddRow(tick, realmCell, side, role);
            _rows.Add(new CharRow(ch, tick, realm, side, role));
        }
        _joinButton.IsEnabled = _rows.Count > 0;
    }

    private void AddRow(params Control[] cells)
    {
        int row = _rowsGrid.RowDefinitions.Count;
        _rowsGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (int c = 0; c < cells.Length; c++)
        {
            Grid.SetRow(cells[c], row);
            Grid.SetColumn(cells[c], c);
            cells[c].VerticalAlignment = VerticalAlignment.Center;
            _rowsGrid.Children.Add(cells[c]);
        }
    }

    private static string? PickedRealm(CharRow r) => r.Realm?.SelectedItem is string s && ListRules.IsValidRealmType(s) ? s : null;

    private static string? PickedSide(CharRow r) => r.Faction.SelectedIndex switch { 1 => "H", 2 => "A", _ => null };

    private async Task JoinAsync()
    {
        // A ticked character needs its realm type and side: the Helper does not guess them.
        List<string> missing = _rows
            .Where(r => r.Record.ListMe && r.Tick.IsChecked == true && (PickedRealm(r) is null || PickedSide(r) is null))
            .Select(r => CharacterName.Display(r.Record.Name)).ToList();
        if (missing.Count > 0)
        {
            _pickNote.Text = $"Pick the realm type and Horde or Alliance for {string.Join(", ", missing)}, then press Join again.";
            _pickNote.IsVisible = true;
            return;
        }
        _joinButton.IsEnabled = false;
        _engine.Settings.Characters.Clear();
        foreach (CharRow r in _rows)
        {
            if (r.Realm is null) continue; // a realm type the list does not carry yet
            _engine.Settings.Characters.Add(new CharacterChoice
            {
                Name = r.Record.Name,
                Realm = PickedRealm(r) ?? string.Empty,
                RealmPicked = PickedRealm(r) is not null,
                Faction = PickedSide(r) ?? string.Empty,
                Role = r.Role.SelectedIndex switch { 0 => "d", 2 => "c", _ => "r" },
                Ticked = r.Record.ListMe && r.Tick.IsChecked == true
            });
        }
        _engine.SaveSettings();
        await _engine.SyncAsync();
        _onJoined();
    }
}

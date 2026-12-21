using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using WuberHelper.Core;

namespace WuberHelper.Linux;

/// <summary>The main window: the same cards, choices and words as MainWindow in the Windows Helper.</summary>
public sealed class MainWindow : Window
{
    private const string WebsiteUrl = "https://wuber.io/helper/";
    private const string PickOne = "Pick one";

    private readonly IHelperEngine _engine;
    private readonly Action<bool> _pausedChanged;
    private readonly TextBlock _gameLabel = Ui.Text(string.Empty, "muted");
    private readonly Border _lamp = new() { BorderThickness = new Thickness(1), Padding = new Thickness(10, 4), VerticalAlignment = VerticalAlignment.Top };
    private readonly Grid _charsGrid = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto,Auto") };
    private readonly TextBlock _listSummary = Ui.Text(string.Empty);
    private readonly TextBlock _count = new() { FontSize = 26, FontWeight = FontWeight.Bold, Foreground = Ui.Brush("#F9C53E"), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _sentLabel = Ui.Text(string.Empty, "muted");
    private readonly Button _pauseButton;
    private readonly StackPanel _updateRow = new() { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 12), IsVisible = false };
    private readonly TextBlock _updateLabel = Ui.Text(string.Empty);
    private HelperRelease? _update;
    private Action? _dismissUpdate;

    public MainWindow(IHelperEngine engine, IStartupRegistry startup, Action<bool> pausedChanged)
    {
        _engine = engine;
        _pausedChanged = pausedChanged;
        Title = "Wuber Helper";
        Icon = Ui.Icon();
        SizeToContent = SizeToContent.WidthAndHeight;
        MaxHeight = 1000;

        _pauseButton = Ui.Button("Pause", click: () => _ = TogglePauseAsync());
        _updateLabel.Foreground = Ui.Brush("#F9C53E");
        _updateRow.Children.AddRange([
            _updateLabel,
            Ui.Button("Get it", gold: true, () => { if (_update is not null) App.OpenUrl(_update.Url); }),
            Ui.Button("Not now", click: () => { _dismissUpdate?.Invoke(); ShowUpdate(null, null); })
        ]);

        var title = Ui.Column(Ui.Text($"Wuber Helper {Program.Version}", "heading"), _gameLabel);
        title.VerticalAlignment = VerticalAlignment.Center;
        var brand = Ui.Row(new Image { Source = Ui.Image("logo-96.png"), Width = 56, Height = 56 }, title);
        brand.Spacing = 12;
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        _lamp[DockPanel.DockProperty] = Dock.Right;
        header.Children.AddRange([_lamp, brand]);

        var chars = Ui.Column(
            Ui.Eyebrow("Your characters"),
            new ScrollViewer { Content = _charsGrid, MaxHeight = 360 },
            Ui.Text("Only pick Clicker if you want to help other players' Warlocks summon. Your own crew doesn't need listing.", "dim", 640));
        chars.Spacing = 4;

        var badge = new Panel
        {
            Width = 96, Height = 96, Margin = new Thickness(18, 0, 0, 0),
            Children =
            {
                new Image { Source = Ui.Image("portal-256.png") },
                new Ellipse { Width = 66, Height = 66, Fill = Ui.Brush("#F20E0C1A"), Stroke = Ui.Brush("#B9F9C53E"), StrokeThickness = 1.5 },
                new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _count, Ui.Text("names", "muted") } }
            }
        };
        ((TextBlock)((StackPanel)badge.Children[2]).Children[1]).HorizontalAlignment = HorizontalAlignment.Center;
        var meter = new DockPanel();
        badge[DockPanel.DockProperty] = Dock.Right;
        meter.Children.AddRange([badge, Ui.Column(
            Ui.Eyebrow("The list on this PC"), _listSummary,
            Ui.Text("Restart the game once so it finds the Wuber list. After that, /reload is enough.", "dim"))]);

        var sent = Ui.Column(_sentLabel, Ui.Button("See exactly what was sent", click: ShowSendLog));
        sent.Spacing = 8;

        var startWithLogin = new CheckBox { Content = "Start when I log in", IsChecked = startup.IsEnabled() };
        startWithLogin.IsCheckedChanged += (_, _) =>
        {
            startup.SetEnabled(startWithLogin.IsChecked == true);
            _engine.Settings.StartWithWindows = startWithLogin.IsChecked == true;
            _engine.SaveSettings();
        };
        var startMinimized = new CheckBox { Content = "Start minimized", IsChecked = _engine.Settings.StartMinimized };
        ToolTip.SetTip(startMinimized, "Opens as a tray icon only, with no window: when you log in and when you open it.");
        startMinimized.IsCheckedChanged += (_, _) =>
        {
            _engine.Settings.StartMinimized = startMinimized.IsChecked == true;
            _engine.SaveSettings();
        };
        var buttons = Ui.Row(_pauseButton,
            Ui.Button("Take all my names off", click: () => _ = ForgetAsync()),
            Ui.Button("Open the website", gold: true, () => App.OpenUrl(WebsiteUrl)));
        buttons.VerticalAlignment = VerticalAlignment.Bottom;
        buttons[DockPanel.DockProperty] = Dock.Right;
        var bottom = new DockPanel { Children = { buttons, Ui.Column(startWithLogin, startMinimized) } };

        Content = new StackPanel
        {
            Margin = new Thickness(18),
            Children =
            {
                header, _updateRow,
                Ui.Card("#14141F", "#5C4B22", chars),
                Ui.Card("#0F0F19", "#F9C53E", meter),
                Ui.Card("#191926", "#2A2A3A", sent),
                bottom
            }
        };
        RefreshView();
    }

    /// <summary>Shows the "a new version is out" line, or hides it when there is nothing newer.</summary>
    internal void ShowUpdate(HelperRelease? release, Action? dismiss)
    {
        _update = release;
        _dismissUpdate = dismiss;
        _updateLabel.Text = release is null ? string.Empty : $"Wuber Helper {release.Latest} is out:";
        _updateRow.IsVisible = release is not null;
    }

    private async Task TogglePauseAsync()
    {
        _engine.SetPaused(!_engine.Settings.Paused);
        _pausedChanged(_engine.Settings.Paused);
        RefreshView();
        if (!_engine.Settings.Paused && _engine.Settings.HasPendingRemovals)
        {
            await _engine.SyncAsync();
            RefreshView();
        }
    }

    private async Task ForgetAsync()
    {
        if (!await Ui.Ask(this, "Take all your names off the Wuber list?", "Yes", "No")) return;
        await _engine.ForgetAsync();
        RefreshView();
    }

    // A side or role change is saved at once and goes out with the next normal sync; the table is redrawn after the click.
    private void SaveCharacterEdit()
    {
        _engine.SaveSettings();
        Dispatcher.UIThread.Post(RefreshView);
    }

    public void RefreshView()
    {
        bool paused = _engine.Settings.Paused;
        _lamp.Background = Ui.Brush(paused ? "#242230" : "#F9C53E");
        _lamp.BorderBrush = Ui.Brush(paused ? "#3B3B4F" : "#8A6A10");
        _lamp.Child = new TextBlock
        {
            Text = paused ? "○ PAUSED" : "● CONNECTED", FontFamily = (FontFamily)Application.Current!.Resources["Mono"]!,
            FontSize = 11, FontWeight = FontWeight.Bold, Foreground = Ui.Brush(paused ? "#A7A4BA" : "#17120A")
        };
        _pauseButton.Content = paused ? "Resume" : "Pause";

        // The saved files are read once per redraw, and before the game line: reading looks at the game folder again.
        IReadOnlyList<CharacterRecord> fileChars = CharacterMerge.Merge(_engine.ReadSnapshots());
        GameInstallInfo g = _engine.GameInfo;
        _gameLabel.Text = g.Found ? $"Game folder found. Wuber {g.WuberVersion ?? ""} found.".Replace("  ", " ") : "Game folder not found.";
        if (_engine.Settings.FillFromFiles(fileChars)) _engine.SaveSettings();

        var listMeMap = new Dictionary<(string Name, string Realm), bool>();
        foreach (CharacterRecord rec in fileChars)
        {
            var key = (rec.Name.ToLowerInvariant(), rec.RealmType);
            listMeMap[key] = listMeMap.TryGetValue(key, out bool prev) ? prev && rec.ListMe : rec.ListMe;
        }

        _charsGrid.Children.Clear();
        _charsGrid.RowDefinitions.Clear();
        AddRow(new[] { "CHARACTER", "REALM TYPE", "SIDE", "ROLE", "STATUS" }.Select(h => (Control)Ui.Text(h, "eyebrow head")).ToArray());

        // Characters in a saved file that setup did not list are shown unticked, and saved once the player picks or ticks something.
        List<CharacterChoice> shownChars = CharacterMerge.DistinctChoices(_engine.Settings.Characters);
        var savedNames = new HashSet<string>(_engine.Settings.Characters.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
        var newChars = new HashSet<CharacterChoice>();
        foreach (CharacterRecord rec in fileChars)
        {
            bool known = ListRules.IsValidRealmType(rec.RealmType);
            if (!known && rec.RealmType != AccountSnapshot.UnknownRealmType) continue;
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

        foreach (CharacterChoice c in shownChars)
        {
            bool listMe = CharacterMerge.TryListMe(listMeMap, c, out bool lm) ? lm : c.LastKnownListMe;
            bool realmPicked = ListRules.IsValidRealmType(c.Realm)
                && (c.RealmPicked || CharacterMerge.FileNamesRealm(listMeMap, c) || !CharacterMerge.FileHasName(listMeMap, c.Name));
            bool picked = realmPicked && ListRules.IsValidFaction(c.Faction);
            string status = HelperText.CharacterStatus(_engine.Settings, c, listMe, picked);
            void KeepIfNew()
            {
                if (newChars.Remove(c)) _engine.Settings.Characters.Add(c);
            }

            string shownName = CharacterName.Display(c.Name);
            var tick = new CheckBox { Content = shownName, IsEnabled = listMe && (picked || c.Ticked), IsChecked = listMe && c.Ticked };
            var realm = new ComboBox { ItemsSource = (realmPicked ? Array.Empty<string>() : [PickOne]).Concat(ListRules.RealmTypes).ToList() };
            realm.SelectedItem = realmPicked ? c.Realm : PickOne;
            bool sidePicked = ListRules.IsValidFaction(c.Faction);
            var side = new ComboBox { ItemsSource = (sidePicked ? Array.Empty<string>() : [PickOne]).Concat(["Horde", "Alliance"]).ToList() };
            side.SelectedItem = !sidePicked ? PickOne : c.Faction == "A" ? "Alliance" : "Horde";
            var role = new ComboBox { ItemsSource = new[] { "Driver", "Rider", "Clicker" }, SelectedIndex = c.Role switch { "d" => 0, "c" => 2, _ => 1 } };

            bool reverting = false;
            tick.IsCheckedChanged += async (_, _) =>
            {
                if (reverting) return;
                if (tick.IsChecked == true && c.Role == "c" && !await Ui.ConfirmClicker(this, shownName))
                {
                    reverting = true;
                    tick.IsChecked = false;
                    reverting = false;
                    return;
                }
                KeepIfNew();
                c.Ticked = tick.IsChecked == true;
                if (c.Ticked) _engine.Settings.PendingForget = false;
                c.PendingOff = !c.Ticked && (c.WasListed || c.SentUnconfirmed || c.PendingOff);
                _engine.SaveSettings();
                if (!_engine.Settings.Paused) await _engine.SyncAsync();
                RefreshView();
            };
            realm.SelectionChanged += (_, _) =>
            {
                if (realm.SelectedItem is not string rt || !ListRules.IsValidRealmType(rt) || (realmPicked && rt == c.Realm)) return;
                _engine.Settings.KeepEachCharacterOnce(); // before the change: afterwards a saved twin would be left behind
                KeepIfNew();
                c.ChangeRealm(rt);
                SaveCharacterEdit();
            };
            side.SelectionChanged += (_, _) =>
            {
                string? s = (side.SelectedItem as string) switch { "Horde" => "H", "Alliance" => "A", _ => null };
                if (s is null || (sidePicked && s == c.Faction)) return;
                _engine.Settings.KeepEachCharacterOnce();
                KeepIfNew();
                c.ChangeSide(s);
                SaveCharacterEdit();
            };
            int shownRole = role.SelectedIndex;
            role.SelectionChanged += async (_, _) =>
            {
                if (reverting || role.SelectedIndex < 0 || role.SelectedIndex == shownRole) return;
                if (role.SelectedIndex == 2 && tick.IsChecked == true && !await Ui.ConfirmClicker(this, shownName))
                {
                    reverting = true;
                    role.SelectedIndex = shownRole;
                    reverting = false;
                    return;
                }
                shownRole = role.SelectedIndex;
                _engine.Settings.KeepEachCharacterOnce();
                KeepIfNew();
                c.ChangeRole(shownRole switch { 0 => "d", 2 => "c", _ => "r" });
                SaveCharacterEdit();
            };

            Border tag = !listMe ? Ui.Tag(status, "#13131F", "#9E9BB2", "#2A2A3A")
                : status == "On the list" ? Ui.Tag(status, "#2D2610", "#F9C53E", "#4D4020")
                : Ui.Tag(status, "#1B1B2A", "#A7A4BA", "#2A2A3A");
            AddRow(tick, realm, side, role, tag);
        }

        (string summary, int totalNames) = HelperText.ListSummary(_engine.HeldLists, _engine.LastFetchedAt, _engine.Settings.Characters);
        _listSummary.Text = summary;
        _count.Text = totalNames > 999 ? $"{totalNames / 1000.0:0.0}k" : totalNames.ToString();

        string lastSent = HelperText.LastSent(_engine.ReadSendLog().LastOrDefault());
        _sentLabel.Text = !_engine.Settings.PendingForget ? lastSent
            : lastSent == "Nothing sent yet." ? "Take all my names off is waiting to send."
            : $"Take all my names off is waiting to send. {lastSent}";
    }

    private void AddRow(params Control[] cells)
    {
        int row = _charsGrid.RowDefinitions.Count;
        _charsGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (int c = 0; c < cells.Length; c++)
        {
            Grid.SetRow(cells[c], row);
            Grid.SetColumn(cells[c], c);
            cells[c].VerticalAlignment = VerticalAlignment.Center;
            _charsGrid.Children.Add(cells[c]);
        }
    }

    private void ShowSendLog()
    {
        IReadOnlyList<string> lines = _engine.ReadSendLog();
        new Window
        {
            Title = "See exactly what was sent", Icon = Ui.Icon(), Width = 640, Height = 360, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new TextBox
            {
                IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, CornerRadius = new CornerRadius(0),
                FontFamily = (FontFamily)Application.Current!.Resources["Mono"]!, Background = Ui.Brush("#0E0E18"),
                Text = lines.Count == 0 ? "Nothing sent yet." : string.Join(Environment.NewLine, lines)
            }
        }.ShowDialog(this);
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using WuberHelper.Core;

namespace WuberHelper;

public sealed partial class MainWindow : Window
{
    /// <summary>One character as the window shows it. Two equal lists of these need no redraw.</summary>
    internal sealed record RowState(string Name, string Realm, string Side, string Role, bool CanTick, bool Ticked, string Status);

    private readonly IHelperEngine _engine;
    private readonly Action _pausedChanged;
    private readonly TextBlock _gameLabel = Look.Label(colour: Look.Muted);
    private readonly TextBlock _state = Look.Eyebrow("");
    private readonly TextBlock _portalCount = Look.Label(size: 20);
    private readonly TextBlock _listSummary = Look.Label();
    private readonly TextBlock _sent = Look.Label(colour: Look.Muted);
    private readonly Grid _table = Look.Table(5);
    private readonly TextBlock _updateText = Look.Label(colour: Look.Gold);
    private readonly StackPanel _updateRow;
    private readonly TextBlock _removalText = Look.Label(colour: Look.Gold);
    private readonly StackPanel _removalRow;
    private CharacterChoice? _removalAsked;
    private HelperRelease? _update;
    private Action? _dismissUpdate;

    internal List<RowState> Shown { get; private set; } = [];
    internal Dictionary<string, (CheckBox Tick, ComboBox Realm, ComboBox Side, ComboBox Role)> Boxes { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal Button Pause { get; } = Look.Button("Pause");
    internal Button Forget { get; } = Look.Button("Take all my names off");
    internal Func<string, Task<bool>> ConfirmClicker { get; init; }
    internal Func<Task<bool>> ConfirmForget { get; init; }

    public MainWindow(IHelperEngine engine, IStartupRegistry startup, Action<string> openUrl, Action pausedChanged)
    {
        _engine = engine;
        _pausedChanged = pausedChanged;
        ConfirmClicker = name => Look.AskClickerAsync(this, name);
        ConfirmForget = () => Look.AskAsync(this, "Take all your names off the Wuber list?", "Take them off");

        Button getUpdate = Look.Button("Get it", gold: true), dismiss = Look.Button("Not now");
        getUpdate.Click += (_, _) => { if (_update is not null) openUrl(_update.Url); };
        dismiss.Click += (_, _) => { _dismissUpdate?.Invoke(); ShowUpdate(null, null); };
        _updateRow = Look.Row(_updateText, getUpdate, dismiss);
        _updateRow.IsVisible = false;

        Button keep = Look.Button("Keep it listed", gold: true), remove = Look.Button("Remove it");
        keep.Click += async (_, _) => await AnswerRemovalAsync(c => { c.KeepListed(); _engine.Settings.PendingForget = false; });
        remove.Click += async (_, _) => await AnswerRemovalAsync(c => c.RemoveFromList());
        _removalRow = Look.Row(_removalText, keep, remove);

        Pause.Click += async (_, _) =>
        {
            _engine.SetPaused(!_engine.Settings.Paused);
            _pausedChanged();
            RefreshView();
            if (_engine.Settings.HasPendingRemovals) await SyncAndRefreshAsync();
        };
        Forget.Click += async (_, _) =>
        {
            if (!await ConfirmForget()) return;
            await _engine.ForgetAsync();
            RefreshView();
        };
        Button website = Look.Button("Open the website", gold: true), seeSent = Look.Button("See exactly what was sent");
        website.Click += (_, _) => openUrl("https://wuber.io/helper/");
        seeSent.Click += (_, _) => ShowSendLog();

        var atLogin = new CheckBox { Content = "Start at login", IsChecked = startup.IsEnabled() };
        if (startup is LoginItem { CanEnable: false })
        {
            atLogin.IsEnabled = false;
            atLogin.Content = "Start at login (move the app to Applications first)";
        }
        atLogin.IsCheckedChanged += (_, _) => startup.SetEnabled(atLogin.IsChecked == true);
        var hidden = new CheckBox { Content = "Start in the menu bar only", IsChecked = _engine.Settings.StartMinimized };
        hidden.IsCheckedChanged += (_, _) => { _engine.Settings.StartMinimized = hidden.IsChecked == true; _engine.SaveSettings(); };

        Grid header = Look.Table(2);
        StackPanel brand = Look.Row(Look.Picture("logo-96.png", 56), Look.Column(2, Look.Heading($"Wuber Helper {Program.GetDisplayVersion()}"), _gameLabel));
        Look.AddRow(header, brand, _state);

        _portalCount.HorizontalAlignment = HorizontalAlignment.Center;
        _portalCount.FontWeight = Avalonia.Media.FontWeight.Bold;
        var portal = new Panel { Children = { Look.Picture("portal-256.png", 112), new Border { Width = 58, Height = 58, CornerRadius = new CornerRadius(29), Background = Look.Night, Child = _portalCount } } };
        Grid meter = Look.Table(2);
        Look.AddRow(meter, Look.Column(6, Look.Eyebrow("THE LIST ON THIS MAC"), _listSummary,
            Look.Label("Restart the game once so it finds the Wuber list. After that, /reload is enough.", Look.Dim, 12)), portal);

        TextBlock clickerNote = Look.Label("Only pick Clicker if you want to help other players' Warlocks summon. Your own crew doesn't need listing.", Look.Dim, 12);
        clickerNote.MaxWidth = 700;
        Grid bottom = Look.Table(2);
        Look.AddRow(bottom, Look.Column(0, atLogin, hidden), Look.Row(Pause, Forget, website));

        Look.SetUp(this, Look.Column(12, header, _updateRow, _removalRow,
            Look.Card(Look.Column(10, Look.Eyebrow("YOUR CHARACTERS"), new ScrollViewer { Content = _table, MaxHeight = 300 }, clickerNote), Look.PanelBg, Look.Brass),
            Look.Card(meter, Look.MeterBg, Look.Gold),
            Look.Card(Look.Column(8, _sent, seeSent), Look.Panel2Bg, Look.Iron),
            bottom));
        RefreshView();
    }

    internal void ShowUpdate(HelperRelease? release, Action? dismiss)
    {
        _update = release;
        _dismissUpdate = dismiss;
        _updateText.Text = $"Wuber Helper {release?.Latest} is out:";
        _updateRow.IsVisible = release is not null;
    }

    private async Task AnswerRemovalAsync(Action<CharacterChoice> answer)
    {
        if (_removalAsked is null) return;
        answer(_removalAsked);
        _engine.SaveSettings();
        await SyncAndRefreshAsync();
    }

    private async Task SyncAndRefreshAsync()
    {
        RefreshView();
        if (_engine.Settings.Paused) return;
        await _engine.SyncAsync();
        RefreshView();
    }

    public void RefreshView()
    {
        HelperSettings settings = _engine.Settings;
        _state.Text = settings.Paused ? "PAUSED" : "ON";
        _state.Foreground = settings.Paused ? Look.Muted : Look.Gold;
        Pause.Content = settings.Paused ? "Resume" : "Pause";

        IReadOnlyList<CharacterRecord> fileChars = CharacterMerge.Merge(_engine.ReadSnapshots()); // before the game line: it looks at the folder again
        GameInstallInfo g = _engine.GameInfo;
        _gameLabel.Text = g.Found ? $"Game folder found. Wuber {g.WuberVersion} found." : "Game folder not found.";
        if (settings.FillFromFiles(fileChars)) _engine.SaveSettings();

        RefreshCharacters(fileChars);
        RefreshLists();

        string last = FormatLastSent(_engine.ReadLastSent());
        _sent.Text = !settings.PendingForget ? last
            : last == "Nothing sent yet." ? "Take all my names off is waiting to send."
            : $"Take all my names off is waiting to send. {last}";
    }

    private void RefreshCharacters(IReadOnlyList<CharacterRecord> fileChars)
    {
        var listMeMap = new Dictionary<(string Name, string Realm), bool>();
        foreach (CharacterRecord rec in fileChars)
        {
            var key = (rec.Name.ToLowerInvariant(), rec.RealmType);
            listMeMap[key] = rec.ListMe && listMeMap.GetValueOrDefault(key, true);
        }

        List<CharacterChoice> choices = CharacterMerge.DistinctChoices(_engine.Settings.Characters);
        _removalAsked = choices.FirstOrDefault(c => c.RemovalAsked);
        _removalText.Text = $"Someone asked to remove {CharacterName.Display(_removalAsked?.Name ?? "")} from the list";
        _removalRow.IsVisible = _removalAsked is not null;

        // Characters the game saved after setup: shown unticked, and saved once the player picks or ticks something.
        var known = new HashSet<string>(_engine.Settings.Characters.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
        foreach (CharacterRecord rec in fileChars)
        {
            bool realmKnown = ListRules.IsValidRealmType(rec.RealmType);
            if ((!realmKnown && rec.RealmType != AccountSnapshot.UnknownRealmType) || !known.Add(rec.Name)) continue;
            choices.Add(new CharacterChoice
            {
                Name = rec.Name,
                Realm = realmKnown ? rec.RealmType : string.Empty,
                Faction = rec.Faction ?? string.Empty,
                Role = rec.WasDriver && !rec.IsCrew ? "d" : "r",
                LastKnownListMe = rec.ListMe
            });
        }

        List<(CharacterChoice Choice, RowState State)> rows = choices.Select(c =>
        {
            bool listMe = CharacterMerge.TryListMe(listMeMap, c, out bool lm) ? lm : c.LastKnownListMe;
            // The player's pick counts, or the realm type the file names, or the saved one when the file has no word on the character.
            bool realmPicked = ListRules.IsValidRealmType(c.Realm)
                && (c.RealmPicked || CharacterMerge.FileNamesRealm(listMeMap, c) || !CharacterMerge.FileHasName(listMeMap, c.Name));
            bool picked = realmPicked && ListRules.IsValidFaction(c.Faction);
            return (c, new RowState(c.Name, realmPicked ? c.Realm : "", c.Faction, c.Role, listMe && (picked || c.Ticked), listMe && c.Ticked, GetCharacterStatus(c, listMe, picked)));
        }).ToList();

        List<RowState> states = rows.Select(r => r.State).ToList();
        // Redrawing would close a list of choices the player has open.
        if (_table.Children.Count > 0 && states.SequenceEqual(Shown)) return;
        Shown = states;
        _table.Children.Clear();
        _table.RowDefinitions.Clear();
        Boxes.Clear();
        Look.AddRow(_table, new[] { "CHARACTER", "REALM TYPE", "SIDE", "ROLE", "STATUS" }.Select(h => (Control)Look.Eyebrow(h, Look.Dim)).ToArray());
        foreach ((CharacterChoice c, RowState s) in rows) AddCharacter(c, s);
    }

    private void Redraw()
    {
        _table.Children.Clear();
        RefreshView();
    }

    private void AddCharacter(CharacterChoice c, RowState s)
    {
        string shown = CharacterName.Display(c.Name);
        var tick = new CheckBox { Content = shown, IsEnabled = s.CanTick, IsChecked = s.Ticked };
        string[] realms = s.Realm == "" ? [FirstRunWindow.PickOne, .. ListRules.RealmTypes] : [.. ListRules.RealmTypes];
        string[] sides = ListRules.IsValidFaction(s.Side) ? ["Horde", "Alliance"] : [FirstRunWindow.PickOne, "Horde", "Alliance"];
        ComboBox realm = Look.Picker("Realm type", shown, realms, s.Realm == "" ? 0 : Array.IndexOf(realms, s.Realm));
        ComboBox side = Look.Picker("Side", shown, sides, s.Side == "A" ? 1 : 0);
        ComboBox role = Look.Picker("Role", shown, ["Driver", "Rider", "Clicker"], s.Role switch { "d" => 0, "c" => 2, _ => 1 });
        TextBlock status = Look.Eyebrow(s.Status, s.Status == "On the list" ? Look.Gold : Look.Muted);

        tick.IsCheckedChanged += async (_, _) =>
        {
            bool on = tick.IsChecked == true;
            if (on && c.Role == "c" && !await ConfirmClicker(shown)) { Redraw(); return; }
            Keep(c);
            c.Ticked = on;
            if (on) { _engine.Settings.PendingForget = false; c.PendingOwnerOff = false; }
            else { c.RemovalAsked = false; c.PendingRelist = false; }
            c.PendingOff = !on && (c.WasListed || c.SentUnconfirmed || c.PendingOff);
            _engine.SaveSettings();
            await SyncAndRefreshAsync();
        };
        // These three go out with the next normal sync, as on Windows.
        realm.SelectionChanged += (_, _) =>
        {
            if (realm.SelectedItem is string r && ListRules.IsValidRealmType(r) && r != s.Realm) Edit(c, () => c.ChangeRealm(r));
        };
        side.SelectionChanged += (_, _) =>
        {
            string? f = side.SelectedItem switch { "Horde" => "H", "Alliance" => "A", _ => null };
            if (f is not null && f != s.Side) Edit(c, () => c.ChangeSide(f));
        };
        role.SelectionChanged += async (_, _) =>
        {
            string picked = role.SelectedIndex switch { 0 => "d", 2 => "c", _ => "r" };
            if (picked == c.Role) return;
            if (picked == "c" && c.Ticked && !await ConfirmClicker(shown)) { Redraw(); return; }
            Edit(c, () => c.ChangeRole(picked));
        };
        Look.AddRow(_table, tick, realm, side, role, status);
        Boxes[c.Name] = (tick, realm, side, role);
    }

    private void Keep(CharacterChoice c)
    {
        if (!_engine.Settings.Characters.Contains(c)) _engine.Settings.Characters.Add(c);
    }

    private void Edit(CharacterChoice c, Action change)
    {
        _engine.Settings.KeepEachCharacterOnce(); // before the change: afterwards a saved twin would be left behind
        Keep(c);
        change();
        _engine.SaveSettings();
        // After the click has finished: the redraw takes away the box it came from.
        Avalonia.Threading.Dispatcher.UIThread.Post(RefreshView);
    }

    private void RefreshLists()
    {
        int total = 0;
        var lines = new List<string>();
        if (_engine.HeldLists.Count == 0 && _engine.LastFetchedAt is null) lines.Add("List not fetched yet.");
        else
        {
            foreach ((string realm, string faction) in _engine.HeldLists.Keys
                .Concat(_engine.Settings.Characters.Where(c => ListRules.IsValidRealmType(c.Realm) && ListRules.IsValidFaction(c.Faction)).Select(c => (c.Realm, c.Faction)))
                .Distinct().Order())
            {
                IReadOnlyList<ListEntry> names = _engine.HeldLists.TryGetValue((realm, faction), out RealmList? l) ? l.Names : [];
                total += names.Count;
                string Count(string role, string word) { int n = names.Count(e => e.Role == role); return $"{n} {word}{(n == 1 ? "" : "s")}"; }
                lines.Add($"{realm} {(faction == "A" ? "Alliance" : "Horde")}: {Count("d", "driver")}, {Count("r", "rider")}, {Count("c", "clicker")}");
            }
        }
        string fetched = _engine.LastFetchedAt is DateTimeOffset at ? $"Fetched {at.LocalDateTime:HH:mm}. " : "";
        lines.Add($"{fetched}The game loads it at your next login or /reload.");
        _listSummary.Text = string.Join("\n", lines);
        _portalCount.Text = total.ToString();
    }

    private void ShowSendLog()
    {
        var dlg = new Window();
        Look.SetUp(dlg, new TextBox { Text = FormatSendLogLines(_engine.ReadSendLog()), IsReadOnly = true, AcceptsReturn = true, FontFamily = Look.Mono, FontSize = 12, Width = 640, Height = 320 });
        dlg.Title = "See exactly what was sent";
        dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        dlg.ShowDialog(this);
    }
}

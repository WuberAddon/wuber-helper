using Avalonia.Controls;
using Avalonia.Platform.Storage;
using WuberHelper.Core;

namespace WuberHelper;

/// <summary>Setup: nothing is sent, and no character is saved, before "Join the Wuber list" is pressed.</summary>
public sealed partial class FirstRunWindow : Window
{
    internal const string RealmNotListedYet = "Not listed yet on this realm type";
    internal const string PickOne = "Pick one";

    internal sealed record CharRow(CharacterRecord Record, CheckBox Tick, ComboBox? Realm, ComboBox Side, ComboBox Role);

    private readonly IHelperEngine _engine;
    private readonly Action _onJoined;
    private readonly TextBlock _gameLabel = Look.Label(colour: Look.Muted);
    private readonly Button _browse = Look.Button("Show me your World of Warcraft folder");
    private readonly Grid _table = Look.Table(4);
    internal List<CharRow> Rows { get; } = [];
    internal TextBlock PickNote { get; } = Look.Label(colour: Look.Gold);
    internal Button Join { get; } = Look.Button("Join the Wuber list", gold: true);
    internal Func<string, Task<bool>> ConfirmClicker { get; init; }

    public FirstRunWindow(IHelperEngine engine, Action onJoined)
    {
        _engine = engine;
        _onJoined = onJoined;
        ConfirmClicker = name => Look.AskClickerAsync(this, name);
        _browse.Click += async (_, _) => await PickFolderAsync();
        Join.Click += async (_, _) => await JoinAsync();
        PickNote.IsVisible = false;
        PickNote.MaxWidth = 640;

        Grid hero = Look.Table(2);
        Look.AddRow(hero, Look.Column(6, Look.Eyebrow("FIRST-RUN SETUP"), Look.Heading("Join the Wuber list"), _gameLabel, _browse), Look.Picture("portal-256.png", 96));
        TextBlock clickerNote = Look.Label("Only pick Clicker if you want to help other players' Warlocks summon. Your own crew doesn't need listing.", Look.Dim, 12);
        clickerNote.MaxWidth = 640;
        Look.SetUp(this, Look.Column(12,
            Look.Card(hero, Look.MeterBg, Look.Brass),
            Look.Card(Look.Column(10, new ScrollViewer { Content = _table, MaxHeight = 360 }, clickerNote, PickNote), Look.PanelBg, Look.Brass),
            Look.Label("Listed riders are found first when a driver opens.", Look.Muted),
            Join));
        Populate();
        // A new player opens this before the game has saved anything: look again when they come back.
        Activated += (_, _) => { if (Rows.Count == 0) Populate(); };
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
        _table.Children.Clear();
        _table.RowDefinitions.Clear();
        Rows.Clear();
        IReadOnlyList<AccountSnapshot> snapshots = _engine.ReadSnapshots(); // first: it looks at the game folder again
        GameInstallInfo g = _engine.GameInfo;
        _gameLabel.Text = g.Found ? GameFoundText(g, snapshots.Count) : "Game folder not found.";
        _browse.IsVisible = !g.Found;

        Look.AddRow(_table, Look.Eyebrow("CHARACTER", Look.Dim), Look.Eyebrow("REALM TYPE", Look.Dim), Look.Eyebrow("HORDE OR ALLIANCE?", Look.Dim), Look.Eyebrow("DRIVER, RIDER OR CLICKER?", Look.Dim));
        foreach (CharacterRecord ch in CharacterMerge.Merge(snapshots)) AddCharacter(ch);
        if (g.Found && Rows.Count == 0)
            Look.AddRow(_table, Look.Label("No characters yet. Log in once with Wuber on, log out, then come back here.", Look.Muted));
        Join.IsEnabled = Rows.Count > 0;
    }

    private void AddCharacter(CharacterRecord ch)
    {
        bool unknownRealm = ch.RealmType == AccountSnapshot.UnknownRealmType;
        // A realm type newer than this Helper: shown, but it cannot be listed.
        bool unsupported = !unknownRealm && !ListRules.IsValidRealmType(ch.RealmType);
        string shown = CharacterName.Display(ch.Name);
        var tick = new CheckBox
        {
            Content = ch.ListMe ? shown : $"{shown} (\"List me\" is off in Wuber)",
            IsEnabled = ch.ListMe && !unsupported,
            IsChecked = ch.ListMe && !unsupported && ch.WasDriver && !ch.IsCrew
        };
        string[] realms = unknownRealm ? [PickOne, .. ListRules.RealmTypes] : [.. ListRules.RealmTypes];
        ComboBox? realm = unsupported ? null : Look.Picker("Realm type", shown, realms, unknownRealm ? 0 : Array.IndexOf(realms, ch.RealmType));
        ComboBox side = Look.Picker("Side", shown, [PickOne, "Horde", "Alliance"], ch.Faction switch { "H" => 1, "A" => 2, _ => 0 });
        ComboBox role = Look.Picker("Role", shown, ["Driver", "Rider", "Clicker"], ch.WasDriver ? 0 : 1);
        side.IsEnabled = role.IsEnabled = !unsupported;
        if (realm is not null) realm.SelectionChanged += (_, _) => PickNote.IsVisible = false;
        side.SelectionChanged += (_, _) => PickNote.IsVisible = false;

        int roleBefore = role.SelectedIndex;
        tick.IsCheckedChanged += async (_, _) =>
        {
            if (tick.IsChecked == true && role.SelectedIndex == 2 && !await ConfirmClicker(shown)) tick.IsChecked = false;
        };
        role.SelectionChanged += async (_, _) =>
        {
            int picked = role.SelectedIndex;
            if (picked == roleBefore) return;
            if (picked == 2 && tick.IsChecked == true && !await ConfirmClicker(shown)) { role.SelectedIndex = roleBefore; return; }
            roleBefore = picked;
        };
        Look.AddRow(_table, tick, realm ?? (Control)Look.Label(RealmNotListedYet, Look.Muted), side, role);
        Rows.Add(new CharRow(ch, tick, realm, side, role));
    }

    private static string? PickedRealm(CharRow r) => r.Realm?.SelectedItem is string s && ListRules.IsValidRealmType(s) ? s : null;
    private static string? PickedSide(CharRow r) => r.Side.SelectedIndex switch { 1 => "H", 2 => "A", _ => null };

    internal async Task JoinAsync()
    {
        List<string> missing = Rows.Where(r => r.Record.ListMe && r.Tick.IsChecked == true && (PickedRealm(r) is null || PickedSide(r) is null))
            .Select(r => CharacterName.Display(r.Record.Name)).ToList();
        if (missing.Count > 0)
        {
            PickNote.Text = $"Pick the realm type and Horde or Alliance for {string.Join(", ", missing)}, then press Join again.";
            PickNote.IsVisible = true;
            return;
        }
        Join.IsEnabled = false;
        _engine.Settings.Characters.Clear();
        foreach (CharRow r in Rows)
        {
            if (r.Realm is null) continue;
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

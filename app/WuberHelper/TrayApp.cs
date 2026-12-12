using System.Diagnostics;
using System.Reflection;
using Microsoft.Win32;
using WuberHelper.Core;

namespace WuberHelper;

public interface IHelperEngine
{
    HelperSettings Settings { get; }
    GameInstallInfo GameInfo { get; }
    IReadOnlyDictionary<(string Realm, string Faction), RealmList> HeldLists { get; }
    DateTimeOffset? LastFetchedAt { get; }
    IReadOnlyList<string> ReadSendLog();
    void SetPaused(bool paused);
    Task<bool> SyncAsync(CancellationToken ct = default);
    Task<bool> RefreshAsync(CancellationToken ct = default);
    Task<ApiResponse> ForgetAsync(CancellationToken ct = default);
    void UpdateGameFolder(string? folder);
    IReadOnlyList<AccountSnapshot> ReadSnapshots();
    void SaveSettings();
}

public interface IStartupRegistry
{
    bool IsEnabled();
    void SetEnabled(bool enabled);
}

public sealed class HkcuStartupRegistry : IStartupRegistry
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "WuberHelper";

    public bool IsEnabled()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
        return key?.GetValue(ValueName) is string s && !string.IsNullOrWhiteSpace(s);
    }

    public void SetEnabled(bool enabled)
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key is null) return;
        if (enabled && Environment.ProcessPath is string exe) key.SetValue(ValueName, $"\"{exe}\"");
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}

internal sealed class CoreEngineAdapter : IHelperEngine, IDisposable
{
    private readonly SendLog _sendLog = new();
    private ListClient _client;
    private Engine _engine;
    private SavedFileWatcher? _watcher;

    public HelperSettings Settings { get; }
    public GameInstallInfo GameInfo { get; private set; }
    public IReadOnlyDictionary<(string Realm, string Faction), RealmList> HeldLists => _engine.HeldLists;
    public DateTimeOffset? LastFetchedAt => _engine.LastFetchedAt;

    public CoreEngineAdapter(HelperSettings settings, ServiceEndpoints endpoints)
    {
        Settings = settings;
        _client = new ListClient(new HttpClient(), endpoints, Program.GetDisplayVersion());
        _engine = new Engine(Settings, _client, _sendLog, HelperSettings.DefaultPath);
        GameInfo = GameFolders.Find(Settings.GameFolder);
        if (GameInfo.Found && GameInfo.ClientFolder is not null) _engine.LoadCachedLists(GameInfo.ClientFolder);
        if (Settings.Characters.Count > 0) AttachWatcher();
    }

    internal CoreEngineAdapter(HelperSettings settings, ListClient client, Engine engine, GameInstallInfo gameInfo)
    {
        Settings = settings;
        _client = client;
        _engine = engine;
        GameInfo = gameInfo;
    }

    public UpdateNotice CreateUpdateNotice() => new(_client, Settings, SaveSettings);

    public void AttachWatcher()
    {
        _watcher?.Dispose();
        _watcher = GameInfo.Found && GameInfo.SavedFiles.Count > 0 ? new SavedFileWatcher(GameInfo.SavedFiles) : null;
        if (_watcher is not null && GameInfo.ClientFolder is not null)
            _engine.AttachWatcher(_watcher, ReadSnapshots, GameInfo.ClientFolder, GameInfo.InterfaceVersion);
    }

    public IReadOnlyList<string> ReadSendLog() => _sendLog.ReadLines();
    public void SaveSettings() => Settings.Save();

    public void SetPaused(bool paused)
    {
        Settings.Paused = paused;
        Settings.Save();
    }

    public void UpdateGameFolder(string? folder)
    {
        Settings.GameFolder = folder;
        GameInfo = GameFolders.Find(folder);
        Settings.Save();
        if (GameInfo.Found && GameInfo.ClientFolder is not null) _engine.LoadCachedLists(GameInfo.ClientFolder);
        if (Settings.Characters.Count > 0) AttachWatcher();
    }

    public IReadOnlyList<AccountSnapshot> ReadSnapshots() =>
        GameInfo.SavedFiles.Select(p => SavedFileReader.ReadFile(p)).Where(r => r.Success && r.Snapshot is not null).Select(r => r.Snapshot!).ToList();

    public async Task<bool> SyncAsync(CancellationToken ct = default)
    {
        if (!GameInfo.Found || GameInfo.ClientFolder is null)
        {
            if (Settings.HasPendingRemovals)
                return await _engine.SyncAsync([], null, null, ct);
            return false;
        }
        return await _engine.SyncAsync(ReadSnapshots(), GameInfo.ClientFolder, GameInfo.InterfaceVersion, ct);
    }

    public async Task<bool> RefreshAsync(CancellationToken ct = default)
    {
        if (!GameInfo.Found || GameInfo.ClientFolder is null) return false;
        return await _engine.RefreshAsync(GameInfo.ClientFolder, GameInfo.InterfaceVersion, ct);
    }

    public Task<ApiResponse> ForgetAsync(CancellationToken ct = default) => _engine.ForgetAsync(ct);

    public void Dispose() { _watcher?.Dispose(); _client.Dispose(); }
}

internal sealed class TrayApp : ApplicationContext
{
    private readonly CoreEngineAdapter _engine;
    private readonly IStartupRegistry _startup = StartupRegistration.Create();
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _pauseItem;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly PollSchedule _schedule = new(DateTimeOffset.UtcNow);
    private bool _polling;
    private readonly UpdateNotice _updates;
    private bool _checkingUpdate;
    private string? _balloonUrl;
    private DateTimeOffset _viewRefreshedAt;
    private Form? _activeForm;

    public TrayApp()
    {
        HelperSettings settings = HelperSettings.Load();
        ServiceEndpoints endpoints = Task.Run(() => HelperSettings.FetchEndpointsAsync()).GetAwaiter().GetResult();
        _engine = new CoreEngineAdapter(settings, endpoints);
        _updates = _engine.CreateUpdateNotice();

        _pauseItem = new ToolStripMenuItem(settings.Paused ? "Resume" : "Pause", null, (_, _) => TogglePause());
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open", null, (_, _) => ShowWindow());
        menu.Items.Add(_pauseItem);
        menu.Items.Add("Quit", null, (_, _) => Quit());

        using Stream? icoStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("WuberHelper.Resources.wuber.ico");
        _tray = new NotifyIcon { Icon = icoStream is not null ? new Icon(icoStream) : SystemIcons.Application, Text = $"Wuber Helper {Program.GetDisplayVersion()}", ContextMenuStrip = menu, Visible = true };
        _tray.DoubleClick += (_, _) => ShowWindow();
        _tray.BalloonTipClicked += (_, _) => { if (_balloonUrl is not null) OpenUrl(_balloonUrl); };

        _timer = new System.Windows.Forms.Timer { Interval = 1000 };
        _timer.Tick += async (_, _) =>
        {
            _ = CheckForUpdateAsync();
            await PollAsync();
        };
        _timer.Start();
        if (ShouldShowWindowAtStart(_engine.Settings)) ShowWindow();
        if (ShouldRunPeriodicSync(_engine.Settings))
        {
            _ = RefreshAndUpdateAsync();
        }
    }

    /// <summary>With "Start minimized" on, only the tray icon appears; its Open item and a double-click show the window.</summary>
    internal static bool ShouldShowWindowAtStart(HelperSettings settings) => !settings.StartMinimized;

    internal static bool ShouldRunPeriodicSync(HelperSettings settings) =>
        !settings.Paused && (settings.Characters.Count > 0 || settings.HasPendingRemovals);

    private async Task PollAsync()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            PollAction action = _schedule.Next(DateTimeOffset.UtcNow, _engine.Settings, GameProcess.IsRunning);
            if (action == PollAction.None) return;
            if (action == PollAction.SyncRemovals) await _engine.SyncAsync();
            else _schedule.Report(DateTimeOffset.UtcNow, await _engine.RefreshAsync());
            // Redrawing the window more than once a minute would get in the way of someone using it.
            if (action == PollAction.SyncRemovals || DateTimeOffset.UtcNow - _viewRefreshedAt >= TimeSpan.FromMinutes(1))
            {
                _viewRefreshedAt = DateTimeOffset.UtcNow;
                (_activeForm as MainWindow)?.RefreshView();
            }
        }
        finally { _polling = false; }
    }

    private async Task CheckForUpdateAsync()
    {
        if (_checkingUpdate) return;
        _checkingUpdate = true;
        try
        {
            if (!await _updates.CheckIfDueAsync(DateTimeOffset.UtcNow)) return;
            ShowUpdateInWindow();
            if (_updates.TakeTrayNotice() is { } release)
            {
                _balloonUrl = release.Url;
                _tray.ShowBalloonTip(10000, "Wuber Helper", $"Wuber Helper {release.Latest} is out: click to get it.", ToolTipIcon.Info);
            }
        }
        finally { _checkingUpdate = false; }
    }

    private void ShowUpdateInWindow() => (_activeForm as MainWindow)?.ShowUpdate(_updates.Visible, _updates.Dismiss);

    private static void OpenUrl(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    private async Task RefreshAndUpdateAsync()
    {
        if (!_engine.Settings.Paused && _engine.Settings.HasPendingRemovals)
            await _engine.SyncAsync();
        else
            await _engine.RefreshAsync();
        (_activeForm as MainWindow)?.RefreshView();
    }

    private async void TogglePause()
    {
        _engine.SetPaused(!_engine.Settings.Paused);
        _pauseItem.Text = _engine.Settings.Paused ? "Resume" : "Pause";
        (_activeForm as MainWindow)?.RefreshView();
        if (!_engine.Settings.Paused && _engine.Settings.HasPendingRemovals)
        {
            await _engine.SyncAsync();
            (_activeForm as MainWindow)?.RefreshView();
        }
    }

    private void ShowWindow()
    {
        if (_activeForm is null || _activeForm.IsDisposed)
        {
            if (_engine.Settings.Characters.Count == 0)
                _activeForm = new FirstRunWindow(_engine, OnJoined);
            else
                _activeForm = new MainWindow(_engine, _startup, openUrl: OpenUrl);
            ShowUpdateInWindow();
        }
        (_activeForm as MainWindow)?.RefreshView();
        _activeForm.Show();
        _activeForm.Activate();
    }

    private void OnJoined()
    {
        _engine.AttachWatcher();
        if (_activeForm is not null) { _activeForm.Close(); _activeForm.Dispose(); _activeForm = null; }
        ShowWindow();
    }

    private void Quit()
    {
        _timer.Stop();
        _tray.Visible = false;
        if (_activeForm is MainWindow mw) mw.AllowClose = true;
        _activeForm?.Close();
        _engine.Dispose();
        ExitThread();
    }
}

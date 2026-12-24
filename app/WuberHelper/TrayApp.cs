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
    /// <summary>The list service has no list for this realm type and side yet.</summary>
    bool IsListNotOpen(string realm, string faction) => false;
    IReadOnlyList<string> ReadSendLog();
    /// <summary>The newest entry of the send log; the window shows it on every redraw.</summary>
    string? ReadLastSent() => ReadSendLog().LastOrDefault();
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
    private readonly SendLog _sendLog;
    private readonly string? _settingsPath;
    private readonly Func<string?, GameInstallInfo> _findGame;
    private ListClient _client;
    private Engine _engine;
    private SavedFileWatcher? _watcher;
    private readonly object _lookGate = new();
    private readonly SavedFileCache _savedFiles = new();

    public HelperSettings Settings { get; }
    public GameInstallInfo GameInfo { get; private set; }
    public IReadOnlyDictionary<(string Realm, string Faction), RealmList> HeldLists => _engine.HeldLists;
    public DateTimeOffset? LastFetchedAt => _engine.LastFetchedAt;
    public bool IsListNotOpen(string realm, string faction) => _engine.IsListNotOpen(realm, faction);

    public CoreEngineAdapter(HelperSettings settings, ServiceEndpoints endpoints)
    {
        Settings = settings;
        _sendLog = new SendLog();
        _findGame = folder => GameFolders.Find(folder);
        _client = new ListClient(HelperSettings.CreateHttpHandler(), endpoints, Program.GetDisplayVersion());
        _engine = new Engine(Settings, _client, _sendLog, HelperSettings.DefaultPath);
        GameInfo = GameFolders.Find(Settings.GameFolder);
        if (GameInfo.Found && GameInfo.ClientFolder is not null) _engine.LoadCachedLists(GameInfo.ClientFolder);
        if (Settings.Characters.Count > 0) AttachWatcher();
    }

    // For tests: the settings file, the send log and the game search can be pointed away from this PC's own.
    internal CoreEngineAdapter(HelperSettings settings, ListClient client, Engine engine, GameInstallInfo gameInfo,
        string? settingsPath = null, Func<string?, GameInstallInfo>? findGame = null, SendLog? sendLog = null)
    {
        Settings = settings;
        _settingsPath = settingsPath;
        _findGame = findGame ?? (folder => GameFolders.Find(folder));
        _sendLog = sendLog ?? new SendLog();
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
    public string? ReadLastSent() => _sendLog.ReadLastLine();
    public void SaveSettings() => Settings.Save(_settingsPath);

    public void SetPaused(bool paused)
    {
        Settings.Paused = paused;
        Settings.Save(_settingsPath);
    }

    public void UpdateGameFolder(string? folder)
    {
        Settings.GameFolder = folder;
        GameInfo = _findGame(folder);
        Settings.Save(_settingsPath);
        if (GameInfo.Found && GameInfo.ClientFolder is not null) _engine.LoadCachedLists(GameInfo.ClientFolder);
        if (Settings.Characters.Count > 0) AttachWatcher();
    }

    public IReadOnlyList<AccountSnapshot> ReadSnapshots()
    {
        LookAtGameFolderAgain();
        IReadOnlyList<string> files = GameInfo.SavedFiles;
        _savedFiles.KeepOnly(files);
        // Unchanged files are not parsed again: the window and the sends ask for them often, and they can be large.
        return files.Select(_savedFiles.Read).Where(r => r.Success && r.Snapshot is not null).Select(r => r.Snapshot!).ToList();
    }

    /// <summary>
    /// The Helper starts with Windows and runs for days, and the game folder changes under it: Wuber is installed
    /// after the Helper, the first saved file is written at the first logout, a second account is played for the
    /// first time. So the folder is looked at again each time the saved files are read, not only at start.
    /// </summary>
    private void LookAtGameFolderAgain()
    {
        lock (_lookGate)
        {
            if (!GameInfo.Found || GameInfo.ClientFolder is null)
            {
                GameInstallInfo found = _findGame(Settings.GameFolder);
                if (!found.Found || found.ClientFolder is null) return;
                GameInfo = found;
                _engine.LoadCachedLists(found.ClientFolder);
            }
            else
            {
                IReadOnlyList<string> files = GameFolders.SavedFilesIn(GameInfo.ClientFolder);
                if (files.SequenceEqual(GameInfo.SavedFiles, StringComparer.OrdinalIgnoreCase)) return;
                GameInfo = GameInfo with { SavedFiles = files };
            }
            // The files being watched are no longer the files there are.
            if (_watcher is not null || Settings.Characters.Count > 0) AttachWatcher();
        }
    }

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
    private readonly ContextMenuStrip _menu;
    private readonly Icon? _icon;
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
        _menu = new ContextMenuStrip();
        _menu.Items.Add("Open", null, (_, _) => ShowWindow());
        _menu.Items.Add(_pauseItem);
        _menu.Items.Add("Quit", null, (_, _) => Quit());

        using Stream? icoStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("WuberHelper.Resources.wuber.ico");
        _icon = icoStream is not null ? new Icon(icoStream) : null;
        _tray = new NotifyIcon { Icon = _icon ?? SystemIcons.Application, Text = $"Wuber Helper {Program.GetDisplayVersion()}", ContextMenuStrip = _menu, Visible = true };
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

    internal static bool TryResolveAllowedUrl(string? url, out string canonicalUrl)
    {
        if (HelperSettings.IsAllowedWuberUrl(url) && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            canonicalUrl = uri.AbsoluteUri;
            return true;
        }
        canonicalUrl = string.Empty;
        return false;
    }

    private static void OpenUrl(string url)
    {
        if (!TryResolveAllowedUrl(url, out string canonicalUrl)) return;
        Process.Start(new ProcessStartInfo(canonicalUrl) { UseShellExecute = true });
    }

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
        _timer.Dispose();
        _tray.Visible = false;
        if (_activeForm is MainWindow mw) mw.AllowClose = true;
        _activeForm?.Close();
        _activeForm?.Dispose();
        _activeForm = null;
        _tray.Dispose();
        _menu.Dispose();
        _icon?.Dispose();
        _engine.Dispose();
        ExitThread();
    }
}

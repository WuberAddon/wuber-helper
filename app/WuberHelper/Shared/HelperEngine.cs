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

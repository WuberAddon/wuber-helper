namespace WuberHelper.Core;

public sealed class SavedFileWatcher : IDisposable
{
    private readonly object _gate = new();
    private readonly HashSet<string> _watchedPaths;
    private readonly Dictionary<string, Timer> _timers = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly int _settleMs;
    private bool _disposed;

    public event Action<string>? FileChanged;

    public SavedFileWatcher(IEnumerable<string> filePaths, int settleMilliseconds = 2000)
    {
        _settleMs = Math.Max(1, settleMilliseconds);
        _watchedPaths = new HashSet<string>(
            filePaths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Path.GetFullPath),
            StringComparer.OrdinalIgnoreCase);

        foreach (string dir in _watchedPaths.Select(Path.GetDirectoryName).Where(d => !string.IsNullOrEmpty(d)).Distinct(StringComparer.OrdinalIgnoreCase)!)
        {
            if (!Directory.Exists(dir)) continue;

            FileSystemWatcher fsw = new(dir!)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
                IncludeSubdirectories = false
            };
            fsw.Changed += OnFsEvent;
            fsw.Created += OnFsEvent;
            fsw.Renamed += OnRenamed;
            fsw.Error += OnError;
            _watchers.Add(fsw);
            try { fsw.EnableRaisingEvents = true; }
            catch (IOException)
            {
                // Linux allows each user 128 inotify instances by default, and Steam, browsers and editors use them up.
                _lastSeen = _watchedPaths.ToDictionary(p => p, Stamp);
                _poll ??= new Timer(_ => Poll(), null, PollEvery, PollEvery);
            }
        }
    }

    private static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(5);
    private Timer? _poll;
    private Dictionary<string, (DateTime, long)> _lastSeen = new();

    private static (DateTime, long) Stamp(string path)
    {
        try
        {
            FileInfo fi = new(path);
            return fi.Exists ? (fi.LastWriteTimeUtc, fi.Length) : default;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The game replaces the file while saving; the next look sees the new one.
            return default;
        }
    }

    private void Poll()
    {
        foreach (string path in _watchedPaths)
        {
            (DateTime, long) now = Stamp(path);
            if (_lastSeen.TryGetValue(path, out var before) && before == now) continue;
            _lastSeen[path] = now;
            Schedule(path);
        }
    }

    private void OnFsEvent(object sender, FileSystemEventArgs e) => Schedule(e.FullPath);

    private void OnRenamed(object sender, RenamedEventArgs e) => Schedule(e.FullPath);

    /// <summary>
    /// Windows dropped changes (its buffer overflowed) or the folder was away for a moment: the watcher is started again
    /// and every watched file in that folder counts as changed, so nothing the game wrote meanwhile is missed.
    /// </summary>
    private void OnError(object sender, ErrorEventArgs e)
    {
        if (sender is FileSystemWatcher fsw) Recover(fsw);
    }

    internal void Recover(FileSystemWatcher fsw)
    {
        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                fsw.EnableRaisingEvents = false;
                fsw.EnableRaisingEvents = true;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or ObjectDisposedException or UnauthorizedAccessException) { }
        }
        foreach (string path in _watchedPaths.Where(p => string.Equals(Path.GetDirectoryName(p), Path.GetFullPath(fsw.Path).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)))
            Schedule(path);
    }

    /// <summary>For tests: what happens when Windows reports a watcher error.</summary>
    internal void SimulateErrorForTests()
    {
        List<FileSystemWatcher> watchers;
        lock (_gate) watchers = _watchers.ToList();
        foreach (FileSystemWatcher fsw in watchers) Recover(fsw);
    }

    private void Schedule(string rawPath)
    {
        string fullPath = Path.GetFullPath(rawPath);
        lock (_gate)
        {
            if (_disposed || !_watchedPaths.Contains(fullPath)) return;

            if (_timers.TryGetValue(fullPath, out Timer? timer))
            {
                timer.Change(_settleMs, Timeout.Infinite);
            }
            else
            {
                _timers[fullPath] = new Timer(OnTimerFired, fullPath, _settleMs, Timeout.Infinite);
            }
        }
    }

    private void OnTimerFired(object? state)
    {
        if (state is not string fullPath) return;
        lock (_gate)
        {
            if (_disposed) return;
        }
        FileChanged?.Invoke(fullPath);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (FileSystemWatcher fsw in _watchers)
            {
                fsw.EnableRaisingEvents = false;
                fsw.Dispose();
            }
            _watchers.Clear();
            _poll?.Dispose();
            foreach (Timer t in _timers.Values)
            {
                t.Dispose();
            }
            _timers.Clear();
        }
    }
}

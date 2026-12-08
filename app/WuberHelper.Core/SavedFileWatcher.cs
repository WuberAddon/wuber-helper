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
                IncludeSubdirectories = false,
                EnableRaisingEvents = true
            };
            fsw.Changed += OnFsEvent;
            fsw.Created += OnFsEvent;
            fsw.Renamed += OnRenamed;
            _watchers.Add(fsw);
        }
    }

    private void OnFsEvent(object sender, FileSystemEventArgs e) => Schedule(e.FullPath);

    private void OnRenamed(object sender, RenamedEventArgs e) => Schedule(e.FullPath);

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
            foreach (Timer t in _timers.Values)
            {
                t.Dispose();
            }
            _timers.Clear();
        }
    }
}

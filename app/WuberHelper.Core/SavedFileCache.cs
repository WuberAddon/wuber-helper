namespace WuberHelper.Core;

/// <summary>
/// The saved files are read every time the window is redrawn and before every send, and after months of play one can
/// be tens of megabytes. A file is read again only when its size or its last write time has changed.
/// </summary>
public sealed class SavedFileCache(Func<string, SavedFileReadResult>? readFile = null)
{
    private readonly Func<string, SavedFileReadResult> _readFile = readFile ?? (path => SavedFileReader.ReadFile(path));
    private readonly object _gate = new();
    private readonly Dictionary<string, (long Length, DateTime WrittenUtc, SavedFileReadResult Result)> _read = new(StringComparer.OrdinalIgnoreCase);

    public SavedFileReadResult Read(string path)
    {
        long length;
        DateTime writtenUtc;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) { Forget(path); return _readFile(path); }
            length = info.Length;
            writtenUtc = info.LastWriteTimeUtc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return _readFile(path);
        }
        lock (_gate)
        {
            if (_read.TryGetValue(path, out var seen) && seen.Length == length && seen.WrittenUtc == writtenUtc) return seen.Result;
        }
        // Size and time were taken before reading: a file the game writes during the read is read again next time.
        SavedFileReadResult result = _readFile(path);
        lock (_gate) _read[path] = (length, writtenUtc, result);
        return result;
    }

    /// <summary>Drops every file that is no longer one of these, so a removed account folder is not kept in memory.</summary>
    public void KeepOnly(IEnumerable<string> paths)
    {
        var keep = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            foreach (string path in _read.Keys.Where(p => !keep.Contains(p)).ToList()) _read.Remove(path);
        }
    }

    private void Forget(string path)
    {
        lock (_gate) _read.Remove(path);
    }
}

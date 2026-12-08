namespace WuberHelper.Core;

public sealed class SendLog(string? path = null)
{
    public const int MaxEntries = 200;
    private readonly object _gate = new();
    public string FilePath { get; } = string.IsNullOrWhiteSpace(path)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WuberHelper", "sent.log")
        : path;

    public void Append(DateTimeOffset at, int statusCode, string json)
    {
        string entry = $"{at.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}\t{statusCode}\t{json.Replace('\r', ' ').Replace('\n', ' ')}";
        lock (_gate)
        {
            string? dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            List<string> lines = File.Exists(FilePath) ? File.ReadAllLines(FilePath).ToList() : new();
            lines.Add(entry);
            if (lines.Count > MaxEntries) lines.RemoveRange(0, lines.Count - MaxEntries);
            string tmp = FilePath + ".tmp";
            File.WriteAllLines(tmp, lines);
            File.Move(tmp, FilePath, overwrite: true);
        }
    }

    public IReadOnlyList<string> ReadLines() { lock (_gate) return File.Exists(FilePath) ? File.ReadAllLines(FilePath) : Array.Empty<string>(); }
}

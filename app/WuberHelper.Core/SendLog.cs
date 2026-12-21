using System.Text.RegularExpressions;

namespace WuberHelper.Core;

public sealed class SendLog(string? path = null)
{
    public const int MaxEntries = 200;
    private static readonly Regex InstallFieldPattern = new("(\"install\"\\s*:\\s*\")[^\"\\\\]+(\")", RegexOptions.CultureInvariant);
    private readonly object _gate = new();
    public string FilePath { get; } = string.IsNullOrWhiteSpace(path)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WuberHelper", "sent.log")
        : path;

    public static string MaskInstallId(string text) => InstallFieldPattern.Replace(text, "$1<redacted>$2");

    public void Append(DateTimeOffset at, int statusCode, string json)
    {
        string masked = MaskInstallId(json.Replace('\r', ' ').Replace('\n', ' '));
        string entry = $"{at.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}\t{statusCode}\t{masked}";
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

    /// <summary>The newest entry, read from the end of the file: the window shows it on every redraw.</summary>
    public string? ReadLastLine()
    {
        lock (_gate)
        {
            if (!File.Exists(FilePath)) return null;
            using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            // An entry is at most a 16 KB payload plus its time and status, so the last 64 KB hold the newest one whole.
            long from = Math.Max(0, stream.Length - TailBytes);
            stream.Seek(from, SeekOrigin.Begin);
            using var reader = new StreamReader(stream);
            string[] lines = reader.ReadToEnd().Split('\n');
            int first = from > 0 ? 1 : 0; // the first piece may start mid-entry
            for (int i = lines.Length - 1; i >= first; i--)
            {
                string line = lines[i].TrimEnd('\r');
                if (line.Length > 0) return line;
            }
            return null;
        }
    }

    private const int TailBytes = 64 * 1024;

    public IReadOnlyList<string> ReadLines() { lock (_gate) return File.Exists(FilePath) ? File.ReadAllLines(FilePath) : Array.Empty<string>(); }
}

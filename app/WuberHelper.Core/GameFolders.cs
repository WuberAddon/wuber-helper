using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace WuberHelper.Core;

public sealed record GameInstallInfo(
    bool Found,
    string? ClientFolder,
    string? WuberVersion,
    int? InterfaceVersion,
    IReadOnlyList<string> SavedFiles,
    string? Error)
{
    public static GameInstallInfo NotFound(string message) =>
        new(false, null, null, null, Array.Empty<string>(), message);
}

public static class GameFolders
{
    public static readonly string DefaultRoot = OperatingSystem.IsMacOS() ? "/Applications/World of Warcraft" : @"C:\Program Files (x86)\World of Warcraft";
    private const string RegistrySubKey = @"SOFTWARE\WOW6432Node\Blizzard Entertainment\World of Warcraft";

    public static GameInstallInfo Find(
        string? chosenFolder = null,
        Func<string?>? readRegistryInstallPath = null,
        string? defaultRoot = null,
        Func<string, string?>? fileIdentity = null)
    {
        foreach (string root in CandidateRoots(chosenFolder, readRegistryInstallPath, defaultRoot))
        {
            if (!Directory.Exists(root)) continue;

            foreach (string client in CandidateClientFolders(root))
            {
                string tocPath = Path.Combine(client, "Interface", "AddOns", "Wuber", "Wuber.toc");
                if (!File.Exists(tocPath)) continue;

                (string? version, int? iface) = ReadToc(tocPath);
                IReadOnlyList<string> savedFiles = SavedFilesIn(client, fileIdentity);
                return new GameInstallInfo(true, Path.TrimEndingDirectorySeparator(Path.GetFullPath(client)), version, iface, savedFiles, null);
            }
        }

        return GameInstallInfo.NotFound("Could not find World of Warcraft with Wuber installed.");
    }

    private static IEnumerable<string> CandidateRoots(
        string? chosenFolder,
        Func<string?>? readRegistryInstallPath,
        string? defaultRoot)
    {
        foreach (string folder in WithParents(chosenFolder)) yield return folder;

        string? regPath = (readRegistryInstallPath ?? ReadRegistryInstallPath)();
        foreach (string folder in WithParents(regPath)) yield return folder;

        // Only when the caller names no install path of its own: tests must not find the game on the Mac they run on.
        if (readRegistryInstallPath is null && OperatingSystem.IsMacOS())
            foreach (string app in GamesSpotlightKnows())
                foreach (string folder in WithParents(app)) yield return folder;

        string fallback = string.IsNullOrWhiteSpace(defaultRoot) ? DefaultRoot : defaultRoot;
        yield return fallback;
    }

    // Deep enough to get from an account's SavedVariables folder up to the folder the game is installed in.
    private const int MaxParents = 5;

    /// <summary>
    /// The folder itself, then the folders it sits in. Players point at the folder they know (WTF, AddOns, another
    /// version's folder beside this one), and Windows remembers the path of whichever version was installed last.
    /// </summary>
    private static List<string> WithParents(string? folder)
    {
        List<string> folders = new();
        if (string.IsNullOrWhiteSpace(folder)) return folders;
        folders.Add(folder);
        try
        {
            string? dir = Path.GetFullPath(folder);
            for (int up = 0; up < MaxParents; up++)
            {
                dir = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(dir));
                if (string.IsNullOrEmpty(dir)) break;
                folders.Add(dir);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or System.Security.SecurityException)
        {
            // Not a path Windows can make sense of: only the folder as given is tried.
        }
        return folders;
    }

    private static IEnumerable<string> CandidateClientFolders(string root)
    {
        string forever = Path.Combine(root, "_forever_");
        if (Directory.Exists(forever)) yield return forever;

        string[] subdirs;
        try
        {
            subdirs = Directory.GetDirectories(root);
        }
        catch (IOException)
        {
            subdirs = Array.Empty<string>();
        }
        catch (UnauthorizedAccessException)
        {
            subdirs = Array.Empty<string>();
        }

        Array.Sort(subdirs, StringComparer.OrdinalIgnoreCase);
        foreach (string dir in subdirs)
        {
            string name = Path.GetFileName(dir);
            if (name.Length >= 3 &&
                name.StartsWith('_') &&
                name.EndsWith('_') &&
                !name.Equals("_forever_", StringComparison.OrdinalIgnoreCase))
            {
                yield return dir;
            }
        }

        yield return root;
    }

    private static (string? Version, int? Interface) ReadToc(string tocPath)
    {
        string? version = null;
        int? iface = null;
        try
        {
            foreach (string line in File.ReadLines(tocPath))
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith("## Version:", StringComparison.OrdinalIgnoreCase))
                {
                    string v = trimmed["## Version:".Length..].Trim();
                    if (v.Length > 0) version = v;
                }
                else if (trimmed.StartsWith("## Interface:", StringComparison.OrdinalIgnoreCase))
                {
                    string raw = trimmed["## Interface:".Length..].Trim();
                    if (int.TryParse(raw, out int parsed)) iface = parsed;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An addon updater or a virus scanner can hold the file for a moment: the game is there all the same.
        }
        return (version, iface);
    }

    /// <summary>
    /// Wuber's saved file in every account folder of a game client folder, each physical file once. Saved files
    /// and whole account folders appear while the Helper runs (a first login, a second subscription), so this is
    /// asked again whenever the files are about to be read.
    /// </summary>
    public static IReadOnlyList<string> SavedFilesIn(string clientFolder, Func<string, string?>? fileIdentity = null)
    {
        string accountRoot = Path.Combine(clientFolder, "WTF", "Account");
        if (!Directory.Exists(accountRoot)) return Array.Empty<string>();

        string[] accounts;
        try { accounts = Directory.GetDirectories(accountRoot); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
        Array.Sort(accounts, StringComparer.OrdinalIgnoreCase);

        List<string> files = new();
        foreach (string acc in accounts)
        {
            string lua = Path.Combine(acc, "SavedVariables", "Wuber.lua");
            if (File.Exists(lua)) files.Add(Path.GetFullPath(lua));
        }
        return OneEntryPerFile(files, fileIdentity);
    }

    /// <summary>
    /// Keeps the first path for each physical file. Players often point several account folders at one shared
    /// folder with junctions, so the same Wuber.lua comes back under several paths. When a file's identity cannot
    /// be read its full path stands in for it (every distinct path is kept), and nothing here throws.
    /// Two paths only count as one file when their identity matches AND their size and last write time match:
    /// some drives (network shares, cloud folders, some USB drives) give every file the same identity, and then
    /// each account folder's own file must still be read.
    /// </summary>
    public static IReadOnlyList<string> OneEntryPerFile(IEnumerable<string> paths, Func<string, string?>? fileIdentity = null)
    {
        Func<string, string?> identityOf = fileIdentity ?? ReadFileIdentity;
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        List<string> kept = new();
        foreach (string path in paths)
        {
            string? id;
            try { id = identityOf(path); }
            catch (Exception) { id = null; }
            string key = string.IsNullOrEmpty(id) ? "path:" + path : "file:" + id + "|" + SizeAndTime(path);
            if (seen.Add(key)) kept.Add(path);
        }
        return kept;
    }

    // Size and last write time; the path itself when they cannot be read, so the file is kept.
    private static string SizeAndTime(string path)
    {
        try
        {
            FileInfo fi = new(path);
            return fi.Exists ? $"{fi.Length}-{fi.LastWriteTimeUtc.Ticks}" : "path:" + path;
        }
        catch (Exception) { return "path:" + path; }
    }

    /// <summary>
    /// The file's identity on disk: volume serial number plus file index, read from an open handle. Junctions,
    /// symbolic links and hard links to one file all give the same value. Null when it cannot be read.
    /// </summary>
    public static string? ReadFileIdentity(string path)
    {
        if (OperatingSystem.IsMacOS()) return ReadRealPath(path);
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using FileStream fs = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!GetFileInformationByHandle(fs.SafeFileHandle, out ByHandleFileInformation info)) return null;
            // A drive that keeps no file numbers gives 0 for every file: that tells nothing.
            if (info.FileIndexHigh == 0 && info.FileIndexLow == 0) return null;
            return $"{info.VolumeSerialNumber:x8}-{info.FileIndexHigh:x8}{info.FileIndexLow:x8}";
        }
        catch (Exception)
        {
            return null;
        }
    }

    // shortcut: follows symbolic links only, so two hard links to one file count as two; needs stat() if players do that.
    private static string? ReadRealPath(string path)
    {
        IntPtr real = RealPath(path, IntPtr.Zero);
        if (real == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(real); }
        finally { Free(real); }
    }

    [DllImport("libc", EntryPoint = "realpath")]
    private static extern IntPtr RealPath([MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr buffer);

    [DllImport("libc", EntryPoint = "free")]
    private static extern void Free(IntPtr pointer);

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleFileInformation info);

    // The Mac has no install path to read, and the game is often on another disk: Spotlight knows where its app is.
    private static IReadOnlyList<string> GamesSpotlightKnows()
    {
        try
        {
            using Process? p = Process.Start(new ProcessStartInfo("/usr/bin/mdfind", ["kMDItemCFBundleIdentifier == 'com.blizzard.worldofwarcraft*'"]) { RedirectStandardOutput = true });
            if (p is null) return [];
            Task<string> found = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(3000)) { p.Kill(); return []; }
            return found.GetAwaiter().GetResult().Split('\n', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal).ToList();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return [];
        }
    }

    private static string? ReadRegistryInstallPath()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(RegistrySubKey, writable: false);
            return key?.GetValue("InstallPath") as string;
        }
        catch
        {
            return null;
        }
    }
}

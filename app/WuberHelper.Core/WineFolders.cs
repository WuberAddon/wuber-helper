using System.Text.RegularExpressions;

namespace WuberHelper.Core;

/// <summary>
/// Where World of Warcraft can be on Linux. The game runs in a Wine prefix, and each launcher keeps its prefixes
/// somewhere else. The running game is asked first, then the registry of each prefix found, then the folder
/// Battle.net installs to by default.
/// </summary>
public static partial class WineFolders
{
    // Folders that hold one prefix per game or per bottle, below the home folder.
    private static readonly string[] PrefixHolders =
    [
        "Games",                                                // Lutris
        "Games/Heroic/Prefixes/default",
        "Faugus",
        ".local/share/wineprefixes",                            // winetricks
        ".PlayOnLinux/wineprefix",
        ".cxoffice",                                            // CrossOver
        ".local/share/bottles/bottles",
        ".var/app/com.usebottles.bottles/data/bottles/bottles", // Bottles from Flathub
    ];

    private static readonly string[] SteamRoots =
    [
        ".steam/steam",
        ".local/share/Steam",
        ".var/app/com.valvesoftware.Steam/.local/share/Steam",  // Steam from Flathub
        "snap/steam/common/.local/share/Steam",
    ];

    private static readonly string[] LutrisGameConfigs =
    [
        ".config/lutris/games",
        ".local/share/lutris/games",
        ".var/app/net.lutris.Lutris/config/lutris/games",
        ".var/app/net.lutris.Lutris/data/lutris/games",
    ];

    [GeneratedRegex(@"^\s*prefix:\s*['""]?(.+?)['""]?\s*$")]
    private static partial Regex LutrisPrefix();

    [GeneratedRegex(@"^\s*""path""\s+""(.+)""\s*$")]
    private static partial Regex SteamLibraryPath();

    /// <summary>Folders to look in for the game, most likely first. Most do not exist.</summary>
    public static IEnumerable<string> Candidates(string home, string? winePrefix, IEnumerable<(string? Prefix, string ExePath)> runningGames)
    {
        foreach ((string? prefix, string exe) in runningGames)
        {
            if (ToUnixPath(prefix ?? Path.Combine(home, ".wine"), exe) is string path && Path.GetDirectoryName(path) is string folder)
                yield return folder;
        }
        List<string> prefixes = Prefixes(home, winePrefix);
        foreach (string prefix in prefixes)
        {
            if (RegistryInstallPath(prefix) is string reg && ToUnixPath(prefix, reg) is string folder)
                foreach (string f in GameFolders.WithParents(folder)) yield return f;
        }
        foreach (string prefix in prefixes)
        {
            yield return Path.Combine(prefix, "drive_c", "Program Files (x86)", "World of Warcraft");
            yield return Path.Combine(prefix, "drive_c", "Program Files", "World of Warcraft");
        }
    }

    private static List<string> Prefixes(string home, string? winePrefix)
    {
        List<string> prefixes = [];
        if (!string.IsNullOrWhiteSpace(winePrefix)) prefixes.Add(winePrefix);
        prefixes.Add(Path.Combine(home, ".wine"));
        foreach (string holder in PrefixHolders) prefixes.AddRange(Children(Path.Combine(home, holder)));
        foreach (string library in SteamLibraries(home))
            prefixes.AddRange(Children(Path.Combine(library, "steamapps", "compatdata")).Select(p => Path.Combine(p, "pfx")));
        foreach (string configs in LutrisGameConfigs)
        {
            foreach (string yml in Files(Path.Combine(home, configs), "*.yml"))
            {
                foreach (string line in Lines(yml))
                {
                    if (LutrisPrefix().Match(line) is not { Success: true } m) continue;
                    string prefix = m.Groups[1].Value;
                    prefixes.Add(prefix.StartsWith("~/", StringComparison.Ordinal) ? Path.Combine(home, prefix[2..]) : prefix);
                }
            }
        }
        return prefixes.Distinct().ToList();
    }

    // Steam keeps the libraries on other drives in libraryfolders.vdf.
    private static IEnumerable<string> SteamLibraries(string home)
    {
        foreach (string root in SteamRoots.Select(r => Path.Combine(home, r)))
        {
            yield return root;
            foreach (string line in Lines(Path.Combine(root, "steamapps", "libraryfolders.vdf")))
            {
                if (SteamLibraryPath().Match(line) is { Success: true } m) yield return m.Groups[1].Value.Replace(@"\\", @"\");
            }
        }
    }

    /// <summary>
    /// The InstallPath Battle.net wrote into the prefix's registry, as the Windows Helper reads it. Null when there is none.
    /// </summary>
    internal static string? RegistryInstallPath(string prefix)
    {
        bool inKey = false;
        foreach (string line in Lines(Path.Combine(prefix, "system.reg")))
        {
            if (line.StartsWith('['))
            {
                inKey = line.Contains(@"\\Blizzard Entertainment\\World of Warcraft]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (inKey && line.StartsWith("\"InstallPath\"=\"", StringComparison.OrdinalIgnoreCase))
                return line["\"InstallPath\"=\"".Length..].TrimEnd().TrimEnd('"').Replace(@"\\", @"\");
        }
        return null;
    }

    /// <summary>A Windows path such as C:\Games\Wow.exe, as the prefix maps its drive letters. Null when it has no drive letter.</summary>
    internal static string? ToUnixPath(string prefix, string windowsPath)
    {
        if (windowsPath.Length < 3 || windowsPath[1] != ':' || !char.IsAsciiLetter(windowsPath[0]) || windowsPath[2] is not ('\\' or '/'))
            return null;
        string drive = char.ToLowerInvariant(windowsPath[0]) + ":";
        string rest = windowsPath[3..].Replace('\\', '/').TrimEnd('/');
        string driveFolder = Path.Combine(prefix, "dosdevices", drive);
        // A prefix that was copied without its dosdevices links still has drive_c.
        if (drive == "c:" && !Directory.Exists(driveFolder)) driveFolder = Path.Combine(prefix, "drive_c");
        return rest.Length == 0 ? driveFolder : Path.Combine(driveFolder, rest);
    }

    private static string[] Children(string folder)
    {
        try { return Directory.Exists(folder) ? Directory.GetDirectories(folder) : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static string[] Files(string folder, string pattern)
    {
        try { return Directory.Exists(folder) ? Directory.GetFiles(folder, pattern) : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static IEnumerable<string> Lines(string file)
    {
        try { return File.Exists(file) ? File.ReadAllLines(file) : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}

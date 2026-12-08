using Microsoft.Win32;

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
    public const string DefaultRoot = @"C:\Program Files (x86)\World of Warcraft";
    private const string RegistrySubKey = @"SOFTWARE\WOW6432Node\Blizzard Entertainment\World of Warcraft";

    public static GameInstallInfo Find(
        string? chosenFolder = null,
        Func<string?>? readRegistryInstallPath = null,
        string? defaultRoot = null)
    {
        foreach (string root in CandidateRoots(chosenFolder, readRegistryInstallPath, defaultRoot))
        {
            if (!Directory.Exists(root)) continue;

            foreach (string client in CandidateClientFolders(root))
            {
                string tocPath = Path.Combine(client, "Interface", "AddOns", "Wuber", "Wuber.toc");
                if (!File.Exists(tocPath)) continue;

                (string? version, int? iface) = ReadToc(tocPath);
                IReadOnlyList<string> savedFiles = FindSavedFiles(client);
                return new GameInstallInfo(true, Path.GetFullPath(client), version, iface, savedFiles, null);
            }
        }

        return GameInstallInfo.NotFound("Could not find World of Warcraft with Wuber installed.");
    }

    private static IEnumerable<string> CandidateRoots(
        string? chosenFolder,
        Func<string?>? readRegistryInstallPath,
        string? defaultRoot)
    {
        if (!string.IsNullOrWhiteSpace(chosenFolder)) yield return chosenFolder;

        string? regPath = (readRegistryInstallPath ?? ReadRegistryInstallPath)();
        if (!string.IsNullOrWhiteSpace(regPath)) yield return regPath;

        string fallback = string.IsNullOrWhiteSpace(defaultRoot) ? DefaultRoot : defaultRoot;
        yield return fallback;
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
        return (version, iface);
    }

    private static IReadOnlyList<string> FindSavedFiles(string clientFolder)
    {
        string accountRoot = Path.Combine(clientFolder, "WTF", "Account");
        if (!Directory.Exists(accountRoot)) return Array.Empty<string>();

        string[] accounts = Directory.GetDirectories(accountRoot);
        Array.Sort(accounts, StringComparer.OrdinalIgnoreCase);

        List<string> files = new();
        foreach (string acc in accounts)
        {
            string lua = Path.Combine(acc, "SavedVariables", "Wuber.lua");
            if (File.Exists(lua)) files.Add(Path.GetFullPath(lua));
        }
        return files;
    }

    private static string? ReadRegistryInstallPath()
    {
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

using Xunit;

namespace WuberHelper.Core.Tests;

/// <summary>A test of the Linux game search; skipped on Windows, where drive letters cannot be folder names.</summary>
public sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute()
    {
        if (!OperatingSystem.IsLinux()) Skip = "Wine prefixes only exist on Linux.";
    }
}

public sealed class WineFoldersTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "wh-wine-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_home)) Directory.Delete(_home, recursive: true);
    }

    private string Make(string relative, string? text = null)
    {
        string path = Path.Combine(_home, relative);
        if (text is null)
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        return path;
    }

    private static void MakeGame(string folder)
    {
        string addon = Path.Combine(folder, "_retail_", "Interface", "AddOns", "Wuber");
        Directory.CreateDirectory(addon);
        File.WriteAllText(Path.Combine(addon, "Wuber.toc"), "## Interface: 110200\n## Version: 2.7.0\n");
    }

    private GameInstallInfo FindAmong(IEnumerable<string> candidates)
    {
        foreach (string folder in candidates)
        {
            GameInstallInfo info = GameFolders.Find(readRegistryInstallPath: () => null, defaultRoot: folder);
            if (info.Found) return info;
        }
        return GameInstallInfo.NotFound("none");
    }

    [LinuxFact]
    public void PlainWine_DefaultPrefix()
    {
        MakeGame(Make(".wine/drive_c/Program Files (x86)/World of Warcraft"));
        GameInstallInfo info = FindAmong(WineFolders.Candidates(_home, null, []));
        Assert.Equal(Path.Combine(_home, ".wine/drive_c/Program Files (x86)/World of Warcraft/_retail_"), info.ClientFolder);
    }

    [LinuxFact]
    public void SteamFromFlathub_NonSteamGamePrefix()
    {
        MakeGame(Make(".var/app/com.valvesoftware.Steam/.local/share/Steam/steamapps/compatdata/3141592653/pfx/drive_c/Program Files (x86)/World of Warcraft"));
        Assert.True(FindAmong(WineFolders.Candidates(_home, null, [])).Found);
    }

    [LinuxFact]
    public void SteamLibraryOnAnotherDrive()
    {
        string library = Make("mnt/games/SteamLibrary");
        Make(".local/share/Steam/steamapps/libraryfolders.vdf", $"\"libraryfolders\"\n{{\n\t\"1\"\n\t{{\n\t\t\"path\"\t\t\"{library}\"\n\t}}\n}}\n");
        MakeGame(Path.Combine(library, "steamapps/compatdata/42/pfx/drive_c/Program Files (x86)/World of Warcraft"));
        Assert.True(FindAmong(WineFolders.Candidates(_home, null, [])).Found);
    }

    [LinuxFact]
    public void Bottles_AndPlayOnLinux_AndHeroic()
    {
        foreach (string prefix in new[] { ".local/share/bottles/bottles/Battle.net", ".PlayOnLinux/wineprefix/WoW", "Games/Heroic/Prefixes/default/Battle.net" })
        {
            string game = Make(Path.Combine(prefix, "drive_c/Program Files (x86)/World of Warcraft"));
            MakeGame(game);
            Assert.True(FindAmong(WineFolders.Candidates(_home, null, [])).Found, prefix);
            Directory.Delete(Path.Combine(_home, prefix), recursive: true);
        }
    }

    [LinuxFact]
    public void LutrisPrefixOutsideHome_FromItsGameConfig()
    {
        string prefix = Make("data/lutris/battlenet");
        Make(".config/lutris/games/battlenet-1700000000.yml", $"game:\n  exe: drive_c/Program Files (x86)/Battle.net/Battle.net Launcher.exe\n  prefix: {prefix}\nwine:\n  version: wine-ge-8-26\n");
        MakeGame(Path.Combine(prefix, "drive_c/Program Files (x86)/World of Warcraft"));
        Assert.True(FindAmong(WineFolders.Candidates(_home, null, [])).Found);
    }

    [LinuxFact]
    public void RegistryInstallPath_OnDriveD()
    {
        string prefix = Make(".wine");
        string driveD = Make("disk2");
        Directory.CreateDirectory(Path.Combine(prefix, "dosdevices"));
        File.CreateSymbolicLink(Path.Combine(prefix, "dosdevices", "d:"), driveD);
        File.WriteAllText(Path.Combine(prefix, "system.reg"),
            "WINE REGISTRY Version 2\n\n[Software\\\\Wow6432Node\\\\Blizzard Entertainment\\\\World of Warcraft] 1700000000\n#time=1da0\n\"InstallPath\"=\"D:\\\\Games\\\\World of Warcraft\\\\_retail_\\\\\"\n\"GamePath\"=\"x\"\n");
        MakeGame(Path.Combine(driveD, "Games", "World of Warcraft"));

        GameInstallInfo info = FindAmong(WineFolders.Candidates(_home, null, []));

        Assert.Equal(Path.Combine(prefix, "dosdevices/d:/Games/World of Warcraft/_retail_"), info.ClientFolder);
    }

    [LinuxFact]
    public void RunningGame_IsFoundWhereverItsPrefixIs()
    {
        string prefix = Make("somewhere/odd/prefix");
        MakeGame(Path.Combine(prefix, "drive_c/WoW"));
        string proc = Make("proc");
        Make("proc/4242/cmdline", "C:\\WoW\\_retail_\\Wow.exe\0");
        Make("proc/4242/environ", $"HOME={_home}\0WINEPREFIX={prefix}\0");
        Make("proc/4243/cmdline", "/usr/bin/steam\0-silent\0");
        Make("proc/self/cmdline", "WowUp.exe\0");

        List<(string? Prefix, string ExePath)> running = GameProcess.RunningUnderWine(proc);

        Assert.Equal([(prefix, "C:\\WoW\\_retail_\\Wow.exe")], running);
        Assert.Equal(Path.Combine(prefix, "drive_c/WoW/_retail_"), FindAmong(WineFolders.Candidates(_home, null, running)).ClientFolder);
    }

    [Fact]
    public void ToUnixPath_NeedsADriveLetter()
    {
        Assert.Null(WineFolders.ToUnixPath("/p", "Wow.exe"));
        Assert.Null(WineFolders.ToUnixPath("/p", "\\\\server\\share\\Wow.exe"));
        Assert.Equal(Path.Combine("/p", "dosdevices", "e:", "WoW/Wow.exe"), WineFolders.ToUnixPath("/p", "E:\\WoW\\Wow.exe"));
    }
}

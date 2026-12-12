using System.Diagnostics;
using Xunit;

namespace WuberHelper.Core.Tests;

/// <summary>A test that needs NTFS junctions; it is skipped, with the reason, where they cannot be made.</summary>
public sealed class JunctionFactAttribute : FactAttribute
{
    public JunctionFactAttribute()
    {
        string? why = GameFoldersJunctionTests.WhyJunctionsUnavailable();
        if (why is not null) Skip = why;
    }
}

public sealed class GameFoldersJunctionTests : IDisposable
{
    private readonly string _tempDir;

    public GameFoldersJunctionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "wh-gj-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        // Junctions must be removed as junctions (not followed), then the rest of the temp tree.
        if (!Directory.Exists(_tempDir)) return;
        foreach (string dir in Directory.EnumerateDirectories(_tempDir, "*", SearchOption.AllDirectories))
        {
            try
            {
                if (new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(dir, recursive: false);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Null when junctions work here; otherwise the reason the junction tests are skipped.</summary>
    public static string? WhyJunctionsUnavailable()
    {
        if (!OperatingSystem.IsWindows()) return "NTFS junctions exist only on Windows.";
        string probe = Path.Combine(Path.GetTempPath(), "wh-gj-probe-" + Guid.NewGuid().ToString("N"));
        string target = probe + "-target", link = probe + "-link";
        try
        {
            Directory.CreateDirectory(target);
            return TryMakeJunction(link, target) ? null : "This machine refused to create an NTFS junction with mklink /J (no admin rights are used).";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "The temp folder could not be prepared for the junction check.";
        }
        finally
        {
            try { if (Directory.Exists(link)) Directory.Delete(link, recursive: false); } catch (Exception) { }
            try { if (Directory.Exists(target)) Directory.Delete(target, recursive: false); } catch (Exception) { }
        }
    }

    private static void CreateToc(string clientFolder)
    {
        string addonDir = Path.Combine(clientFolder, "Interface", "AddOns", "Wuber");
        Directory.CreateDirectory(addonDir);
        File.WriteAllText(Path.Combine(addonDir, "Wuber.toc"), "## Interface: 16001\n## Version: 2.6.0\n");
    }

    /// <summary>Makes an NTFS junction with the built-in mklink (no admin rights needed). Returns false when it cannot.</summary>
    private static bool TryMakeJunction(string link, string target) =>
        TryRun($"mklink /J \"{link}\" \"{target}\"") && Directory.Exists(link);

    private static bool TryRun(string cmdLine)
    {
        try
        {
            using Process? p = Process.Start(new ProcessStartInfo("cmd.exe", "/c " + cmdLine)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (p is null) return false;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            p.WaitForExit(15000);
            return p.ExitCode == 0;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    private static GameInstallInfo Find(string client) => GameFolders.Find(
        chosenFolder: client,
        readRegistryInstallPath: () => null,
        defaultRoot: Path.Combine(Path.GetTempPath(), "wh-gj-missing-default"));

    [JunctionFact]
    public void AccountFolderJunctions_ToOneRealFolder_ListTheFileOnce()
    {
        string client = Path.Combine(_tempDir, "Game");
        CreateToc(client);
        string accounts = Path.Combine(client, "WTF", "Account");
        string real = Path.Combine(_tempDir, "SharedAccount");
        Directory.CreateDirectory(Path.Combine(real, "SavedVariables"));
        File.WriteAllText(Path.Combine(real, "SavedVariables", "Wuber.lua"), "WuberDB = {}\n");
        Directory.CreateDirectory(accounts);

        Assert.True(TryMakeJunction(Path.Combine(accounts, "SUB1"), real));
        Assert.True(TryMakeJunction(Path.Combine(accounts, "SUB2"), real));

        GameInstallInfo info = Find(client);

        Assert.True(info.Found);
        Assert.Single(info.SavedFiles);
        // Kept entry is the first one in the sorted order.
        Assert.Contains(Path.Combine("SUB1", "SavedVariables", "Wuber.lua"), info.SavedFiles[0]);
    }

    [JunctionFact]
    public void SavedVariablesFolderJunction_InsideTwoAccounts_ListsTheFileOnce()
    {
        string client = Path.Combine(_tempDir, "Game");
        CreateToc(client);
        string accounts = Path.Combine(client, "WTF", "Account");
        string sharedSv = Path.Combine(_tempDir, "SharedSavedVariables");
        Directory.CreateDirectory(sharedSv);
        File.WriteAllText(Path.Combine(sharedSv, "Wuber.lua"), "WuberDB = {}\n");
        Directory.CreateDirectory(Path.Combine(accounts, "AAA"));
        Directory.CreateDirectory(Path.Combine(accounts, "BBB"));

        Assert.True(TryMakeJunction(Path.Combine(accounts, "AAA", "SavedVariables"), sharedSv));
        Assert.True(TryMakeJunction(Path.Combine(accounts, "BBB", "SavedVariables"), sharedSv));

        GameInstallInfo info = Find(client);

        Assert.Single(info.SavedFiles);
    }

    [Fact]
    public void SameFileIdentity_FromInjectedFunction_KeepsOnlyTheFirstSortedEntry()
    {
        string client = Path.Combine(_tempDir, "Game");
        CreateToc(client);
        foreach (string acc in new[] { "BBB", "AAA", "CCC" })
        {
            string sv = Path.Combine(client, "WTF", "Account", acc, "SavedVariables");
            Directory.CreateDirectory(sv);
            File.WriteAllText(Path.Combine(sv, "Wuber.lua"), "WuberDB = {}\n");
            // One physical file has one write time; the same-file check also compares size and write time.
            File.SetLastWriteTimeUtc(Path.Combine(sv, "Wuber.lua"), new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        }

        // Pretend AAA and BBB are one physical file; CCC is its own.
        GameInstallInfo info = GameFolders.Find(client, () => null, Path.Combine(_tempDir, "none"),
            fileIdentity: p => p.Contains(Path.Combine("CCC", "")) ? "file-2" : "file-1");

        Assert.Equal(2, info.SavedFiles.Count);
        Assert.Contains(Path.Combine("AAA", "SavedVariables", "Wuber.lua"), info.SavedFiles[0]);
        Assert.Contains(Path.Combine("CCC", "SavedVariables", "Wuber.lua"), info.SavedFiles[1]);
    }

    [Fact]
    public void WhenIdentityCannotBeRead_EveryDistinctPathIsKept_AndNothingThrows()
    {
        string[] paths = [Path.Combine("wow", "A", "Wuber.lua"), Path.Combine("wow", "B", "Wuber.lua"), Path.Combine("wow", "C", "Wuber.lua"), Path.Combine("wow", "A", "Wuber.lua")];

        IReadOnlyList<string> kept = GameFolders.OneEntryPerFile(paths, p => p.Contains(Path.Combine("wow", "B")) ? throw new IOException("locked") : null);

        Assert.Equal(paths.Take(3).ToArray(), kept);
    }

    [Fact]
    public void RealIdentity_OfAMissingFile_IsNull_NotAnException()
    {
        Assert.Null(GameFolders.ReadFileIdentity(Path.Combine(_tempDir, "nope", "Wuber.lua")));
    }

    [JunctionFact]
    public void RealIdentity_IsTheSameThroughAJunction_AndForAHardLink_ButNotForAnotherFile()
    {
        string real = Path.Combine(_tempDir, "Real");
        Directory.CreateDirectory(real);
        string file = Path.Combine(real, "Wuber.lua");
        string other = Path.Combine(real, "Other.lua");
        File.WriteAllText(file, "WuberDB = {}\n");
        File.WriteAllText(other, "WuberDB = {}\n");
        string junction = Path.Combine(_tempDir, "Junction");
        Assert.True(TryMakeJunction(junction, real));
        string hard = Path.Combine(_tempDir, "Hard.lua");
        Assert.True(TryRun($"mklink /H \"{hard}\" \"{file}\""));

        string? id = GameFolders.ReadFileIdentity(file);

        Assert.NotNull(id);
        Assert.Equal(id, GameFolders.ReadFileIdentity(Path.Combine(junction, "Wuber.lua")));
        Assert.Equal(id, GameFolders.ReadFileIdentity(hard));
        Assert.NotEqual(id, GameFolders.ReadFileIdentity(other));
    }

    [Fact]
    public void SeparateAccounts_WithTheirOwnFiles_AreAllKept()
    {
        string client = Path.Combine(_tempDir, "Game");
        CreateToc(client);
        foreach (string acc in new[] { "ONE", "TWO" })
        {
            string sv = Path.Combine(client, "WTF", "Account", acc, "SavedVariables");
            Directory.CreateDirectory(sv);
            File.WriteAllText(Path.Combine(sv, "Wuber.lua"), "WuberDB = {}\n");
        }

        Assert.Equal(2, Find(client).SavedFiles.Count);
    }
}

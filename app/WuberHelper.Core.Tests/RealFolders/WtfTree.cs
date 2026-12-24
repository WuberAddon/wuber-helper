using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace WuberHelper.RealFolders;

/// <summary>
/// One character as Wuber saves it under WuberDB.chars. The key is the name in lower case, as the addon writes it.
/// Every name in these fixtures is made up.
/// </summary>
public sealed record SavedChar(string Key, string? Ruleset = null, bool? Starter = true, bool Drive = false, string Captain = "", string[]? Crew = null);

/// <summary>A test that needs NTFS junctions and hard links; skipped, with the reason, where they cannot be made.</summary>
public sealed class LinksFactAttribute : FactAttribute
{
    private static readonly Lazy<string?> Why = new(WtfTree.WhyLinksUnavailable);

    public LinksFactAttribute()
    {
        if (Why.Value is not null) Skip = Why.Value;
    }
}

/// <summary>
/// A game folder on disk shaped like a real one: the client folder with Wuber and other addons, WTF with its
/// account folders, each with saved files of many addons, backups, caches and per-character folders.
/// Built in the temp folder and removed again; nothing here comes from a real PC.
/// </summary>
public sealed class WtfTree : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public string Root { get; }
    public string GameRoot { get; }
    public string Client { get; }
    public string AccountRoot => Path.Combine(Client, "WTF", "Account");
    /// <summary>A folder that does not exist, to stand in for the default install path and the registry.</summary>
    public string NoGameHere => Path.Combine(Root, "no-game-here");
    public string HelperDataFile => Path.Combine(Client, "Interface", "AddOns", "WuberHelper", "Data.lua");

    /// <param name="gameFolder">Where the game is, under the temp root: never Program Files.</param>
    /// <param name="client">The client folder inside it ("" for a game that keeps everything in one folder).</param>
    /// <param name="installWuber">False for a game folder the addon has not been put into yet.</param>
    public WtfTree(string gameFolder = @"Games\World of Warcraft", string client = "_forever_", string wuberVersion = "2.6.4", bool installWuber = true)
    {
        Root = Path.Combine(Path.GetTempPath(), "wh-real-" + Guid.NewGuid().ToString("N")[..12]);
        GameRoot = Path.Combine(Root, gameFolder);
        Client = client.Length == 0 ? GameRoot : Path.Combine(GameRoot, client);
        Directory.CreateDirectory(Client);
        foreach (string dir in new[] { "Cache", "Errors", "Logs", "Screenshots", Path.Combine("Interface", "AddOns"), "WTF" })
            Directory.CreateDirectory(Path.Combine(Client, dir));
        Write(Path.Combine(Client, "WTF", "Config.wtf"), "SET portal \"EU\"\r\nSET textLocale \"enGB\"\r\nSET accountList \"!FIRST|SECOND|\"\r\n");
        Write(Path.Combine(Client, "Logs", "taint.log"), "");
        // Another addon next to Wuber, with a saved-variable name of its own.
        string other = Path.Combine(Client, "Interface", "AddOns", "OtherAddon");
        Directory.CreateDirectory(other);
        Write(Path.Combine(other, "OtherAddon.toc"), "## Interface: 16001\r\n## Title: Other Addon\r\n## Version: 9.9.9\r\n## SavedVariables: OtherAddonDB\r\nOtherAddon.lua\r\n");
        if (installWuber) InstallWuber(wuberVersion);
    }

    public void InstallWuber(string version = "2.6.4")
    {
        string addon = Path.Combine(Client, "Interface", "AddOns", "Wuber");
        Directory.CreateDirectory(addon);
        Write(Path.Combine(addon, "Wuber.toc"),
            "## Interface: 16001\r\n## Title: Wuber\r\n## Notes: Summons on demand.\r\n## Version: " + version + "\r\n## SavedVariables: WuberDB\r\n\r\nCore\\Base.lua\r\n");
    }

    public string AccountDir(string account) => Path.Combine(AccountRoot, account);
    public string SavedFile(string account) => Path.Combine(AccountDir(account), "SavedVariables", "Wuber.lua");

    /// <summary>An account folder with Wuber's saved file and everything else a real one holds.</summary>
    public WtfTree Account(string account, string wuberLua, DateTime? writtenUtc = null)
    {
        FillAccountFolder(AccountDir(account), Utf8NoBom.GetBytes(wuberLua), writtenUtc);
        return this;
    }

    /// <summary>An account folder whose saved file holds exactly these bytes (a cut-off file, one with a byte order mark).</summary>
    public WtfTree AccountBytes(string account, byte[] wuberLua)
    {
        FillAccountFolder(AccountDir(account), wuberLua, null);
        return this;
    }

    /// <summary>Fills any folder the way the game fills an account folder (also used for a shared folder that junctions point at).</summary>
    public void FillAccountFolder(string dir, byte[] wuberLua, DateTime? writtenUtc)
    {
        string sv = Path.Combine(dir, "SavedVariables");
        Directory.CreateDirectory(sv);
        string lua = Path.Combine(sv, "Wuber.lua");
        File.WriteAllBytes(lua, wuberLua);
        if (writtenUtc is DateTime at) File.SetLastWriteTimeUtc(lua, at);
        AddClutter(dir);
    }

    /// <summary>
    /// What else sits in a real account folder. Three of these files name a character that must never show up:
    /// the game's backup of the saved file, another addon's file, and a per-character saved file.
    /// </summary>
    public void AddClutter(string accountDir)
    {
        string sv = Path.Combine(accountDir, "SavedVariables");
        Directory.CreateDirectory(sv);
        Write(Path.Combine(sv, "Wuber.lua.bak"), SavedLua.Text([new SavedChar("decoy backupfile", "EU-PvE", Drive: true)]));
        Write(Path.Combine(sv, "OtherAddon.lua"), "\r\nOtherAddonDB = {\r\n\t[\"chars\"] = {\r\n\t\t[\"decoy otheraddon\"] = {\r\n\t\t\t[\"drive\"] = true,\r\n\t\t},\r\n\t},\r\n}\r\n");
        Write(Path.Combine(sv, "OtherAddon.lua.bak"), "\r\nOtherAddonDB = nil\r\n");
        Write(Path.Combine(sv, "Blizzard_ClientSavedVariables.lua"), "\r\nClientSavedVariables = {\r\n}\r\n");
        Write(Path.Combine(sv, "WuberLab.lua"), "\r\nWuberLabDB = {\r\n\t[\"runs\"] = 3,\r\n}\r\n");
        Write(Path.Combine(accountDir, "SavedVariables.lua"), "\r\n");
        Write(Path.Combine(accountDir, "bindings-cache.wtf"), "bind W MOVEFORWARD\r\n");
        Write(Path.Combine(accountDir, "config-cache.wtf"), "SET autoLootDefault \"1\"\r\n");
        Write(Path.Combine(accountDir, "macros-cache.txt"), "");
        string perChar = Path.Combine(accountDir, "Testrealm One", "Decoy Percharacter");
        Directory.CreateDirectory(Path.Combine(perChar, "SavedVariables"));
        Write(Path.Combine(perChar, "AddOns.txt"), "Wuber: enabled\r\nOtherAddon: enabled\r\n");
        Write(Path.Combine(perChar, "SavedVariables", "Wuber.lua"), SavedLua.Text([new SavedChar("decoy percharacter", "EU-PvE", Drive: true)]));
    }

    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, Utf8NoBom);
    }

    /// <summary>Marks a file, or every file under a folder, read-only.</summary>
    public static void MakeReadOnly(string path)
    {
        if (File.Exists(path)) File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
        else if (Directory.Exists(path))
            foreach (string f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)) File.SetAttributes(f, File.GetAttributes(f) | FileAttributes.ReadOnly);
    }

    /// <summary>
    /// A file of the given length that takes no room on disk (a sparse file where the drive can make one).
    /// Nothing is written into it: the Helper must decide by the size alone.
    /// </summary>
    public static void MakeHugeFile(string path, long length)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using FileStream fs = new(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        bool sparse = false;
        if (OperatingSystem.IsWindows())
        {
            try { sparse = DeviceIoControl(fs.SafeFileHandle, FsctlSetSparse, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero); }
            catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { }
        }
        // Where the drive cannot make a sparse file the room is really taken, so stay just over the Helper's limit.
        fs.SetLength(sparse ? length : Math.Min(length, 51L * 1024 * 1024));
    }

    private const uint FsctlSetSparse = 0x000900C4;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr inBuffer, uint inSize, IntPtr outBuffer, uint outSize, out uint returned, IntPtr overlapped);

    /// <summary>An NTFS junction (no admin rights needed). False when it could not be made.</summary>
    public static bool Junction(string link, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        return Cmd($"mklink /J \"{link}\" \"{target}\"") && Directory.Exists(link);
    }

    /// <summary>A hard link: a second name for the same file. False when it could not be made.</summary>
    public static bool HardLink(string link, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        return Cmd($"mklink /H \"{link}\" \"{target}\"") && File.Exists(link);
    }

    /// <summary>A folder symbolic link. Windows only lets some users make these, so callers must cope with false.</summary>
    public static bool FolderSymlink(string link, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        return Cmd($"mklink /D \"{link}\" \"{target}\"") && Directory.Exists(link);
    }

    /// <summary>Null when junctions and hard links work here; otherwise why the tests that need them are skipped.</summary>
    public static string? WhyLinksUnavailable()
    {
        if (!OperatingSystem.IsWindows()) return "NTFS junctions and hard links exist only on Windows.";
        string probe = Path.Combine(Path.GetTempPath(), "wh-real-probe-" + Guid.NewGuid().ToString("N")[..12]);
        try
        {
            string target = Path.Combine(probe, "target");
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(target, "a.txt"), "a");
            if (!Junction(Path.Combine(probe, "link"), target)) return "This machine refused to make an NTFS junction with mklink /J.";
            if (!HardLink(Path.Combine(probe, "b.txt"), Path.Combine(target, "a.txt"))) return "This machine refused to make a hard link with mklink /H.";
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "The temp folder could not be prepared for the link check."; }
        finally { RemoveTree(probe); }
    }

    private static bool Cmd(string line)
    {
        try
        {
            using Process? p = Process.Start(new ProcessStartInfo("cmd.exe", "/c " + line)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (p is null) return false;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            return p.WaitForExit(15000) && p.ExitCode == 0;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    public void Dispose() => RemoveTree(Root);

    /// <summary>Removes a temp tree: links are removed as links (never followed) and read-only files are unlocked first.</summary>
    private static void RemoveTree(string dir)
    {
        try
        {
            DirectoryInfo info = new(dir);
            if (!info.Exists) return;
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) { info.Delete(); return; }
            foreach (string sub in Directory.GetDirectories(dir)) RemoveTree(sub);
            foreach (string file in Directory.GetFiles(dir))
            {
                try
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            info.Attributes &= ~FileAttributes.ReadOnly;
            info.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>Writes saved files the way the game writes them: tabs, quoted keys, a comma after every value, CRLF.</summary>
public static class SavedLua
{
    public static string Text(IEnumerable<SavedChar> chars, string? accountRuleset = "EU-PvE", string extraRootFields = "", bool charsLast = false)
    {
        StringBuilder sb = new();
        sb.Append("\r\nWuberDB = {\r\n");
        if (accountRuleset is not null) sb.Append("\t[\"ruleset\"] = \"").Append(accountRuleset).Append("\",\r\n");
        if (!charsLast) AppendChars(sb, chars);
        sb.Append(AccountFields);
        sb.Append(extraRootFields);
        if (charsLast) AppendChars(sb, chars);
        sb.Append("}\r\n");
        return sb.ToString();
    }

    private static void AppendChars(StringBuilder sb, IEnumerable<SavedChar> chars)
    {
        sb.Append("\t[\"chars\"] = {\r\n");
        foreach (SavedChar c in chars) sb.Append(Entry(c));
        sb.Append("\t},\r\n");
    }

    /// <summary>One character's table with every per-character setting Wuber 2.6 saves.</summary>
    public static string Entry(SavedChar c)
    {
        StringBuilder sb = new();
        sb.Append("\t\t[\"").Append(c.Key).Append("\"] = {\r\n");
        sb.Append("\t\t\t[\"drive\"] = ").Append(c.Drive ? "true" : "false").Append(",\r\n");
        sb.Append("\t\t\t[\"price\"] = 5000,\r\n\t\t\t[\"service\"] = \"\",\r\n\t\t\t[\"team\"] = 1,\r\n\t\t\t[\"badge\"] = \"\",\r\n");
        if (c.Starter is bool starter) sb.Append("\t\t\t[\"starter\"] = ").Append(starter ? "true" : "false").Append(",\r\n");
        sb.Append("\t\t\t[\"paused\"] = false,\r\n\t\t\t[\"dest\"] = \"\",\r\n\t\t\t[\"destWords\"] = \"\",\r\n\t\t\t[\"caster\"] = \"\",\r\n");
        sb.Append("\t\t\t[\"crew\"] = {\r\n");
        int n = 0;
        foreach (string member in c.Crew ?? [])
        {
            sb.Append("\t\t\t\t{\r\n\t\t\t\t\t[\"name\"] = \"").Append(member).Append("\",\r\n\t\t\t\t\t[\"role\"] = \"helper\",\r\n\t\t\t\t\t[\"app\"] = true,\r\n\t\t\t\t}, -- [").Append(++n).Append("]\r\n");
        }
        sb.Append("\t\t\t},\r\n");
        sb.Append("\t\t\t[\"captain\"] = \"").Append(c.Captain).Append("\",\r\n");
        sb.Append("\t\t\t[\"wizard\"] = false,\r\n\t\t\t[\"alertWindow\"] = false,\r\n");
        if (c.Ruleset is not null) sb.Append("\t\t\t[\"ruleset\"] = \"").Append(c.Ruleset).Append("\",\r\n");
        sb.Append("\t\t\t[\"shiftMinutes\"] = 0,\r\n\t\t\t[\"shiftEndsAt\"] = 0,\r\n\t\t\t[\"raidCardDay\"] = \"\",\r\n\t\t\t[\"forYouDismissed\"] = {\r\n\t\t\t},\r\n");
        sb.Append("\t\t},\r\n");
        return sb.ToString();
    }

    /// <summary>Account-wide values around the characters: other players the addon heard, settings, a ride or two.</summary>
    private const string AccountFields =
        "\t[\"directory\"] = {\r\n\t\t[\"bex harrowgate\"] = {\r\n\t\t\t[\"name\"] = \"Bex Harrowgate\",\r\n\t\t\t[\"lastSeen\"] = 1765000000,\r\n\t\t\t[\"dest\"] = \"Undercity\",\r\n\t\t\t[\"ruleset\"] = \"EU-PvE\",\r\n\t\t},\r\n\t},\r\n" +
        "\t[\"seenDrivers\"] = {\r\n\t\t[\"wyn tallowmere\"] = {\r\n\t\t\t[\"addr\"] = \"Wyn Tallowmere\",\r\n\t\t\t[\"name\"] = \"Wyn Tallowmere\",\r\n\t\t\t[\"at\"] = 1765090000,\r\n\t\t\t[\"ruleset\"] = \"EU-PvE\",\r\n\t\t},\r\n\t},\r\n" +
        "\t[\"serverRuleset\"] = {\r\n\t\t[4411] = \"EU-PvE\",\r\n\t},\r\n\t[\"serverRulesetChosen\"] = {\r\n\t},\r\n" +
        "\t[\"tipsOn\"] = true,\r\n\t[\"tipsSeen\"] = {\r\n\t\t[\"welcome\"] = true,\r\n\t},\r\n\t[\"theme\"] = \"classic\",\r\n\t[\"reduceMotion\"] = false,\r\n" +
        "\t[\"rides\"] = {\r\n\t\t{\r\n\t\t\t[\"driver\"] = \"Wyn Tallowmere\",\r\n\t\t\t[\"at\"] = 1765090100,\r\n\t\t\t[\"paid\"] = 5000,\r\n\t\t\t[\"note\"] = \"quick, \\\"friendly\\\" -- not a comment\",\r\n\t\t}, -- [1]\r\n\t},\r\n";

    /// <summary>Thousands of rides and heard players, the way a saved file grows after months of play.</summary>
    public static string ManyRidesAndPlayers(int rides, int players)
    {
        StringBuilder sb = new();
        sb.Append("\t[\"history\"] = {\r\n");
        for (int i = 1; i <= rides; i++)
        {
            sb.Append("\t\t{\r\n\t\t\t[\"driver\"] = \"Driver Number").Append(Letters(i)).Append("\",\r\n\t\t\t[\"at\"] = ").Append(1760000000 + i * 37)
              .Append(",\r\n\t\t\t[\"paid\"] = ").Append(2500 + i % 9000).Append(",\r\n\t\t\t[\"place\"] = \"Somewhere ").Append(i % 97)
              .Append("\",\r\n\t\t\t[\"stars\"] = ").Append(1 + i % 5).Append(",\r\n\t\t}, -- [").Append(i).Append("]\r\n");
        }
        sb.Append("\t},\r\n\t[\"heard\"] = {\r\n");
        for (int i = 1; i <= players; i++)
        {
            sb.Append("\t\t[\"heard player").Append(Letters(i).ToLowerInvariant()).Append("\"] = {\r\n\t\t\t[\"lastSeen\"] = ").Append(1760000000 + i * 11)
              .Append(",\r\n\t\t\t[\"line\"] = [[WTS summons, whisper me]],\r\n\t\t},\r\n");
        }
        sb.Append("\t},\r\n");
        return sb.ToString();
    }

    // Names are letters only, so a counter is spelled with letters.
    private static string Letters(int n)
    {
        StringBuilder sb = new();
        do { sb.Append((char)('a' + n % 26)); n /= 26; } while (n > 0);
        return sb.ToString();
    }
}

/// <summary>What a window should show for one character.</summary>
/// <param name="Realm">A realm type the list carries, "unknown" when the game named none, or one the list does not carry.</param>
public sealed record Expected(string Name, string Realm, bool Driver = false, bool ListMe = true);

/// <summary>A game folder plus what the Helper should make of it.</summary>
public sealed class RealFolderScenario(WtfTree tree, IReadOnlyList<Expected> expected, int savedFiles, int readableFiles) : IDisposable
{
    public WtfTree Tree { get; } = tree;
    public IReadOnlyList<Expected> Characters { get; } = expected;
    /// <summary>Saved files found (one per physical file).</summary>
    public int SavedFiles { get; } = savedFiles;
    /// <summary>How many of them can be read.</summary>
    public int ReadableFiles { get; } = readableFiles;
    public void Dispose() => Tree.Dispose();
}

/// <summary>The game folders the Helper is tested against. All names, accounts and realms are invented.</summary>
public static class RealFolderScenarios
{
    private static readonly DateTime Earlier = new(2026, 11, 20, 18, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Later = new(2026, 12, 10, 21, 30, 0, DateTimeKind.Utc);

    /// <summary>
    /// Two subscriptions on one login (numbered folders) and an older named account, on a second drive in a folder
    /// with spaces and an accent. Realm types of both regions, one this Helper does not know, a character with
    /// "List me" off, a crew helper, and a character the game named no realm for in each account.
    /// </summary>
    public static RealFolderScenario SeveralAccounts()
    {
        WtfTree t = new(@"Spiele & Jeux é\World of Warcraft");
        t.Account("12345#1", SavedLua.Text([
            new SavedChar("ivo brightwater", "EU-PvE", Drive: true, Crew: ["Nia O'Dell"]),
            new SavedChar("lena duskmoor"),
        ]), Earlier);
        t.Account("12345#2", SavedLua.Text([
            new SavedChar("oren ashfield", "US-PvP", Drive: true),
            new SavedChar("tamsin reedhollow"),
            new SavedChar("kael ironbrook", "US-HC", Starter: false),
        ], accountRuleset: null), Later);
        t.Account("OLDACCOUNT", SavedLua.Text([
            new SavedChar("mara stillwind", "EU-RP"),
            new SavedChar("pell rowan", "EU-RPPvP"),
            new SavedChar("wren ashdown", "EU-Seasonal"),
            new SavedChar("nia o'dell", "EU-PvE", Captain: "Ivo Brightwater"),
        ], accountRuleset: "EU-RP"), Earlier);
        // A stray folder some tools leave beside the accounts: not an account.
        Directory.CreateDirectory(Path.Combine(t.AccountRoot, "SavedVariables"));
        return new RealFolderScenario(t, [
            new("ivo brightwater", "EU-PvE", Driver: true),
            new("lena duskmoor", "unknown"),
            new("oren ashfield", "US-PvP", Driver: true),
            new("tamsin reedhollow", "unknown"),
            new("kael ironbrook", "US-HC", ListMe: false),
            new("mara stillwind", "EU-RP"),
            new("pell rowan", "EU-RPPvP"),
            new("wren ashdown", "EU-Seasonal"),
            new("nia o'dell", "EU-PvE"),
        ], savedFiles: 3, readableFiles: 3);
    }

    /// <summary>
    /// A multiboxer's folders: two numbered accounts are junctions to one shared folder, a third account shares
    /// only its SavedVariables folder, a fourth has a hard link to the shared file, a fifth junction points at a
    /// folder that is gone, and one account keeps its own file.
    /// </summary>
    public static RealFolderScenario Junctions()
    {
        WtfTree t = new();
        string shared = Path.Combine(t.Root, "Shared WoW settings", "Account");
        t.FillAccountFolder(shared, Encoding.UTF8.GetBytes(SavedLua.Text([
            new SavedChar("ivo brightwater", "EU-PvE", Drive: true),
            new SavedChar("lena duskmoor"),
        ])), Earlier);
        Directory.CreateDirectory(t.AccountRoot);
        Assert.True(WtfTree.Junction(t.AccountDir("12345#1"), shared));
        Assert.True(WtfTree.Junction(t.AccountDir("12345#2"), shared));
        Directory.CreateDirectory(t.AccountDir("SVSHARED"));
        Assert.True(WtfTree.Junction(Path.Combine(t.AccountDir("SVSHARED"), "SavedVariables"), Path.Combine(shared, "SavedVariables")));
        Assert.True(WtfTree.HardLink(t.SavedFile("HARDLINK"), Path.Combine(shared, "SavedVariables", "Wuber.lua")));
        string gone = Path.Combine(t.Root, "Gone");
        Directory.CreateDirectory(gone);
        Assert.True(WtfTree.Junction(t.AccountDir("BROKEN"), gone));
        Directory.Delete(gone);
        t.Account("OWNFILES", SavedLua.Text([new SavedChar("oren ashfield", "US-PvP", Drive: true)]), Later);
        return new RealFolderScenario(t, [
            new("ivo brightwater", "EU-PvE", Driver: true),
            new("lena duskmoor", "unknown"),
            new("oren ashfield", "US-PvP", Driver: true),
        ], savedFiles: 2, readableFiles: 2);
    }

    /// <summary>
    /// An account folder that was copied to a second account to carry the settings over, long ago. The copy still
    /// holds the first account's characters as they were then (no realm type yet), and was written last.
    /// </summary>
    public static RealFolderScenario CopiedAccount()
    {
        WtfTree t = new();
        t.Account("FIRST", SavedLua.Text([
            new SavedChar("ivo brightwater", "EU-PvE", Drive: true),
            new SavedChar("lena duskmoor", "EU-PvP"),
        ]), Earlier);
        t.Account("SECOND", SavedLua.Text([
            new SavedChar("ivo brightwater", null, Drive: true),
            new SavedChar("lena duskmoor"),
            new SavedChar("juna marrowick", "US-PvE", Drive: true),
        ], accountRuleset: "US-PvE"), Later);
        return new RealFolderScenario(t, [
            new("ivo brightwater", "EU-PvE", Driver: true),
            new("lena duskmoor", "EU-PvP"),
            new("juna marrowick", "US-PvE", Driver: true),
        ], savedFiles: 2, readableFiles: 2);
    }

    /// <summary>
    /// Values the addon would not write but a file can still hold (hand edits, a crash, another tool), and things
    /// that are simply missing: a cut-off file, an empty one, one with no Wuber data, a byte order mark from an
    /// editor, an account folder with no saved files at all, and a folder where the file should be.
    /// </summary>
    public static RealFolderScenario OddAndMissingValues()
    {
        WtfTree t = new();
        t.Account("ODD",
            "\r\nWuberDB = {\r\n" +
            "\t[\"ruleset\"] = 7,\r\n" +
            "\t[\"chars\"] = {\r\n" +
            "\t\t[\"sela dawnmere\"] = {\r\n\t\t\t[\"ruleset\"] = \"EU-PvE\",\r\n\t\t\t[\"starter\"] = true,\r\n\t\t\t[\"drive\"] = true,\r\n\t\t\t[\"price\"] = -nan(ind),\r\n\t\t\t[\"rank\"] = {\r\n\t\t\t\t[\"n\"] = 1.#INF,\r\n\t\t\t},\r\n\t\t},\r\n" +
            "\t\t[\"theo quillfen\"] = {\r\n\t\t\t[\"ruleset\"] = \"\",\r\n\t\t\t[\"starter\"] = \"yes\",\r\n\t\t\t[\"drive\"] = 1,\r\n\t\t},\r\n" +
            "\t\t[\"brin oakenshade\"] = {\r\n\t\t\t[\"ruleset\"] = \"  EU-HC \",\r\n\t\t\t[\"crew\"] = \"nobody\",\r\n\t\t\t[\"captain\"] = 0,\r\n\t\t},\r\n" +
            "\t\t[\"corin vale-ashby\"] = {\r\n\t\t},\r\n" +
            "\t\t[\"élise marchand\"] = {\r\n\t\t\t[\"ruleset\"] = \"EU-PvP\",\r\n\t\t\t[\"drive\"] = false,\r\n\t\t},\r\n" +
            "\t\t[\"?\"] = {\r\n\t\t\t[\"drive\"] = true,\r\n\t\t},\r\n" +
            "\t\t[\"bankalt\"] = {\r\n\t\t\t[\"drive\"] = true,\r\n\t\t},\r\n" +
            "\t\t[\"three word name\"] = {\r\n\t\t\t[\"drive\"] = true,\r\n\t\t},\r\n" +
            "\t\t[\"rhea coldspring\"] = true,\r\n" +
            "\t\t[\"\"] = {\r\n\t\t},\r\n" +
            "\t\t{\r\n\t\t\t[\"drive\"] = true,\r\n\t\t}, -- [1]\r\n" +
            "\t},\r\n" +
            "\t[\"seenDrivers\"] = \"none\",\r\n\t[\"feedback\"] = 5,\r\n\t[\"directory\"] = nil,\r\n" +
            "}\r\nWuberOtherGlobal = nil\r\n");
        // Saved again from an editor that puts a byte order mark first.
        t.AccountBytes("EDITED", [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(SavedLua.Text([new SavedChar("dara fennick", "EU-PvE", Drive: true)]))]);
        t.AccountBytes("EMPTYFILE", []);
        string whole = SavedLua.Text([new SavedChar("lost afterthecut", "EU-PvE", Drive: true)], charsLast: true);
        t.AccountBytes("CUTOFF", Encoding.UTF8.GetBytes(whole[..(whole.Length / 2)]));
        t.Account("NODATA", "\r\nWuberDB = nil\r\nWuberCharDB = {\r\n\t[\"chars\"] = {\r\n\t\t[\"decoy otherglobal\"] = {\r\n\t\t},\r\n\t},\r\n}\r\n");
        // An account that never ran with addons on, and one where a folder sits where the file should be.
        Directory.CreateDirectory(t.AccountDir("NOSAVEDFILES"));
        WtfTree.Write(Path.Combine(t.AccountDir("NOSAVEDFILES"), "config-cache.wtf"), "SET autoLootDefault \"1\"\r\n");
        Directory.CreateDirectory(t.SavedFile("FOLDERINSTEAD"));
        return new RealFolderScenario(t, [
            new("sela dawnmere", "EU-PvE", Driver: true),
            new("theo quillfen", "unknown"),
            new("brin oakenshade", "EU-HC"),
            new("corin vale-ashby", "unknown"),
            new("élise marchand", "EU-PvP"),
            new("dara fennick", "EU-PvE", Driver: true),
        ], savedFiles: 5, readableFiles: 4);
    }

    /// <summary>
    /// Saved files from older Wuber versions: characters with only the first few settings (no "List me", no realm
    /// type, no crew), a name written with capitals, and a file from before characters were saved at all.
    /// </summary>
    public static RealFolderScenario OldWuberFiles()
    {
        WtfTree t = new(wuberVersion: "2.6.4");
        t.Account("VETERAN",
            "\r\nWuberDB = {\r\n" +
            "\t[\"ruleset\"] = \"EU-PvE\",\r\n" +
            "\t[\"version\"] = \"2.0.1\",\r\n" +
            "\t[\"chars\"] = {\r\n" +
            "\t\t[\"garrick holloway\"] = {\r\n\t\t\t[\"drive\"] = true,\r\n\t\t\t[\"price\"] = 5000,\r\n\t\t\t[\"service\"] = \"\",\r\n\t\t\t[\"team\"] = 2,\r\n\t\t},\r\n" +
            "\t\t[\"Wren Calloway\"] = {\r\n\t\t\t[\"drive\"] = false,\r\n\t\t\t[\"price\"] = 2500,\r\n\t\t\t[\"team\"] = 1,\r\n\t\t},\r\n" +
            "\t},\r\n" +
            "\t[\"online\"] = false,\r\n\t[\"blocklist\"] = {\r\n\t\t\"Rude Person\", -- [1]\r\n\t},\r\n" +
            "}\r\nRitualRidesDB = {\r\n\t[\"imported\"] = true,\r\n}\r\n", Earlier);
        t.Account("BEFORECHARS",
            "\r\nWuberDB = {\r\n\t[\"price\"] = 5000,\r\n\t[\"service\"] = \"\",\r\n\t[\"minimap\"] = {\r\n\t\t[\"hide\"] = false,\r\n\t},\r\n}\r\n", Earlier);
        // The same character again, saved by today's version in lower case: one character, not two.
        t.Account("TODAY", SavedLua.Text([
            new SavedChar("wren calloway", "EU-PvE"),
            new SavedChar("isolde merriweather", "EU-PvE", Drive: true),
        ]), Later);
        return new RealFolderScenario(t, [
            new("garrick holloway", "unknown", Driver: true),
            new("wren calloway", "EU-PvE"),
            new("isolde merriweather", "EU-PvE", Driver: true),
        ], savedFiles: 3, readableFiles: 3);
    }

    /// <summary>
    /// Months of play: a saved file of several megabytes with the characters at the very end, an account whose
    /// saved file is over the Helper's size limit, and other addons' files far bigger than that beside them.
    /// </summary>
    public static RealFolderScenario VeryLargeFiles()
    {
        WtfTree t = new();
        t.Account("LONGTIME", SavedLua.Text([
            new SavedChar("ivo brightwater", "EU-PvE", Drive: true),
            new SavedChar("lena duskmoor"),
        ], extraRootFields: SavedLua.ManyRidesAndPlayers(rides: 20000, players: 12000), charsLast: true), Later);
        t.Account("TOOBIG", SavedLua.Text([new SavedChar("never read", "EU-PvE", Drive: true)]), Earlier);
        WtfTree.MakeHugeFile(t.SavedFile("TOOBIG"), 51L * 1024 * 1024);
        foreach (string account in new[] { "LONGTIME", "TOOBIG" })
        {
            WtfTree.MakeHugeFile(Path.Combine(t.AccountDir(account), "SavedVariables", "OtherAddon.lua"), 300L * 1024 * 1024);
            WtfTree.MakeHugeFile(Path.Combine(t.AccountDir(account), "SavedVariables", "Wuber.lua.bak"), 80L * 1024 * 1024);
        }
        return new RealFolderScenario(t, [
            new("ivo brightwater", "EU-PvE", Driver: true),
            new("lena duskmoor", "unknown"),
        ], savedFiles: 2, readableFiles: 1);
    }

    /// <summary>
    /// A player who locked their settings: every file under WTF is read-only, and so are the Helper's own two
    /// files in the AddOns folder, left from an earlier copy of the game folder.
    /// </summary>
    public static RealFolderScenario ReadOnlyFiles()
    {
        WtfTree t = new();
        t.Account("LOCKED", SavedLua.Text([
            new SavedChar("ivo brightwater", "EU-PvE", Drive: true),
            new SavedChar("lena duskmoor", "EU-PvE"),
        ]), Earlier);
        t.Account("LOCKEDTOO", SavedLua.Text([new SavedChar("oren ashfield", "EU-PvE", Drive: true)]), Later);
        string helper = Path.GetDirectoryName(t.HelperDataFile)!;
        WtfTree.Write(t.HelperDataFile, OldHelperData);
        WtfTree.Write(Path.Combine(helper, "WuberHelper.toc"), "## Interface: 16001\n## Title: Wuber Helper data\nData.lua\n");
        WtfTree.MakeReadOnly(Path.Combine(t.Client, "WTF"));
        WtfTree.MakeReadOnly(helper);
        return new RealFolderScenario(t, [
            new("ivo brightwater", "EU-PvE", Driver: true),
            new("lena duskmoor", "EU-PvE"),
            new("oren ashfield", "EU-PvE", Driver: true),
        ], savedFiles: 2, readableFiles: 2);
    }

    public const string OldHelperData = "-- Written by the Wuber Helper. Data only. Safe to delete.\nWuberHelperData = { v = 1, made = 1, checked = 1,\n}\n";
}

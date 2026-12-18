using System.Text;
using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Core.Tests;

/// <summary>Helper 1.1.4: the Helper runs for days in the tray, so the work it repeats must stay cheap.</summary>
public sealed class LongRunTests
{
    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wh-long-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void SavedFileCache_ReadsAFileAgainOnlyWhenItChanged()
    {
        string dir = TempDir();
        try
        {
            string path = Path.Combine(dir, "Wuber.lua");
            File.WriteAllText(path, "WuberDB = {}");
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc));
            int reads = 0;
            var cache = new SavedFileCache(p => { reads++; return SavedFileReadResult.Fail("read " + reads); });

            SavedFileReadResult first = cache.Read(path);
            SavedFileReadResult again = cache.Read(path);
            Assert.Equal(1, reads);
            Assert.Same(first, again);

            // The game saves at logout: a new time (and here a new size) means a new read.
            File.WriteAllText(path, "WuberDB = { [\"chars\"] = {} }");
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 12, 1, 11, 0, 0, DateTimeKind.Utc));
            Assert.Equal("read 2", cache.Read(path).Error);

            // Same size, new time: read again too.
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc));
            Assert.Equal("read 3", cache.Read(path).Error);
            Assert.Equal("read 3", cache.Read(path).Error);

            // A file that went away is not kept, and is read again (and fails) when asked for.
            File.Delete(path);
            cache.Read(path);
            Assert.Equal(4, reads);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void SavedFileCache_KeepOnly_ForgetsFilesThatAreNoLongerThere()
    {
        string dir = TempDir();
        try
        {
            string a = Path.Combine(dir, "a.lua"), b = Path.Combine(dir, "b.lua");
            File.WriteAllText(a, "a");
            File.WriteAllText(b, "b");
            int reads = 0;
            var cache = new SavedFileCache(p => { reads++; return SavedFileReadResult.Fail(p); });
            cache.Read(a);
            cache.Read(b);
            cache.KeepOnly([a]);
            cache.Read(a);
            Assert.Equal(2, reads);
            cache.Read(b);
            Assert.Equal(3, reads);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void GameProcess_ListsRunningProgramsByName()
    {
        IReadOnlyList<string> names = GameProcess.RunningProcessNames();
        string me = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
        Assert.Contains(me, names, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(names, n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        Assert.True(GameProcess.IsGameName("Wow"));
        Assert.False(GameProcess.IsGameName("WowUp"));
    }

    [Fact]
    public void SavedFileWatcher_AfterAWatcherError_CountsTheFilesAsChanged()
    {
        string dir = TempDir();
        try
        {
            string path = Path.Combine(dir, "Wuber.lua");
            File.WriteAllText(path, "WuberDB = {}");
            using var watcher = new SavedFileWatcher([path], settleMilliseconds: 50);
            using var changed = new ManualResetEventSlim();
            string? seen = null;
            watcher.FileChanged += p => { seen = p; changed.Set(); };

            watcher.SimulateErrorForTests();

            Assert.True(changed.Wait(TimeSpan.FromSeconds(5)), "a watcher error must count the watched files as changed");
            Assert.Equal(Path.GetFullPath(path), seen, StringComparer.OrdinalIgnoreCase);

            // And the watcher still works afterwards.
            changed.Reset();
            File.AppendAllText(path, " ");
            Assert.True(changed.Wait(TimeSpan.FromSeconds(5)), "the watcher must still see changes after an error");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void SendLog_ReadLastLine_IsTheNewestEntry()
    {
        string dir = TempDir();
        try
        {
            var log = new SendLog(Path.Combine(dir, "sent.log"));
            Assert.Null(log.ReadLastLine());
            string big = "{\"chars\":[\"" + new string('x', 15000) + "\"]}";
            var start = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);
            for (int i = 0; i < 12; i++) log.Append(start.AddMinutes(i), 200, i % 2 == 0 ? big : "{\"n\":" + i + "}");
            Assert.Equal(log.ReadLines()[^1], log.ReadLastLine());
            log.Append(start.AddMinutes(30), 200, big);
            Assert.Equal(log.ReadLines()[^1], log.ReadLastLine());
            Assert.StartsWith("2026-12-18T10:30:00Z\t200\t", log.ReadLastLine(), StringComparison.Ordinal);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

using Xunit;

namespace WuberHelper.Core.Tests;

public sealed class SavedFileWatcherTests : IDisposable
{
    private readonly string _tempDir;

    public SavedFileWatcherTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "wh-watch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task TwoWritesInsideTwoSeconds_ReportOneChange()
    {
        string target = Path.Combine(_tempDir, "Wuber.lua");
        File.WriteAllText(target, "WuberDB = {}\n");

        int count = 0;
        TaskCompletionSource<string> first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using SavedFileWatcher watcher = new([target], settleMilliseconds: 2000);
        watcher.FileChanged += path =>
        {
            Interlocked.Increment(ref count);
            first.TrySetResult(path);
        };

        File.WriteAllText(target, "WuberDB = { v = 1 }\n");
        await Task.Delay(100);
        File.WriteAllText(target, "WuberDB = { v = 2 }\n");

        string changed = await first.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(800);

        Assert.Equal(Path.GetFullPath(target), changed);
        Assert.Equal(1, Volatile.Read(ref count));
    }

    [Fact]
    public async Task AtomicRenameSave_ReportsOneChange()
    {
        string target = Path.Combine(_tempDir, "Wuber.lua");
        string temp = Path.Combine(_tempDir, "Wuber.lua.tmp");
        File.WriteAllText(target, "WuberDB = {}\n");

        int count = 0;
        TaskCompletionSource<string> notified = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using SavedFileWatcher watcher = new([target], settleMilliseconds: 300);
        watcher.FileChanged += path =>
        {
            Interlocked.Increment(ref count);
            notified.TrySetResult(path);
        };

        File.WriteAllText(temp, "WuberDB = { v = 3 }\n");
        File.Move(temp, target, overwrite: true);

        string changed = await notified.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(450);

        Assert.Equal(Path.GetFullPath(target), changed);
        Assert.Equal(1, Volatile.Read(ref count));
    }
}

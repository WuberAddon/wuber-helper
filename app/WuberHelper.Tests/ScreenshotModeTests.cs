using System.Text.RegularExpressions;
using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Tests;

// The website picture is made by WuberHelper.exe --screenshot: it shows only made-up names and reads nothing on the PC.
[Collection("Windows")]
public sealed class ScreenshotModeTests
{
    private static void RunSta(Action action)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            Application.EnableVisualStyles();
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "app", "WuberHelper.sln"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate the repository root.");
    }

    [Fact]
    public void SampleEngine_HoldsNoGameFolderSavedFileOrSettingsPath()
    {
        var engine = new ScreenshotMode.SampleEngine("2.9.0");
        Assert.True(engine.GameInfo.Found);
        Assert.Null(engine.GameInfo.ClientFolder);
        Assert.Empty(engine.GameInfo.SavedFiles);
        Assert.Null(engine.Settings.GameFolder);
        Assert.Empty(engine.ReadSnapshots());
        Assert.All(engine.Settings.Characters, c => Assert.Contains(c.Name, ScreenshotMode.SampleNames));
    }

    [Fact]
    public void Screenshot_ShowsOnlySampleNames_AndLeavesTheRealSettingsAlone()
    {
        string settingsPath = HelperSettings.DefaultPath;
        DateTime? before = File.Exists(settingsPath) ? File.GetLastWriteTimeUtc(settingsPath) : null;
        RunSta(() =>
        {
            var engine = new ScreenshotMode.SampleEngine("2.9.0");
            using var window = new MainWindow(engine, new NoStartup()) { AllowClose = true };
            window.StartPosition = FormStartPosition.Manual;
            window.Location = new Point(-20000, -20000);
            window.ShowInTaskbar = false;
            window.Show();
            Application.DoEvents();
            var shown = window.ShownRows.Select(r => r.Name.ToLowerInvariant()).ToList();
            Assert.Equal(ScreenshotMode.SampleNames, shown);
            Assert.Contains("Wuber 2.9.0 found", AllText(window));
            window.Close();

            using Bitmap bmp = ScreenshotMode.Render(new ScreenshotMode.SampleEngine("2.9.0"), out int _);
            Assert.True(bmp.Width > 400 && bmp.Height > 400);
        });
        DateTime? after = File.Exists(settingsPath) ? File.GetLastWriteTimeUtc(settingsPath) : null;
        Assert.Equal(before, after);
    }

    // The code behind the picture must not reach the real game folder, settings, saved files or send log.
    [Fact]
    public void ScreenshotSource_ReadsNoRealFiles()
    {
        string src = File.ReadAllText(Path.Combine(FindRepoRoot(), "app", "WuberHelper", "ScreenshotMode.cs"));
        string code = Regex.Replace(src, @"^\s*///.*$|//.*$", string.Empty, RegexOptions.Multiline);
        foreach (string banned in new[] { "GameFolders", "SavedFileReader", "SavedFileWatcher", "SavedFileCache", "HelperSettings.Load", "HelperSettings.DefaultPath", "SendLog", "HelperEngine", "TrayApp", "File.Read", "File.Open", "Directory.Get", "Directory.Enumerate", "Registry", "HttpClient", "ListClient", "Environment.GetFolderPath" })
            Assert.False(Regex.IsMatch(code, @"\b" + Regex.Escape(banned) + @"\b"), $"ScreenshotMode.cs uses {banned}");
    }

    // Every release makes the website picture: the release steps and the release workflow both run --screenshot.
    [Fact]
    public void ReleaseSteps_MakeTheWebsitePicture()
    {
        string root = FindRepoRoot();
        string steps = File.ReadAllText(Path.Combine(root, "RELEASE.md"));
        Assert.Contains("--screenshot", steps, StringComparison.Ordinal);
        Assert.Contains("site/assets/img/helper-window.webp", steps, StringComparison.Ordinal);
        string workflow = File.ReadAllText(Path.Combine(root, ".github", "workflows", "release.yml"));
        Assert.Contains("'--screenshot'", workflow, StringComparison.Ordinal);
    }

    private static string AllText(Control root)
    {
        var parts = new List<string> { root.Text };
        foreach (Control c in root.Controls) parts.Add(AllText(c));
        return string.Join("\n", parts);
    }

    private sealed class NoStartup : IStartupRegistry
    {
        public bool IsEnabled() => false;
        public void SetEnabled(bool enabled) { }
    }
}

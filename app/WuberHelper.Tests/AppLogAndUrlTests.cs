using WuberHelper;
using Xunit;

namespace WuberHelper.Tests;

public sealed class AppLogAndUrlTests
{
    [Fact]
    public void Program_LogUnhandledError_RedactsUserAndAccountPaths()
    {
        string temp = Path.Combine(Path.GetTempPath(), "wuber-errlog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        string logPath = Path.Combine(temp, "error.log");
        try
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string wtfPath = Path.Combine(temp, "WTF", "Account", "SAMPLEACC99", "SavedVariables", "Wuber.lua");
            string msg = $"Failed reading '{localApp}\\WuberHelper\\settings.json', '{profile}\\Desktop\\notes.txt', and '{wtfPath}'";

            Program.LogUnhandledError("UI", new IOException(msg), logPath);

            string text = File.ReadAllText(logPath);
            Assert.DoesNotContain("SAMPLEACC99", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(@"WTF\Account\<account>", text, StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(localApp))
                Assert.DoesNotContain(localApp, text, StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(profile))
                Assert.DoesNotContain(profile, text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public void MainWindow_FormatSendLogLines_MasksLegacyInstallId()
    {
        string installId = "abcdef0123456789abcdef0123456789";
        string formatted = MainWindow.FormatSendLogLines([
            $$$"""2026-12-21T00:00:00Z	200	{"v":1,"install":"{{{installId}}}","chars":[]}"""
        ]);

        Assert.DoesNotContain(installId, formatted, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"install\":\"<redacted>\"", formatted, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://wuber.io/helper/", true, "https://wuber.io/helper/")]
    [InlineData("https://helper.wuber.io/download", true, "https://helper.wuber.io/download")]
    [InlineData("http://wuber.io/helper/", false, "")]
    [InlineData("https://example.com/helper/", false, "")]
    [InlineData("https://wuber.io:8443/helper/", false, "")]
    [InlineData("https://wuber.io/helper/\n", false, "")]
    public void TrayApp_TryResolveAllowedUrl_ValidatesAndCanonicalizes(string input, bool expectedOk, string expectedCanonical)
    {
        bool ok = TrayApp.TryResolveAllowedUrl(input, out string canonical);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedCanonical, canonical);
    }

    [Fact]
    public void TrayApp_TryResolveAllowedUrl_RejectsUserInfo()
    {
        string withUserInfo = "https://" + "acct:pw" + "@" + "wuber.io/helper/";
        Assert.False(TrayApp.TryResolveAllowedUrl(withUserInfo, out string canonical));
        Assert.Equal(string.Empty, canonical);
    }
}

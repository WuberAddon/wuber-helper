using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Xunit;

namespace WuberHelper.Core.Tests;

public sealed class BuildAndDocsTests
{
    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "app", "WuberHelper.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root containing app/WuberHelper.sln.");
    }

    private static string ResolveDotnetExe()
    {
        string runtimeDir = RuntimeEnvironment.GetRuntimeDirectory();
        DirectoryInfo? dir = new(runtimeDir);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "dotnet.exe");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        return "dotnet";
    }

    [Fact]
    public void DownloadMd_ListsFourSentThings_MatchesServiceNumbers_NoInternalText()
    {
        string root = FindRepoRoot();
        string path = Path.Combine(root, "app", "DOWNLOAD.md");
        string serviceReadmePath = Path.Combine(root, "service", "README.md");
        Assert.True(File.Exists(path), $"Missing {path}");
        Assert.True(File.Exists(serviceReadmePath), $"Missing {serviceReadmePath}");
        string text = File.ReadAllText(path);
        string serviceText = File.ReadAllText(serviceReadmePath);

        Assert.Contains("ticked", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("unticked", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("already on the list", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("install number", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("15 minutes", text, StringComparison.Ordinal);
        Assert.Contains("5 minutes", text, StringComparison.Ordinal);
        Assert.Contains("30 days", text, StringComparison.Ordinal);
        Assert.Contains("15 minutes", serviceText, StringComparison.Ordinal);
        Assert.Contains("5 minutes", serviceText, StringComparison.Ordinal);
        Assert.Contains("30 days", serviceText, StringComparison.Ordinal);
        Assert.Contains("Get-FileHash", text, StringComparison.Ordinal);
        Assert.Contains("gh attestation verify", text, StringComparison.Ordinal);

        Assert.Contains("account folder", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("gold", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("rides", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("notes", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("blocks", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("favourites", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("chat", text, StringComparison.OrdinalIgnoreCase);

        Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("e-mail", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("email", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("IP address", text, StringComparison.OrdinalIgnoreCase);

        Assert.DoesNotContain("F:/", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"F:\", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"C:\Users", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("A2d", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PR #", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("job ", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("!", text, StringComparison.Ordinal);
        Assert.False(Regex.IsMatch(text, @"\bfree\b", RegexOptions.IgnoreCase), "DOWNLOAD.md must not call Wuber 'free'.");
    }

    [Fact]
    public void ReleaseWorkflow_TagOnly_HasRequiredPermissionsAndDraftRelease()
    {
        string path = Path.Combine(FindRepoRoot(), ".github", "workflows", "release.yml");
        Assert.True(File.Exists(path), $"Missing {path}");
        string yml = File.ReadAllText(path);

        Assert.Contains("tags:", yml, StringComparison.Ordinal);
        Assert.Contains("v*", yml, StringComparison.Ordinal);
        Assert.Contains("contents: write", yml, StringComparison.Ordinal);
        Assert.Contains("id-token: write", yml, StringComparison.Ordinal);
        Assert.Contains("attestations: write", yml, StringComparison.Ordinal);
        Assert.Contains("actions/attest-build-provenance", yml, StringComparison.Ordinal);
        Assert.Contains("dotnet publish", yml, StringComparison.Ordinal);
        Assert.Contains("gh release create", yml, StringComparison.Ordinal);
        Assert.Contains("--draft", yml, StringComparison.Ordinal);
    }

    [Fact]
    public void CodeSigningAndReadmeTxt_HaveExpectedContent()
    {
        string root = FindRepoRoot();
        string signingPath = Path.Combine(root, "CODE_SIGNING.md");
        Assert.True(File.Exists(signingPath), $"Missing {signingPath}");
        Assert.Equal("Not signed yet. When it is, this page will say by whom.", File.ReadAllText(signingPath).Trim());

        string readmePath = Path.Combine(root, "app", "README.txt");
        Assert.True(File.Exists(readmePath), $"Missing {readmePath}");
        string[] lines = File.ReadAllLines(readmePath).Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
        Assert.Equal(5, lines.Length);
        string joined = string.Join("\n", lines);
        Assert.Contains("https://wuber.io/", joined, StringComparison.Ordinal);
        Assert.Contains("GPL-3.0", joined, StringComparison.Ordinal);
        Assert.Contains("https://github.com/WuberAddon/wuber-helper", joined, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PublishSingleFile_ProducesExe_AndVersionFlagPrintsVersionAndExitsZero()
    {
        string root = FindRepoRoot();
        string csproj = Path.Combine(root, "app", "WuberHelper", "WuberHelper.csproj");
        string outDir = Path.Combine(Path.GetTempPath(), "wh-pub-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outDir);
        string dotnet = ResolveDotnetExe();

        try
        {
            var pubPsi = new ProcessStartInfo(
                dotnet,
                $"publish \"{csproj}\" -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o \"{outDir}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using Process pub = Process.Start(pubPsi)!;
            Task<string> pubOutTask = pub.StandardOutput.ReadToEndAsync();
            Task<string> pubErrTask = pub.StandardError.ReadToEndAsync();
            await pub.WaitForExitAsync();
            string pubOut = await pubOutTask;
            string pubErr = await pubErrTask;
            Assert.True(pub.ExitCode == 0, $"dotnet publish failed ({pub.ExitCode}): {pubOut}\n{pubErr}");

            string exe = Path.Combine(outDir, "WuberHelper.exe");
            Assert.True(File.Exists(exe), $"Expected published exe at {exe}");

            var verPsi = new ProcessStartInfo(exe, "--version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using Process ver = Process.Start(verPsi)!;
            Task<string> verOutTask = ver.StandardOutput.ReadToEndAsync();
            Task<string> verErrTask = ver.StandardError.ReadToEndAsync();
            bool exited = ver.WaitForExit(15000);
            if (!exited)
            {
                ver.Kill(entireProcessTree: true);
                ver.WaitForExit(5000);
            }
            Assert.True(exited, "WuberHelper.exe --version timed out (launched tray/window instead of exiting).");
            string verOut = await verOutTask;
            string verErr = await verErrTask;
            Assert.True(ver.ExitCode == 0, $"--version exited {ver.ExitCode}: {verErr}");
            Assert.Equal("1.0.0", verOut.Trim());
        }
        finally
        {
            if (Directory.Exists(outDir))
            {
                Directory.Delete(outDir, true);
            }
        }
    }
}

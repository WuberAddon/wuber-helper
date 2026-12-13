using System.Buffers.Binary;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace WuberHelper.Core.Tests;

public sealed class StorePackageTests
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

    private static (int Width, int Height) ReadPngDimensions(string path)
    {
        byte[] header = new byte[24];
        using FileStream fs = File.OpenRead(path);
        int read = fs.Read(header, 0, header.Length);
        Assert.Equal(24, read);
        byte[] pngSig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        Assert.Equal(pngSig, header[..8]);
        int width = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(16, 4));
        int height = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(20, 4));
        return (width, height);
    }

    [Fact]
    public void AppxManifest_HasExactStoreIdentityAndCapabilities()
    {
        string path = Path.Combine(FindRepoRoot(), "app", "msix", "AppxManifest.xml");
        Assert.True(File.Exists(path), $"Missing {path}");

        XDocument doc = XDocument.Load(path);
        XNamespace pkgNs = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
        XNamespace uapNs = "http://schemas.microsoft.com/appx/manifest/uap/windows10";
        XNamespace rescapNs = "http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities";
        XNamespace desktopNs = "http://schemas.microsoft.com/appx/manifest/desktop/windows10";

        XElement? root = doc.Root;
        Assert.NotNull(root);

        XElement? identity = root.Element(pkgNs + "Identity");
        Assert.NotNull(identity);
        Assert.Equal("Wuber.WuberHelper", identity.Attribute("Name")?.Value);
        Assert.Equal("CN=A61F6DEB-3EBD-4BA3-9A4A-D492B002AD84", identity.Attribute("Publisher")?.Value);
        Assert.Equal("x64", identity.Attribute("ProcessorArchitecture")?.Value);

        XElement? props = root.Element(pkgNs + "Properties");
        Assert.NotNull(props);
        Assert.Equal("Wuber Helper", props.Element(pkgNs + "DisplayName")?.Value);
        Assert.Equal("Wuber", props.Element(pkgNs + "PublisherDisplayName")?.Value);
        Assert.Equal(@"Assets\StoreLogo.png", props.Element(pkgNs + "Logo")?.Value);

        XElement? tdf = root.Element(pkgNs + "Dependencies")?.Element(pkgNs + "TargetDeviceFamily");
        Assert.NotNull(tdf);
        Assert.Equal("Windows.Desktop", tdf.Attribute("Name")?.Value);
        Assert.Equal("10.0.17763.0", tdf.Attribute("MinVersion")?.Value);

        XElement? runFullTrust = root.Element(pkgNs + "Capabilities")?
            .Elements(rescapNs + "Capability")
            .FirstOrDefault(e => e.Attribute("Name")?.Value == "runFullTrust");
        Assert.NotNull(runFullTrust);

        XElement? app = root.Element(pkgNs + "Applications")?.Element(pkgNs + "Application");
        Assert.NotNull(app);
        Assert.Equal("WuberHelper.exe", app.Attribute("Executable")?.Value);
        Assert.Equal("Windows.FullTrustApplication", app.Attribute("EntryPoint")?.Value);

        XElement? visual = app.Element(uapNs + "VisualElements");
        Assert.NotNull(visual);
        Assert.Equal("Wuber Helper", visual.Attribute("DisplayName")?.Value);
        Assert.Equal(@"Assets\Square44x44Logo.png", visual.Attribute("Square44x44Logo")?.Value);
        Assert.Equal(@"Assets\Square150x150Logo.png", visual.Attribute("Square150x150Logo")?.Value);
        Assert.Equal(@"Assets\Wide310x150Logo.png", visual.Element(uapNs + "DefaultTile")?.Attribute("Wide310x150Logo")?.Value);

        XElement? startupExt = app.Element(pkgNs + "Extensions")?
            .Elements(desktopNs + "Extension")
            .FirstOrDefault(e => e.Attribute("Category")?.Value == "windows.startupTask");
        Assert.NotNull(startupExt);
        Assert.Equal("WuberHelperStartup", startupExt.Element(desktopNs + "StartupTask")?.Attribute("TaskId")?.Value);
    }

    [Fact]
    public void StoreLogoAssets_ExistWithExactRequiredDimensions()
    {
        string assetsDir = Path.Combine(FindRepoRoot(), "app", "msix", "Assets");
        (string FileName, int Width, int Height)[] expected =
        [
            ("Square44x44Logo.png", 44, 44),
            ("Square150x150Logo.png", 150, 150),
            ("Wide310x150Logo.png", 310, 150),
            ("StoreLogo.png", 50, 50),
        ];

        foreach ((string fileName, int width, int height) in expected)
        {
            string filePath = Path.Combine(assetsDir, fileName);
            Assert.True(File.Exists(filePath), $"Missing {filePath}");
            Assert.Equal((width, height), ReadPngDimensions(filePath));
        }
    }

    [Fact]
    public void ReleaseWorkflow_BuildsUnsignedMsixAndAttachesToDraftRelease()
    {
        string path = Path.Combine(FindRepoRoot(), ".github", "workflows", "release.yml");
        Assert.True(File.Exists(path), $"Missing {path}");
        string yml = File.ReadAllText(path);

        Assert.Contains("build-msix.ps1", yml, StringComparison.Ordinal);
        Assert.Contains(".msixupload", yml, StringComparison.Ordinal);
        Assert.Contains("gh release upload", yml, StringComparison.Ordinal);
        Assert.DoesNotContain("signtool", yml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secrets.", yml, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void StoreListing_IsPlayerFacingAndMatchesDownloadFacts()
    {
        string path = Path.Combine(FindRepoRoot(), "app", "STORE-LISTING.md");
        Assert.True(File.Exists(path), $"Missing {path}");
        string text = File.ReadAllText(path);

        Assert.Contains("https://wuber.io/privacy/helper/", text, StringComparison.Ordinal);
        Assert.Contains("15 minutes", text, StringComparison.Ordinal);
        Assert.Contains("within about a minute", text, StringComparison.Ordinal);
        Assert.Contains("30 days", text, StringComparison.Ordinal);
        Assert.False(Regex.IsMatch(text, @"(?:^|[\s""'`(])[A-Za-z]:[/\\]"), "STORE-LISTING.md must not contain local drive paths.");
        Assert.DoesNotContain("A2g", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PR #", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("job ", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("!", text, StringComparison.Ordinal);
        Assert.False(Regex.IsMatch(text, @"\bfree\b", RegexOptions.IgnoreCase), "STORE-LISTING.md must not call Wuber 'free'.");
    }
}

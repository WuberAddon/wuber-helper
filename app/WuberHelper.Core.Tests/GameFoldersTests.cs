using Xunit;

namespace WuberHelper.Core.Tests;

public sealed class GameFoldersTests : IDisposable
{
    private readonly string _tempDir;

    public GameFoldersTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "wh-gf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private static void CreateToc(string clientFolder, string version = "2.6.0", int iface = 16001)
    {
        string addonDir = Path.Combine(clientFolder, "Interface", "AddOns", "Wuber");
        Directory.CreateDirectory(addonDir);
        File.WriteAllText(
            Path.Combine(addonDir, "Wuber.toc"),
            $"## Interface: {iface}\n## Title: Wuber\n## Version: {version}\n");
    }

    private static string CreateSavedFile(string clientFolder, string accountName)
    {
        string svDir = Path.Combine(clientFolder, "WTF", "Account", accountName, "SavedVariables");
        Directory.CreateDirectory(svDir);
        string filePath = Path.Combine(svDir, "Wuber.lua");
        File.WriteAllText(filePath, "WuberDB = {}\n");
        return filePath;
    }

    [Fact]
    public void FlatInstall_WithWuberToc_IsFound()
    {
        string flat = Path.Combine(_tempDir, "FlatGame");
        CreateToc(flat, "2.6.1", 16001);
        string sv = CreateSavedFile(flat, "ACC1");

        GameInstallInfo info = GameFolders.Find(
            chosenFolder: flat,
            readRegistryInstallPath: () => null,
            defaultRoot: Path.Combine(_tempDir, "MissingDefault"));

        Assert.True(info.Found);
        Assert.Equal(Path.GetFullPath(flat), info.ClientFolder);
        Assert.Equal("2.6.1", info.WuberVersion);
        Assert.Equal(16001, info.InterfaceVersion);
        Assert.Single(info.SavedFiles, sv);
    }

    [Fact]
    public void FlatInstall_WithoutWuberToc_IsNotFound()
    {
        string flat = Path.Combine(_tempDir, "EmptyFlat");
        Directory.CreateDirectory(Path.Combine(flat, "Interface", "AddOns"));

        GameInstallInfo info = GameFolders.Find(
            chosenFolder: flat,
            readRegistryInstallPath: () => null,
            defaultRoot: Path.Combine(_tempDir, "MissingDefault"));

        Assert.False(info.Found);
        Assert.Null(info.ClientFolder);
        Assert.NotNull(info.Error);
    }

    [Fact]
    public void StandardInstall_ForeverFolder_IsFoundWithVersionInterfaceAndSavedFiles()
    {
        string root = Path.Combine(_tempDir, "StandardRoot");
        string forever = Path.Combine(root, "_forever_");
        CreateToc(forever, "2.6.0", 16001);
        string sv1 = CreateSavedFile(forever, "ACCOUNT1");
        string sv2 = CreateSavedFile(forever, "ACCOUNT2");

        GameInstallInfo info = GameFolders.Find(
            chosenFolder: null,
            readRegistryInstallPath: () => null,
            defaultRoot: root);

        Assert.True(info.Found);
        Assert.Equal(Path.GetFullPath(forever), info.ClientFolder);
        Assert.Equal("2.6.0", info.WuberVersion);
        Assert.Equal(16001, info.InterfaceVersion);
        Assert.Equal(2, info.SavedFiles.Count);
        Assert.Contains(sv1, info.SavedFiles);
        Assert.Contains(sv2, info.SavedFiles);
    }

    [Fact]
    public void StandardInstall_OtherFlavorFolder_IsFoundWhenForeverMissing()
    {
        string root = Path.Combine(_tempDir, "OtherFlavorRoot");
        string ptr = Path.Combine(root, "_classic_ptr_");
        CreateToc(ptr, "2.6.2", 16002);

        GameInstallInfo info = GameFolders.Find(
            chosenFolder: null,
            readRegistryInstallPath: () => null,
            defaultRoot: root);

        Assert.True(info.Found);
        Assert.Equal(Path.GetFullPath(ptr), info.ClientFolder);
        Assert.Equal("2.6.2", info.WuberVersion);
        Assert.Equal(16002, info.InterfaceVersion);
    }

    [Fact]
    public void ChosenFolder_WinsOverRegistryAndDefault()
    {
        string chosen = Path.Combine(_tempDir, "Chosen");
        string chosenForever = Path.Combine(chosen, "_forever_");
        CreateToc(chosenForever, "2.6.9", 16009);

        string regRoot = Path.Combine(_tempDir, "Registry");
        CreateToc(Path.Combine(regRoot, "_forever_"), "2.6.0", 16001);

        string defRoot = Path.Combine(_tempDir, "Default");
        CreateToc(Path.Combine(defRoot, "_forever_"), "2.5.0", 16000);

        GameInstallInfo info = GameFolders.Find(
            chosenFolder: chosen,
            readRegistryInstallPath: () => regRoot,
            defaultRoot: defRoot);

        Assert.True(info.Found);
        Assert.Equal(Path.GetFullPath(chosenForever), info.ClientFolder);
        Assert.Equal("2.6.9", info.WuberVersion);
    }

    [Fact]
    public void NullOrInvalidChosenFolder_FallsBackToRegistryThenDefault()
    {
        string regRoot = Path.Combine(_tempDir, "Registry");
        string regForever = Path.Combine(regRoot, "_forever_");
        CreateToc(regForever, "2.6.5", 16005);

        string defRoot = Path.Combine(_tempDir, "Default");
        string defForever = Path.Combine(defRoot, "_forever_");
        CreateToc(defForever, "2.5.0", 16000);

        GameInstallInfo fromReg = GameFolders.Find(
            chosenFolder: Path.Combine(_tempDir, "DoesNotExist"),
            readRegistryInstallPath: () => regRoot,
            defaultRoot: defRoot);

        Assert.True(fromReg.Found);
        Assert.Equal(Path.GetFullPath(regForever), fromReg.ClientFolder);
        Assert.Equal("2.6.5", fromReg.WuberVersion);

        GameInstallInfo fromDef = GameFolders.Find(
            chosenFolder: null,
            readRegistryInstallPath: () => null,
            defaultRoot: defRoot);

        Assert.True(fromDef.Found);
        Assert.Equal(Path.GetFullPath(defForever), fromDef.ClientFolder);
        Assert.Equal("2.5.0", fromDef.WuberVersion);
    }
}

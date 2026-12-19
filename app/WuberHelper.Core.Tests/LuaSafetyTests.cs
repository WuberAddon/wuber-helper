using System.Text.Json;
using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Core.Tests;

/// <summary>
/// Nothing that comes from the list service may break Data.lua's Lua syntax: one broken string makes the game drop
/// the whole file, and Wuber then says the Helper is not installed.
/// </summary>
public sealed class LuaSafetyTests
{
    // Every way a value can end in, or hold, a character that breaks a "..." Lua string.
    public static TheoryData<string> BadEndings => new() { "\n", "\r", "\r\n", "\0", "\u0085", "\u007f", "\"", "\\" };

    [Theory]
    [MemberData(nameof(BadEndings))]
    public void HoursCode_RejectsAnyTrailingOrInnerBadCharacter(string bad)
    {
        Assert.False(HoursCode.IsValid("0f0000L" + bad));
        Assert.False(HoursCode.IsValid("0f0000" + bad));
        Assert.False(HoursCode.IsValid("0f" + bad + "0000"));
        Assert.True(HoursCode.IsValid("0f0000L"));
        Assert.True(HoursCode.IsValid("0f0000"));
    }

    [Theory]
    [MemberData(nameof(BadEndings))]
    public void NamesAndChannels_RejectAnyTrailingOrInnerBadCharacter(string bad)
    {
        Assert.False(NameValidator.IsValidName("Mia Farwalker" + bad));
        Assert.False(NameValidator.IsValidName("Mia" + bad + " Farwalker"));
        Assert.False(ChannelNames.IsValid("WuberNet" + bad));
        Assert.False(ChannelNames.IsValid("Wuber" + bad + "Net"));
        Assert.False(DataFileWriter.IsSafeLuaText("x" + bad));
    }

    [Fact]
    public void HoursCodeEndingInALineBreak_IsDroppedAndTheFileStaysLoadable()
    {
        string json = JsonSerializer.Serialize(new
        {
            v = 1, made = 1765600000, realm = "EU-PvP", faction = "H",
            names = new object[][] { ["Mia Farwalker", "d", 1765599000, 3], ["Tia Stonepath", "d", 1765500000, 1] },
            hours = new Dictionary<string, string> { ["Mia Farwalker"] = "0f0000L\n", ["Tia Stonepath"] = "00ff00" }
        });
        RealmList? list = ListClient.ParseAndValidateList(json, "EU-PvP", "H");
        Assert.NotNull(list);
        Assert.Equal(new Dictionary<string, string> { ["Tia Stonepath"] = "00ff00" }, list!.Hours);

        // Even if such a code reached the writer, it is left out rather than written.
        RealmList forced = list with { Hours = new Dictionary<string, string> { ["Mia Farwalker"] = "0f0000L\n", ["Tia Stonepath"] = "00ff00" } };
        string root = NewFolder();
        try
        {
            DataFileWriter.Write(root, 16001, new Dictionary<(string, string), RealmList> { [("EU-PvP", "H")] = forced }, [("EU-PvP", "H")], checkedUnixSeconds: 1765600000);
            string text = File.ReadAllText(Path.Combine(root, "Interface", "AddOns", "WuberHelper", "Data.lua"));
            Assert.DoesNotContain("0f0000L", text);
            Assert.Contains("[\"Tia Stonepath\"] = \"00ff00\"", text);
            DataFileWriter.EnsureLoadable(text);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("WuberHelperData = { v = 1, x = \"a\nb\" }\n")]
    [InlineData("WuberHelperData = { v = 1, x = \"a\rb\" }\n")]
    [InlineData("WuberHelperData = { v = 1, x = \"a\\\"b\" }\n")]
    [InlineData("WuberHelperData = { v = 1, x = \"a\"b\" }\n")]
    [InlineData("WuberHelperData = { v = 1, x = \"a\0b\" }\n")]
    [InlineData("WuberHelperData = { v = 1, x = \"a\u0085b\" }\n")]
    public void EnsureLoadable_RefusesBrokenStrings(string content)
    {
        Assert.Throws<UnsafeDataFileException>(() => DataFileWriter.EnsureLoadable(content));
    }

    [Fact]
    public void WriteDataFile_RefusesAnUnsafeFileAndKeepsTheOldOne()
    {
        string root = NewFolder();
        try
        {
            string addonDir = Path.Combine(root, "Interface", "AddOns", "WuberHelper");
            DataFileWriter.Write(root, 16001, new Dictionary<(string, string), RealmList>
            {
                [("EU-PvP", "H")] = new RealmList(1, 1765600000, "EU-PvP", "H", [new ListEntry("Mia Farwalker", "d", 1765599000, 3)])
            }, [("EU-PvP", "H")], checkedUnixSeconds: 1765600000);
            string dataPath = Path.Combine(addonDir, "Data.lua");
            string before = File.ReadAllText(dataPath);

            var ex = Assert.Throws<UnsafeDataFileException>(() =>
                DataFileWriter.WriteDataFile(addonDir, "WuberHelperData = { v = 1, hours = { [\"EU-PvP\"] = { H = { [\"Mia Farwalker\"] = \"0f0000L\n\" } } } }\n"));
            Assert.IsAssignableFrom<IOException>(ex);
            Assert.Equal(before, File.ReadAllText(dataPath));
            Assert.False(File.Exists(dataPath + ".new"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Write_AWholeNormalFilePassesTheGuard()
    {
        string root = NewFolder();
        try
        {
            var list = new RealmList(1, 1765600000, "EU-PvE", "H",
                [new ListEntry("Zoë Ångström", "d", 1765599000, 3), new ListEntry("O'Neil Smyth-Jones", "r", 0, 0)],
                new Dictionary<string, string> { ["Zoë Ångström"] = "0f0000L" },
                new ChannelNews("WuberNet", ["wuberrideh"], 1765600000));
            DataFileWriter.Write(root, 16001, new Dictionary<(string, string), RealmList> { [("EU-PvE", "H")] = list }, [("EU-PvE", "H")],
                checkedUnixSeconds: 1765600000, helperVersion: "1.1.5");
            string text = File.ReadAllText(Path.Combine(root, "Interface", "AddOns", "WuberHelper", "Data.lua"));
            DataFileWriter.EnsureLoadable(text);
            Assert.Contains("\"Zoë Ångström|d|1765599000|3\"", text);
            Assert.Contains("live = \"WuberNet\"", text);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static string NewFolder()
    {
        string root = Path.Combine(Path.GetTempPath(), "wh-luasafety-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}

using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Core.Tests;

public sealed class ListClientAndWriterTests
{
    [Fact]
    public void ParseAndValidateList_RejectsBadVersionsAndMismatchedRealm()
    {
        Assert.Null(ListClient.ParseAndValidateList("""{"v":2,"made":1,"realm":"EU-PvE","faction":"H","names":[]}""", "EU-PvE", "H"));
        Assert.Null(ListClient.ParseAndValidateList("""{"v":1,"made":1,"realm":"EU-PvP","faction":"H","names":[]}""", "EU-PvE", "H"));
        Assert.Null(ListClient.ParseAndValidateList("""{"v":1,"made":1,"realm":"EU-PvE","faction":"A","names":[]}""", "EU-PvE", "H"));
    }

    [Fact]
    public void HostileList_DropsBadEntriesCapsAt2000AndWritesSafeLua()
    {
        var names = new List<object[]>
        {
            new object[] { "Bad \"Quote", "d", 1765091400, 1 },
            new object[] { "Bad ]]Bracket", "d", 1765091400, 1 },
            new object[] { "Bad\nLine", "d", 1765091400, 1 },
            new object[] { "Bad Role", "x", 1765091400, 1 }
        };
        for (int i = 0; i < 5000; i++)
        {
            names.Add([$"Driver {Suffix(i)}", "d", 1765091400 + i, 3]);
        }

        string hostileJson = JsonSerializer.Serialize(new
        {
            v = 1,
            made = 1765093320,
            realm = "EU-PvE",
            faction = "H",
            names
        });

        RealmList? parsed = ListClient.ParseAndValidateList(hostileJson, "EU-PvE", "H");
        Assert.NotNull(parsed);
        Assert.Equal(DataFileWriter.MaxEntriesPerList, parsed!.Names.Count);
        Assert.DoesNotContain(parsed.Names, n => n.Name.Contains('"') || n.Name.Contains("]]") || n.Name.Contains('\n') || n.Role == "x");

        string tempGame = Path.Combine(Path.GetTempPath(), "wuber-writer-" + Guid.NewGuid().ToString("N"));
        try
        {
            var dict = new Dictionary<(string, string), RealmList> { [("EU-PvE", "H")] = parsed };
            DataFileWriter.Write(tempGame, 16001, dict, [("EU-PvE", "H")]);

            string[] createdFiles = Directory.GetFiles(tempGame, "*", SearchOption.AllDirectories);
            Assert.Equal(2, createdFiles.Length);

            string tocPath = Path.Combine(tempGame, "Interface", "AddOns", "WuberHelper", "WuberHelper.toc");
            string dataPath = Path.Combine(tempGame, "Interface", "AddOns", "WuberHelper", "Data.lua");
            Assert.True(File.Exists(tocPath));
            Assert.True(File.Exists(dataPath));

            string[] tocLines = File.ReadAllLines(tocPath);
            Assert.Equal(
            [
                "## Interface: 16001",
                "## Title: Wuber Helper data",
                "## Notes: Names from the Wuber Helper. Data only.",
                "Data.lua"
            ], tocLines);

            string luaText = File.ReadAllText(dataPath, Encoding.UTF8);
            Assert.Contains("WuberHelperData = { v = 1, made = 1765093320,", luaText);
            Assert.Matches(@"WuberHelperData = \{ v = 1, made = 1765093320, checked = \d+,", luaText);
            Assert.DoesNotContain("Bad Role", luaText);
            Assert.DoesNotContain("]]", luaText);

            int entryLines = luaText.Split('\n').Count(l => l.TrimStart().StartsWith('"'));
            Assert.Equal(2000, entryLines);

            VerifyWithLua51IfPresent(dataPath);
        }
        finally
        {
            if (Directory.Exists(tempGame)) Directory.Delete(tempGame, recursive: true);
        }
    }

    [Fact]
    public void Writer_HeaderHasCheckedTimestamp()
    {
        string tempGame = Path.Combine(Path.GetTempPath(), "wuber-checked-" + Guid.NewGuid().ToString("N"));
        try
        {
            var list = new RealmList(1, 1765093320, "EU-PvE", "H", [new ListEntry("Mia Farwalker", "d", 1765091400, 3)]);
            var dict = new Dictionary<(string, string), RealmList> { [("EU-PvE", "H")] = list };

            DataFileWriter.Write(tempGame, 16001, dict, [("EU-PvE", "H")], checkedUnixSeconds: 1765095000);
            string dataPath = Path.Combine(tempGame, "Interface", "AddOns", "WuberHelper", "Data.lua");
            string explicitText = File.ReadAllText(dataPath, Encoding.UTF8);
            Assert.Contains("WuberHelperData = { v = 1, made = 1765093320, checked = 1765095000,", explicitText);

            long before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            DataFileWriter.Write(tempGame, 16001, dict, [("EU-PvE", "H")]);
            long after = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string defaultText = File.ReadAllText(dataPath, Encoding.UTF8);
            Match m = Regex.Match(defaultText, @"WuberHelperData = \{ v = 1, made = 1765093320, checked = (\d+),");
            Assert.True(m.Success, $"Expected checked timestamp in header, got:\n{defaultText}");
            long parsedChecked = long.Parse(m.Groups[1].Value);
            Assert.InRange(parsedChecked, before - 2, after + 2);
        }
        finally
        {
            if (Directory.Exists(tempGame)) Directory.Delete(tempGame, recursive: true);
        }
    }

    [Fact]
    public void Writer_CrashBeforeSwapLeavesOriginalFileIntact()
    {
        string tempGame = Path.Combine(Path.GetTempPath(), "wuber-swap-" + Guid.NewGuid().ToString("N"));
        try
        {
            string addonDir = Path.Combine(tempGame, "Interface", "AddOns", "WuberHelper");
            Directory.CreateDirectory(addonDir);
            string dataPath = Path.Combine(addonDir, "Data.lua");
            const string original = "-- original data\nWuberHelperData = { v = 1, made = 1 }\n";
            File.WriteAllText(dataPath, original, Encoding.UTF8);

            var list = new RealmList(1, 1765093320, "EU-PvE", "H", [new ListEntry("Mia Farwalker", "d", 1765091400, 3)]);
            var dict = new Dictionary<(string, string), RealmList> { [("EU-PvE", "H")] = list };

            Assert.Throws<IOException>(() =>
                DataFileWriter.Write(tempGame, 16001, dict, [("EU-PvE", "H")], _ => throw new IOException("simulated crash")));

            Assert.Equal(original, File.ReadAllText(dataPath, Encoding.UTF8));
            Assert.True(File.Exists(dataPath + ".new"));
        }
        finally
        {
            if (Directory.Exists(tempGame)) Directory.Delete(tempGame, recursive: true);
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    [Fact]
    public async Task SendAsync_ParsesTakenOff_DropsHostileEntries_AndEmptyWhenMissing()
    {
        string answerJson = JsonSerializer.Serialize(new
        {
            ok = true,
            taken_off = new object[]
            {
                new { name = "Mia Farwalker", realm = "EU-PvE", faction = "H" },
                new { name = "Bad\"Name", realm = "EU-PvE", faction = "H" },
                new { name = "Dan Oakhollow", realm = "EU-RP-PvP", faction = "H" },
                new { name = "Dan Oakhollow", realm = "EU-PvE", faction = "X" }
            }
        });

        using var handlerWith = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(answerJson, Encoding.UTF8, "application/json")
        });
        using var clientWith = new ListClient(handlerWith, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
        ApiResponse resWith = await clientWith.SendAsync("""{"v":1}""");

        Assert.True(resWith.Ok);
        Assert.Single(resWith.TakenOff);
        Assert.Equal(new TakenOffEntry("Mia Farwalker", "EU-PvE", "H"), resWith.TakenOff[0]);

        using var handlerWithout = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"ok":true}""", Encoding.UTF8, "application/json")
        });
        using var clientWithout = new ListClient(handlerWithout, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
        ApiResponse resWithout = await clientWithout.SendAsync("""{"v":1}""");

        Assert.True(resWithout.Ok);
        Assert.Empty(resWithout.TakenOff);
    }

    [Fact]
    public async Task SendAsync_ParsesTakeoffAsked_DropsInvalidEntries_AndKeepsTakenOff()
    {
        string answerJson = JsonSerializer.Serialize(new
        {
            ok = true,
            taken_off = new object[]
            {
                new { name = "Dan Oakhollow", realm = "EU-PvE", faction = "A" }
            },
            takeoff_asked = new object[]
            {
                new { name = "Mia Farwalker", realm = "EU-PvE", faction = "H" },
                new { name = "Bad\"Name", realm = "EU-PvE", faction = "H" },
                new { name = "Rita Roleplay", realm = "EU-RP-PvP", faction = "H" },
                new { name = "Rita Roleplay", realm = "EU-PvE", faction = "X" }
            }
        });

        using var handlerWith = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(answerJson, Encoding.UTF8, "application/json")
        });
        using var clientWith = new ListClient(handlerWith, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
        ApiResponse resWith = await clientWith.SendAsync("""{"v":1}""");

        Assert.True(resWith.Ok);
        Assert.Single(resWith.TakenOff);
        Assert.Equal(new TakenOffEntry("Dan Oakhollow", "EU-PvE", "A"), resWith.TakenOff[0]);
        Assert.Single(resWith.TakeoffAsked);
        Assert.Equal(new TakenOffEntry("Mia Farwalker", "EU-PvE", "H"), resWith.TakeoffAsked[0]);

        using var handlerWithout = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"ok":true}""", Encoding.UTF8, "application/json")
        });
        using var clientWithout = new ListClient(handlerWithout, new ServiceEndpoints(1, "https://example.test", "https://example.test/v1/list/"));
        ApiResponse resWithout = await clientWithout.SendAsync("""{"v":1}""");

        Assert.True(resWithout.Ok);
        Assert.Empty(resWithout.TakeoffAsked);
    }

    private static string Suffix(int i)
    {
        Span<char> buf = stackalloc char[4];
        for (int p = 3; p >= 0; p--)
        {
            buf[p] = (char)('a' + (i % 26));
            i /= 26;
        }
        return new string(buf);
    }

    private static void VerifyWithLua51IfPresent(string dataPath)
    {
        string? luaExe = Environment.GetEnvironmentVariable("WUBER_LUA");
        if (string.IsNullOrWhiteSpace(luaExe) || !File.Exists(luaExe)) return;

        string escaped = dataPath.Replace("\\", "/");
        var psi = new ProcessStartInfo(luaExe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        psi.ArgumentList.Add("-e");
        psi.ArgumentList.Add($"dofile('{escaped}'); assert(WuberHelperData.v == 1); assert(type(WuberHelperData.checked) == 'number' and WuberHelperData.checked > 0); assert(#WuberHelperData['EU-PvE'].H == 2000)");
        using Process proc = Process.Start(psi)!;
        proc.WaitForExit();
        string err = proc.StandardError.ReadToEnd();
        Assert.True(proc.ExitCode == 0, $"lua5.1 failed: {err}");
    }
}

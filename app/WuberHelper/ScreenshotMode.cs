using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using WuberHelper.Core;

namespace WuberHelper;

/// <summary>
/// WuberHelper.exe --screenshot &lt;out.png&gt;: draws the real main window with made-up sample data, saves it as a PNG and
/// exits (--wuber-version names the Wuber version the window says it found). It is the picture on the website. It never reads the game folder, the settings, the send log or anything
/// else on the PC, and never sends or saves anything but the picture: public pictures never show a player's names.
/// </summary>
internal static class ScreenshotMode
{
    internal const string Flag = "--screenshot";

    /// <summary>Every character name the picture can show. Made up: no player has them.</summary>
    internal static readonly IReadOnlyList<string> SampleNames = ["examplelock", "samplemage", "demopriest", "mockhunter", "placeholdin"];

    internal static int Run(string[] args)
    {
        if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]) || args[1].StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("Usage: WuberHelper.exe --screenshot <out.png> [--wuber-version <version>]");
            return 2;
        }
        string outPath = Path.GetFullPath(args[1]);
        string wuberVersion = string.Empty;
        for (int i = 2; i + 1 < args.Length; i++)
            if (string.Equals(args[i], "--wuber-version", StringComparison.Ordinal)) wuberVersion = args[i + 1];

        // 100% scale whatever the screen is set to: the window is laid out and drawn at 96 dpi.
        SetThreadDpiAwarenessContext(DpiAwarenessContextUnaware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        int dpi;
        using (Bitmap shot = Render(new SampleEngine(wuberVersion), out dpi))
        {
            if (dpi != 96)
            {
                Console.Error.WriteLine($"The window was drawn at {dpi} dpi, not 96 (100%).");
                return 1;
            }
            string? dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            shot.Save(outPath, ImageFormat.Png);
            Console.WriteLine($"Wrote {outPath} ({shot.Width}x{shot.Height})");
        }
        return 0;
    }

    /// <summary>Opens the main window on the given engine off screen, draws it into a bitmap and closes it.</summary>
    internal static Bitmap Render(IHelperEngine engine, out int dpi)
    {
        using var window = new MainWindow(engine, new SampleStartup()) { AllowClose = true };
        window.StartPosition = FormStartPosition.Manual;
        window.Location = new Point(-20000, -20000);
        window.ShowInTaskbar = false;
        window.Show();
        for (int i = 0; i < 5; i++) Application.DoEvents();
        dpi = window.DeviceDpi;
        var bmp = new Bitmap(window.ClientSize.Width, window.ClientSize.Height);
        window.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
        window.Close();
        return bmp;
    }

    private static readonly IntPtr DpiAwarenessContextUnaware = new(-1);

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    private sealed class SampleStartup : IStartupRegistry
    {
        public bool IsEnabled() => true;
        public void SetEnabled(bool enabled) { }
    }

    /// <summary>An engine that holds only made-up data in memory: nothing is read from or written to disk or the network.</summary>
    internal sealed class SampleEngine : IHelperEngine
    {
        private static readonly DateTimeOffset Fetched = new(DateTime.Today.AddHours(11).AddMinutes(13));
        private readonly string _lastSent;

        public SampleEngine(string wuberVersion)
        {
            GameInfo = new GameInstallInfo(true, null, wuberVersion, null, Array.Empty<string>(), null);
            Settings = new HelperSettings { Install = "sample", StartWithWindows = true };
            Settings.Characters.Add(new CharacterChoice { Name = SampleNames[0], Realm = "EU-PvE", Faction = "H", Role = "d", Ticked = true, WasListed = true, RealmPicked = true });
            Settings.Characters.Add(new CharacterChoice { Name = SampleNames[1], Realm = "EU-PvE", Faction = "A", Role = "r", Ticked = true, WasListed = true, RealmPicked = true });
            Settings.Characters.Add(new CharacterChoice { Name = SampleNames[2], Realm = "EU-PvE", Faction = "H", Role = "r", Ticked = true, WasListed = true, RealmPicked = true });
            Settings.Characters.Add(new CharacterChoice { Name = SampleNames[3], Realm = "EU-PvE", Faction = "A", Role = "r", RealmPicked = true });
            Settings.Characters.Add(new CharacterChoice { Name = SampleNames[4], Realm = "EU-PvE", Faction = "H", Role = "r", RealmPicked = true, LastKnownListMe = false });

            HeldLists = new Dictionary<(string Realm, string Faction), RealmList>
            {
                [("EU-PvE", "H")] = SampleList("EU-PvE", "H", drivers: 48, riders: 131, clickers: 3),
                [("EU-PvE", "A")] = SampleList("EU-PvE", "A", drivers: 37, riders: 112, clickers: 2),
            };
            _lastSent = $"{Fetched.AddMinutes(-58).UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}\t200\t{{\"chars\":[{{}},{{}},{{}}],\"seen\":[{{}}]}}";
        }

        private static RealmList SampleList(string realm, string faction, int drivers, int riders, int clickers)
        {
            var names = new List<ListEntry>();
            long made = Fetched.ToUnixTimeSeconds();
            void Add(int count, string role)
            {
                for (int i = 0; i < count; i++) names.Add(new ListEntry($"sample{role}{names.Count + 1}", role, made, names.Count + 1));
            }
            Add(drivers, "d");
            Add(riders, "r");
            Add(clickers, "c");
            return new RealmList(1, made, realm, faction, names);
        }

        public HelperSettings Settings { get; }
        public GameInstallInfo GameInfo { get; }
        public IReadOnlyDictionary<(string Realm, string Faction), RealmList> HeldLists { get; }
        public DateTimeOffset? LastFetchedAt => Fetched;
        public IReadOnlyList<string> ReadSendLog() => [_lastSent];
        public void SetPaused(bool paused) => Settings.Paused = paused;
        public Task<bool> SyncAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> RefreshAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<ApiResponse> ForgetAsync(CancellationToken ct = default) => Task.FromResult(new ApiResponse(true, 200, null));
        public void UpdateGameFolder(string? folder) { }
        public IReadOnlyList<AccountSnapshot> ReadSnapshots() => [];
        public void SaveSettings() { }
    }
}

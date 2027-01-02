using Avalonia;
using Avalonia.Controls;
using WuberHelper.Core;

namespace WuberHelper;

internal static partial class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--version", ..]) { Console.WriteLine(GetDisplayVersion()); return 0; }
        if (args is ["--self-check-folder", string folder, ..]) return RunSelfCheckFolder(folder);

        string dir = Path.GetDirectoryName(HelperSettings.DefaultPath)!;
        Directory.CreateDirectory(dir);
        FileStream onlyOne;
        // Held until the app quits. macOS drops the lock itself when the app is killed.
        try { onlyOne = new FileStream(Path.Combine(dir, "running.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return 0; }
        using FileStream held = onlyOne;

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LogUnhandledError("Domain", e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString() ?? "Unknown error"));
        return AppBuilder.Configure<TrayApp>()
            .UsePlatformDetect()
            .With(new MacOSPlatformOptions { ShowInDock = false })
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }
}

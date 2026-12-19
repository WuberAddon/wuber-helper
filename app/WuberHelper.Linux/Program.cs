using System.Reflection;
using Avalonia;
using Avalonia.Controls;

namespace WuberHelper.Linux;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--version")
        {
            Console.WriteLine(Version);
            return 0;
        }

        // A named mutex only holds within one login session on Linux: one Helper from autostart and one from a
        // terminal would both run. A lock on a file in the user's own folder holds across sessions.
        Directory.CreateDirectory(DataFolder);
        FileStream running;
        try { running = new FileStream(Path.Combine(DataFolder, "running.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException)
        {
            // Without a tray, starting the Helper again is the way back to its window.
            File.WriteAllText(ShowRequest, string.Empty);
            return 0;
        }
        using (running)
        {
            File.Delete(ShowRequest);
            AppDomain.CurrentDomain.UnhandledException += (_, e) => LogError(e.ExceptionObject?.ToString() ?? "Unknown error");
            return AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
        }
    }

    public static string Version =>
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? string.Empty;

    internal static string DataFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "WuberHelper");

    internal static string ShowRequest => Path.Combine(DataFolder, "show-window");

    private static void LogError(string error)
    {
        try
        {
            File.AppendAllText(Path.Combine(DataFolder, "error.log"), $"[{DateTimeOffset.UtcNow:yyyy-MM-ddTHH:mm:ssZ}] {error}{Environment.NewLine}");
        }
        catch
        {
        }
    }
}

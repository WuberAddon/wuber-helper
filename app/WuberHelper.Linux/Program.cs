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

        using var singleInstance = new Mutex(true, @"Local\WuberHelper_SingleInstance", out bool createdNew);
        if (!createdNew) return 0;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogError(e.ExceptionObject?.ToString() ?? "Unknown error");
        return AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    public static string Version =>
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? string.Empty;

    private static void LogError(string error)
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "WuberHelper");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "error.log"), $"[{DateTimeOffset.UtcNow:yyyy-MM-ddTHH:mm:ssZ}] {error}{Environment.NewLine}");
        }
        catch
        {
        }
    }
}

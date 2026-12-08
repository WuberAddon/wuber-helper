using System.Reflection;

namespace WuberHelper;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--version", StringComparison.Ordinal))
        {
            Console.WriteLine(GetDisplayVersion());
            return;
        }

        using var singleInstance = new Mutex(true, @"Local\WuberHelper_SingleInstance", out bool createdNew);
        if (!createdNew) return;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => LogUnhandledError("UI", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LogUnhandledError("Domain", e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString() ?? "Unknown error"));
        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApp());
    }

    internal static string GetDisplayVersion()
    {
        Assembly asm = typeof(Program).Assembly;
        string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            int plus = info.IndexOf('+');
            return plus >= 0 ? info[..plus] : info;
        }
        return asm.GetName().Version?.ToString(3) ?? string.Empty;
    }

    internal static void LogUnhandledError(string source, Exception ex, string? logPath = null)
    {
        try
        {
            string path = string.IsNullOrWhiteSpace(logPath)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WuberHelper", "error.log")
                : logPath;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.AppendAllText(path, $"[{DateTimeOffset.UtcNow:yyyy-MM-ddTHH:mm:ssZ}] [{source}] {ex}{Environment.NewLine}");
        }
        catch
        {
        }
    }
}

namespace WuberHelper;

internal static partial class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--version", StringComparison.Ordinal))
        {
            Console.WriteLine(GetDisplayVersion());
            return 0;
        }

        // Before the single-instance check: the picture can be made while the Helper runs.
        if (args.Length > 0 && string.Equals(args[0], ScreenshotMode.Flag, StringComparison.Ordinal))
        {
            return ScreenshotMode.Run(args);
        }

        if (args.Length >= 2 && string.Equals(args[0], "--self-check-folder", StringComparison.Ordinal))
        {
            return RunSelfCheckFolder(args[1]);
        }

        using var singleInstance = new Mutex(true, @"Local\WuberHelper_SingleInstance", out bool createdNew);
        if (!createdNew) return 0;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => LogUnhandledError("UI", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LogUnhandledError("Domain", e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString() ?? "Unknown error"));
        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApp());
        return 0;
    }
}

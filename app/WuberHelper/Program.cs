namespace WuberHelper;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var singleInstance = new Mutex(true, @"Local\WuberHelper_SingleInstance", out bool createdNew);
        if (!createdNew) return;
        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApp());
    }
}

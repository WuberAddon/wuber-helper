using System.Reflection;

namespace WuberHelper;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--version", StringComparison.Ordinal))
        {
            var asm = typeof(Program).Assembly;
            string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                int plus = info.IndexOf('+');
                Console.WriteLine(plus >= 0 ? info[..plus] : info);
                return;
            }
            Console.WriteLine(asm.GetName().Version?.ToString(3) ?? "0.0.0");
            return;
        }

        using var singleInstance = new Mutex(true, @"Local\WuberHelper_SingleInstance", out bool createdNew);
        if (!createdNew) return;
        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApp());
    }
}

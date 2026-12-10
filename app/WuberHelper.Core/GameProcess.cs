using System.Diagnostics;

namespace WuberHelper.Core;

public static class GameProcess
{
    // Exact names only: other programs, such as addon managers, also start with "Wow".
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "Wow", "Wow-64", "WowB", "WowT", "WowClassic", "WowClassicB", "WowClassicT"
    };

    public static bool IsGameName(string processName) => Names.Contains(processName);

    /// <summary>True when a World of Warcraft process exists. Only process names are looked at.</summary>
    public static bool IsRunning()
    {
        bool found = false;
        foreach (Process p in Process.GetProcesses())
        {
            using (p)
            {
                try { found = found || IsGameName(p.ProcessName); }
                catch (InvalidOperationException) { }
            }
        }
        return found;
    }
}

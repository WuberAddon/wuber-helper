using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WuberHelper.Core;

public static class GameProcess
{
    // Exact names only: other programs, such as addon managers, also start with "Wow".
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "Wow", "Wow-64", "WowB", "WowT", "WowClassic", "WowClassicB", "WowClassicT"
    };

    // Under Wine on Linux the process keeps its ".exe".
    public static bool IsGameName(string processName) =>
        Names.Contains(processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? processName[..^4] : processName);

    /// <summary>True when a World of Warcraft process exists. Only process names are looked at.</summary>
    public static bool IsRunning() => RunningProcessNames().Any(IsGameName);

    /// <summary>
    /// The names of the running programs, without ".exe". Asked every few seconds for days, so it takes one light
    /// snapshot of the process names instead of building a Process object, with all its threads, for every process.
    /// </summary>
    public static IReadOnlyList<string> RunningProcessNames()
    {
        IntPtr snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot == InvalidHandle || snapshot == IntPtr.Zero) return NamesTheSlowWay();
        try
        {
            var names = new List<string>(256);
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            if (!Process32FirstW(snapshot, ref entry)) return NamesTheSlowWay();
            do
            {
                string exe = entry.ExeFile ?? string.Empty;
                names.Add(exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe[..^4] : exe);
            }
            while (Process32NextW(snapshot, ref entry));
            return names;
        }
        finally { CloseHandle(snapshot); }
    }

    private static List<string> NamesTheSlowWay()
    {
        var names = new List<string>();
        foreach (Process p in Process.GetProcesses())
        {
            using (p)
            {
                try { names.Add(p.ProcessName); }
                catch (InvalidOperationException) { }
            }
        }
        return names;
    }

    private const uint SnapProcess = 0x00000002;
    private static readonly IntPtr InvalidHandle = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string? ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}

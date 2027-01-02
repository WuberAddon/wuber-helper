using System.Security;

namespace WuberHelper;

/// <summary>"Start at login": a launch agent in the player's own Library folder that opens this app.</summary>
internal sealed class LoginItem(string? agentPath = null, string? programPath = null) : IStartupRegistry
{
    private const string Label = "io.wuber.helper";
    private readonly string _agent = agentPath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", Label + ".plist");
    private readonly string _program = programPath ?? Environment.ProcessPath ?? string.Empty;

    /// <summary>
    /// macOS runs an app opened straight from Downloads from a random read-only copy that is gone after the next
    /// restart, so that path must not be saved.
    /// </summary>
    internal bool CanEnable => _program.Length > 0 && !_program.Contains("/AppTranslocation/", StringComparison.Ordinal);

    public bool IsEnabled() => File.Exists(_agent);

    public void SetEnabled(bool enabled)
    {
        if (!enabled) { File.Delete(_agent); return; }
        if (!CanEnable) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_agent)!);
        File.WriteAllText(_agent, $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>Label</key><string>{Label}</string>
              <key>ProgramArguments</key><array><string>{SecurityElement.Escape(_program)}</string></array>
              <key>RunAtLoad</key><true/>
            </dict>
            </plist>
            """);
    }

    /// <summary>The app was moved since "Start at login" was ticked: points the launch agent at where it is now.</summary>
    public void KeepPathCurrent()
    {
        if (IsEnabled()) SetEnabled(true);
    }
}

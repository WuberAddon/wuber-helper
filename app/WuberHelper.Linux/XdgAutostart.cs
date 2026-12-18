using WuberHelper.Core;

namespace WuberHelper.Linux;

/// <summary>Starts the Helper at login through the desktop's autostart folder (XDG), which GNOME, KDE and the others read.</summary>
public sealed class XdgAutostart : IStartupRegistry
{
    // XDG_CONFIG_HOME, or ~/.config when it is not set; also when the folder is not there yet.
    private string FilePath => Path.Combine(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), "autostart"),
        "wuber-helper.desktop");

    public bool IsEnabled() => File.Exists(FilePath);

    public void SetEnabled(bool enabled)
    {
        try
        {
            if (!enabled) { File.Delete(FilePath); return; }
            if (Environment.ProcessPath is not string exe) return;
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, $"""
                [Desktop Entry]
                Type=Application
                Name=Wuber Helper
                Exec="{exe}"
                Terminal=false
                X-GNOME-Autostart-enabled=true

                """);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

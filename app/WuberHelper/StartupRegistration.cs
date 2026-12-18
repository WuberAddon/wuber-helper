using System.Runtime.InteropServices;
using Windows.ApplicationModel;
using WuberHelper.Core;

namespace WuberHelper;

internal static class PackageIdentity
{
    private const int AppModelErrorNoPackage = 15700;
    private const int ErrorInsufficientBuffer = 122;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, char[]? packageFullName);

    public static bool IsPackaged()
    {
        int length = 0;
        int rc = GetCurrentPackageFullName(ref length, null);
        return rc != AppModelErrorNoPackage && (rc == 0 || rc == ErrorInsufficientBuffer);
    }
}

public sealed class MsixStartupRegistry : IStartupRegistry
{
    private const string TaskId = "WuberHelperStartup";

    public bool IsEnabled()
    {
        try
        {
            StartupTask task = Task.Run(() => StartupTask.GetAsync(TaskId).AsTask()).GetAwaiter().GetResult();
            return task.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
        }
        catch
        {
            return false;
        }
    }

    public void SetEnabled(bool enabled)
    {
        try
        {
            StartupTask task = Task.Run(() => StartupTask.GetAsync(TaskId).AsTask()).GetAwaiter().GetResult();
            if (enabled)
            {
                _ = Task.Run(() => task.RequestEnableAsync().AsTask()).GetAwaiter().GetResult();
            }
            else
            {
                task.Disable();
            }
        }
        catch
        {
        }
    }
}

public static class StartupRegistration
{
    public static IStartupRegistry Create(
        Func<bool>? isPackaged = null,
        Func<IStartupRegistry>? createMsix = null,
        Func<IStartupRegistry>? createRegistry = null)
    {
        bool packaged = (isPackaged ?? PackageIdentity.IsPackaged)();
        return packaged
            ? (createMsix ?? (() => new MsixStartupRegistry()))()
            : (createRegistry ?? (() => new HkcuStartupRegistry()))();
    }
}

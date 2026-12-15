using Capture.Core.Startup;
using Microsoft.Win32;

namespace Capture.App.Platform;

/// <summary>
/// Launch at login through HKCU's Run key. Task Manager's Startup tab can turn it off without
/// touching Run (an odd first byte under StartupApproved), so the state is always read back.
/// </summary>
public sealed class LoginItem(RegistryKey root, string exePath) : ILoginItem
{
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    public const string ValueName = "Capture";

    /// <summary>The real one: HKCU and this executable.</summary>
    public static LoginItem ForCurrentUser() => new(Registry.CurrentUser, Environment.ProcessPath!);

    public bool IsEnabled
    {
        get
        {
            using var run = root.OpenSubKey(RunKey);
            if (run?.GetValue(ValueName) is not string) return false;
            using var approved = root.OpenSubKey(ApprovedKey);
            return approved?.GetValue(ValueName) is not byte[] { Length: > 0 } bytes || bytes[0] % 2 == 0;
        }
    }

    public void SetEnabled(bool on)
    {
        try
        {
            using var run = root.CreateSubKey(RunKey);
            using var approved = root.CreateSubKey(ApprovedKey);
            if (on)
            {
                run.SetValue(ValueName, $"\"{exePath}\"", RegistryValueKind.String);
                // Clear a Task Manager "disabled", or the user's switch would do nothing.
                approved.SetValue(ValueName, new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
            }
            else
            {
                run.DeleteValue(ValueName, throwOnMissingValue: false);
                approved.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            // As on the Mac: logged, not shown. The toggle reads the real state back.
            Capture.Core.Log.Error("launch at login not changed: {E}", e);
        }
    }
}

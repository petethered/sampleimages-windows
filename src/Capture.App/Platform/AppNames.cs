using System.Diagnostics;
using Microsoft.Win32;

namespace Capture.App.Platform;

/// <summary>A readable name for a process name in the excluded list ("KeePass" → "KeePass Password Safe").</summary>
public static class AppNames
{
    /// <summary>From a running copy, then the registry's App Paths, else "{name}.exe".</summary>
    public static string Describe(string processName)
    {
        foreach (var process in Process.GetProcessesByName(processName))
        {
            using (process)
                if (ContextReader.DisplayName(process) is { } name) return name;
        }
        if (AppPath(processName) is { } path && ContextReader.DisplayName(path) is { } registered) return registered;
        return processName + ".exe";
    }

    static string? AppPath(string processName)
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = hive.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\App Paths\{processName}.exe");
            if (key?.GetValue(null) is string path && File.Exists(path.Trim('"'))) return path.Trim('"');
        }
        return null;
    }
}

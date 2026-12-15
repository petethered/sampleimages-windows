using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;

namespace Capture.App.Platform;

/// <summary>Readable names for apps: "msedge" → "Microsoft Edge", "KeePass" → "KeePass Password Safe".</summary>
public static class AppNames
{
    /// <summary>
    /// The name of an app known by its process name, from a running copy, the registry's App Paths,
    /// or an installed program's icon path; null when it isn't found on this PC. Slow: call it off the UI thread.
    /// </summary>
    public static string? ForProcessName(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        try
        {
            foreach (var process in processes)
                if (FromProcess(process) is { } name) return name;
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
        return InstalledExe(processName) is { } path ? FromExe(path) ?? processName : null;
    }

    /// <summary>The executable's description, then its product name; null when the process won't open (elevated).</summary>
    public static string? FromProcess(Process process)
    {
        try
        {
            if (process.MainModule?.FileName is { } path) return FromExe(path);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException) { }
        return null;
    }

    /// <summary>
    /// The description reads better than the product name ("Windows Explorer", not "Microsoft® Windows®
    /// Operating System").
    /// </summary>
    public static string? FromExe(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return NonBlank(info.FileDescription) ?? NonBlank(info.ProductName);
        }
        catch (Exception e) when (e is FileNotFoundException or ArgumentException) { return null; }
    }

    static string? InstalledExe(string processName)
    {
        var exe = processName + ".exe";
        if (Existing(Path.Combine(Environment.SystemDirectory, exe)) is { } system) return system;
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using (var key = hive.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\App Paths\{exe}"))
                if (Existing(key?.GetValue(null) as string) is { } path) return path;
            foreach (var root in new[] { @"Software\Microsoft\Windows\CurrentVersion\Uninstall", @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
            {
                using var uninstall = hive.OpenSubKey(root);
                if (uninstall is null) continue;
                foreach (var name in uninstall.GetSubKeyNames())
                {
                    using var program = uninstall.OpenSubKey(name);
                    if (Existing(program?.GetValue("DisplayIcon") as string) is { } icon
                        && Path.GetFileName(icon).Equals(exe, StringComparison.OrdinalIgnoreCase)) return icon;
                }
            }
        }
        return null;
    }

    /// <summary>A registry path value ("C:\x\app.exe",0) as an existing file, or null.</summary>
    static string? Existing(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var path = value.Split(',')[0].Trim().Trim('"');
        return File.Exists(path) ? path : null;
    }

    static string? NonBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

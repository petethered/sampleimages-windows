using System.ComponentModel;
using System.Diagnostics;
using Capture.Core.Inputs;

namespace Capture.App.Platform;

/// <summary>
/// The foreground app and its window title at the moment of capture (BEHAVIOR.md §5). Windows
/// needs no permission for either. Browser addresses come in Phase 2.
/// </summary>
public sealed class ContextReader : IContextReader
{
    public FrontApp? Frontmost()
    {
        var hwnd = Native.GetForegroundWindow();
        if (hwnd == 0) return null;
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        var length = Native.GetWindowTextLength(hwnd);
        string? title = null;
        if (length > 0)
        {
            var buffer = new char[length + 1];
            var n = Native.GetWindowText(hwnd, buffer, buffer.Length);
            title = new string(buffer, 0, n);
        }
        return Describe((int)pid, title);
    }

    public Task<CaptureContext> ReadAsync(FrontApp? app, CancellationToken ct) =>
        Task.FromResult(app is null
            ? new CaptureContext(null, null, null)
            : new CaptureContext(app.DisplayName ?? app.ProcessName, string.IsNullOrWhiteSpace(app.WindowTitle) ? null : app.WindowTitle, null));

    /// <summary>
    /// A process as a <see cref="FrontApp"/>: its name, and the executable's description ("Microsoft
    /// Edge", "Windows Explorer"), which reads better than its product name ("Microsoft® Windows®
    /// Operating System" for many). Elevated processes may not open: then only the name is known.
    /// </summary>
    internal static FrontApp? Describe(int pid, string? title)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            string? display = null;
            try
            {
                if (process.MainModule?.FileName is { } path)
                {
                    var info = FileVersionInfo.GetVersionInfo(path);
                    display = NonBlank(info.FileDescription) ?? NonBlank(info.ProductName);
                }
            }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException) { }
            return new FrontApp(process.ProcessName, display, title);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return null; }
    }

    static string? NonBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

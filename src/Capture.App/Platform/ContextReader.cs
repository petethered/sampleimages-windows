using System.ComponentModel;
using System.Diagnostics;
using Capture.Core;
using Capture.Core.Inputs;

namespace Capture.App.Platform;

/// <summary>Reads a browser window's address bar. Slow, and may block: never call it on the UI thread.</summary>
public interface IAddressBar
{
    /// <summary>The address bar's text, as shown, or null.</summary>
    string? Read(nint window);
}

/// <summary>
/// The foreground app, its window title and, for browsers, the page address at the moment of
/// capture (BEHAVIOR.md §5). Windows needs no permission for any of them. The address is best
/// effort: it's given up after the timeout, and it can be turned off in Settings.
/// </summary>
public sealed class ContextReader : IContextReader
{
    /// <summary>Long enough for a cold Chrome accessibility tree; the Mac waits 2 s for AppleScript.</summary>
    public static TimeSpan DefaultTimeout { get; } = TimeSpan.FromSeconds(1);

    readonly IAddressBar? addresses;
    readonly Func<bool> enabled;
    readonly TimeSpan timeout;
    /// <summary>1 while an address read runs: a hung browser then costs one thread, not one per capture.</summary>
    int reading;

    /// <summary>App and window title only, no addresses.</summary>
    public ContextReader() : this(null, () => false, DefaultTimeout) { }

    public ContextReader(IAddressBar? addresses, Func<bool> enabled, TimeSpan timeout)
    {
        this.addresses = addresses; this.enabled = enabled; this.timeout = timeout;
    }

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
        return Describe((int)pid, title, hwnd);
    }

    public Task<CaptureContext> ReadAsync(FrontApp? app, CancellationToken ct)
    {
        if (app is null) return Task.FromResult(new CaptureContext(null, null, null));
        var basic = new CaptureContext(app.DisplayName ?? app.ProcessName, string.IsNullOrWhiteSpace(app.WindowTitle) ? null : app.WindowTitle, null);
        if (addresses is null || app.Window == 0 || !BrowserAddress.IsBrowser(app.ProcessName) || !enabled())
            return Task.FromResult(basic);
        return WithAddressAsync(basic, addresses, app.Window, ct);
    }

    async Task<CaptureContext> WithAddressAsync(CaptureContext basic, IAddressBar bar, nint window, CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref reading, 1, 0) != 0)
        {
            Log.Info("page lookup skipped: the last one hasn't finished");
            return basic;
        }
        var read = Task.Run(() =>
        {
            try { return bar.Read(window); }
            finally { Volatile.Write(ref reading, 0); }
        }, CancellationToken.None);
        try
        {
            return basic with { Url = BrowserAddress.WebUrl(await read.WaitAsync(timeout, ct)) };
        }
        catch (TimeoutException)
        {
            Log.Info("page lookup timed out");
            return basic;
        }
        catch (OperationCanceledException) { return basic; }
        catch (Exception e)
        {
            Log.Warn("page lookup failed: {E}", e);
            return basic;
        }
    }

    /// <summary>
    /// A process as a <see cref="FrontApp"/>: its name, and the executable's description ("Microsoft
    /// Edge", "Windows Explorer"), which reads better than its product name ("Microsoft® Windows®
    /// Operating System" for many). Elevated processes may not open: then only the name is known.
    /// </summary>
    internal static FrontApp? Describe(int pid, string? title, nint window = 0)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return new FrontApp(process.ProcessName, DisplayName(process), title, window);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return null; }
    }

    /// <summary>The executable's description, then its product name; null when the process won't open.</summary>
    internal static string? DisplayName(Process process)
    {
        try
        {
            if (process.MainModule?.FileName is { } path) return DisplayName(path);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException) { }
        return null;
    }

    internal static string? DisplayName(string exePath)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            return NonBlank(info.FileDescription) ?? NonBlank(info.ProductName);
        }
        catch (Exception e) when (e is FileNotFoundException or ArgumentException) { return null; }
    }

    static string? NonBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

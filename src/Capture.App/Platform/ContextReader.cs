using System.Diagnostics;
using Capture.Core;
using Capture.Core.Inputs;

namespace Capture.App.Platform;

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
    readonly Lock gate = new();
    /// <summary>
    /// The address read under way. Only one runs at a time, so a hung browser costs one thread, not
    /// one per capture; a capture that finds one running waits for it, then reads its own.
    /// </summary>
    Task<string?>? current;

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
        var clock = Stopwatch.StartNew();
        try
        {
            Task<string?>? read = null, busy;
            lock (gate)
            {
                busy = current is { IsCompleted: false } running ? running : null;
                if (busy is null) read = current = Task.Run(() => bar.Read(window), CancellationToken.None);
            }
            if (busy is not null)
            {
                await ((Task)busy).ContinueWith(_ => { }, TaskScheduler.Default).WaitAsync(timeout, ct);
                lock (gate)
                {
                    if (current is { IsCompleted: false }) return basic;
                    read = current = Task.Run(() => bar.Read(window), CancellationToken.None);
                }
            }
            var remaining = timeout - clock.Elapsed;
            if (remaining <= TimeSpan.Zero) return basic;
            return basic with { Url = BrowserAddress.WebUrl(await read!.WaitAsync(remaining, ct)) };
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
    /// A process as a <see cref="FrontApp"/>: its name and readable name. Elevated processes may not
    /// open: then only the name is known.
    /// </summary>
    internal static FrontApp? Describe(int pid, string? title, nint window = 0)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return new FrontApp(process.ProcessName, AppNames.FromProcess(process), title, window);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return null; }
    }
}

namespace Capture.Core.Inputs;

/// <summary>The foreground app at the moment of capture, read before any async work.</summary>
/// <param name="ProcessName">The image name without ".exe", e.g. "msedge".</param>
/// <param name="DisplayName">The product name, e.g. "Microsoft Edge".</param>
/// <param name="Window">The foreground window handle (HWND), so the page address is read from the window that was in front, not whatever is in front later.</param>
public sealed record FrontApp(string ProcessName, string? DisplayName, string? WindowTitle, nint Window = 0);

/// <summary>The context sent with a capture (BEHAVIOR.md §5).</summary>
public sealed record CaptureContext(string? App, string? Window, string? Url);

public interface IContextReader
{
    /// <summary>The foreground app now, or null when there is none.</summary>
    FrontApp? Frontmost();

    /// <summary>
    /// The context for a capture taken while <paramref name="app"/> was in front. Returns at once:
    /// slow work (UI Automation) runs off the calling thread, which may be the UI thread. Never
    /// faults: an abandoned read is not observed, so failures must become a context without them.
    /// </summary>
    Task<CaptureContext> ReadAsync(FrontApp? app, CancellationToken ct);
}

/// <summary>An image someone copied, as the clipboard listener hands it on.</summary>
/// <param name="MarkedScreenshot">The owner was Snipping Tool.</param>
public sealed record CopiedImage(byte[] Data, FrontApp? App, bool MarkedScreenshot);

public interface IClipboardSource
{
    event Action<CopiedImage>? ImageCopied;
    /// <summary>While paused, changes are seen but ignored, and never captured later.</summary>
    bool Paused { get; set; }
}

public interface IScreenshotFolder
{
    /// <summary>A new image file in the folder has stopped growing. Read it; never change it.</summary>
    event Action<string>? FileAppeared;
    string? Path { get; }
    bool Watching { get; }
    void Apply(Settings.FolderWatchMode mode);
}

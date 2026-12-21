namespace Capture.Core.Inputs;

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

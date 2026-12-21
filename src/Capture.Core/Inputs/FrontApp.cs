namespace Capture.Core.Inputs;

/// <summary>The foreground app at the moment of capture, read before any async work.</summary>
/// <param name="ProcessName">The image name without ".exe", e.g. "msedge".</param>
/// <param name="DisplayName">The product name, e.g. "Microsoft Edge".</param>
/// <param name="Window">The foreground window handle (HWND), so the page address is read from the window that was in front, not whatever is in front later.</param>
public sealed record FrontApp(string ProcessName, string? DisplayName, string? WindowTitle, nint Window = 0);

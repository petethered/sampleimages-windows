namespace Capture.Core.Inputs;

/// <summary>The context sent with a capture (BEHAVIOR.md §5).</summary>
public sealed record CaptureContext(string? App, string? Window, string? Url);

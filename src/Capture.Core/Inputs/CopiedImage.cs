namespace Capture.Core.Inputs;

/// <summary>An image someone copied, as the clipboard listener hands it on.</summary>
/// <param name="MarkedScreenshot">The owner was Snipping Tool.</param>
public sealed record CopiedImage(byte[] Data, FrontApp? App, bool MarkedScreenshot);

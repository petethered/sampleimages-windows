namespace Capture.Core.Inputs;

/// <summary>
/// One image from a drop: its bytes, its file name if it had one, and the web address it came from
/// when it was dragged out of a browser (kept as the capture's url context).
/// </summary>
public sealed record DroppedImage(byte[] Data, string? Filename, string? SourceUrl);

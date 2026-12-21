namespace Capture.Core.Image;

/// <summary>A decoded, normalised capture (BEHAVIOR.md §4): PNG or JPEG bytes, at most 25 MB.</summary>
/// <param name="Ext">"png" or "jpg".</param>
/// <param name="PixelHash">Lowercase hex SHA-256 of "{w}x{h}:" and the pixels; the dedupe key.</param>
public sealed record NormalizedImage(byte[] Data, string Mime, string Ext, int Width, int Height, string PixelHash, bool IsScreenshot);

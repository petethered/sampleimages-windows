namespace Capture.Core.Image;

/// <summary>A decoded, normalised capture (BEHAVIOR.md §4): PNG or JPEG bytes, at most 25 MB.</summary>
/// <param name="Ext">"png" or "jpg".</param>
/// <param name="PixelHash">Lowercase hex SHA-256 of "{w}x{h}:" and the pixels; the dedupe key.</param>
public sealed record NormalizedImage(byte[] Data, string Mime, string Ext, int Width, int Height, string PixelHash, bool IsScreenshot);

public interface IImageNormalizer
{
    /// <summary>The normalised image, or null when the bytes aren't a usable image.</summary>
    NormalizedImage? Normalize(byte[] data);
    /// <summary>A JPEG thumbnail, 240 px on the long edge.</summary>
    byte[] Thumbnail(byte[] normalized);
    /// <summary>The image as PNG, for "copy image".</summary>
    byte[] ToPng(byte[] data);
}

public sealed record ImageAnalysis(string Ocr, IReadOnlyList<string> Tags)
{
    public static ImageAnalysis Empty { get; } = new("", []);
}

public interface IImageAnalyzer
{
    Task<ImageAnalysis> AnalyzeAsync(byte[] image, CancellationToken ct);
}

/// <summary>Phase 1: no OCR yet, and no tags on Windows (decision 3).</summary>
public sealed class NoAnalysis : IImageAnalyzer
{
    public Task<ImageAnalysis> AnalyzeAsync(byte[] image, CancellationToken ct) => Task.FromResult(ImageAnalysis.Empty);
}

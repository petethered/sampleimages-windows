namespace Capture.Core.Image;

/// <summary>A band of the image, in scaled pixels, read by OCR on its own.</summary>
/// <param name="Scale">How much the whole image is scaled first (1 unless it's wider than the engine allows).</param>
public sealed record OcrTile(int Top, int Height, double Scale);

/// <summary>
/// Splits an image the OCR engine can't take whole (BEHAVIOR.md §6: "tile very tall images").
/// Too wide: scaled to fit. Too tall: bands at most the engine's limit high, overlapping so a
/// line cut at one band's edge is read whole in the next.
/// </summary>
public static class OcrTiles
{
    /// <summary>Taller than any line of screen text at normal sizes.</summary>
    public const int Overlap = 100;

    public static IReadOnlyList<OcrTile> Plan(int width, int height, int maxDimension)
    {
        if (width <= 0 || height <= 0 || maxDimension <= Overlap) return [];
        var scale = width > maxDimension ? (double)maxDimension / width : 1.0;
        var scaledHeight = Math.Max(1, (int)Math.Round(height * scale));
        var tiles = new List<OcrTile>();
        for (var top = 0; ; top += maxDimension - Overlap)
        {
            var h = Math.Min(maxDimension, scaledHeight - top);
            tiles.Add(new OcrTile(top, h, scale));
            if (top + h >= scaledHeight) return tiles;
        }
    }
}

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Capture.Core;
using Capture.Core.Image;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Capture.App.Platform;

/// <summary>
/// The text in an image, through Windows.Media.Ocr (BEHAVIOR.md §6): the user's installed OCR
/// languages only, lines joined with "\n", very tall images read in tiles. No tags (decision 3).
/// Any failure gives empty text. Runs on the caller's thread pool thread, never the UI thread.
/// </summary>
public sealed class WindowsOcr : IImageAnalyzer
{
    /// <summary>The display names of the OCR languages Windows has installed, e.g. "English (United States)".</summary>
    public static IReadOnlyList<string> InstalledLanguages()
    {
        try { return [.. OcrEngine.AvailableRecognizerLanguages.Select(l => l.DisplayName)]; }
        catch (COMException) { return []; }
    }

    public async Task<ImageAnalysis> AnalyzeAsync(byte[] image, CancellationToken ct)
    {
        try
        {
            var engine = Engine();
            if (engine is null) return ImageAnalysis.Empty;

            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(image.AsBuffer()).AsTask(ct);
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct);
            int width = (int)decoder.PixelWidth, height = (int)decoder.PixelHeight;
            var lines = new List<string>();
            var tiles = OcrTiles.Plan(width, height, (int)OcrEngine.MaxImageDimension);
            for (var i = 0; i < tiles.Count; i++)
            {
                var tile = tiles[i];
                ct.ThrowIfCancellationRequested();
                var scaledWidth = (uint)Math.Max(1, Math.Round(width * tile.Scale));
                var transform = new BitmapTransform
                {
                    ScaledWidth = scaledWidth,
                    ScaledHeight = (uint)Math.Max(1, Math.Round(height * tile.Scale)),
                    InterpolationMode = BitmapInterpolationMode.Fant,
                    Bounds = new BitmapBounds { X = 0, Y = (uint)tile.Top, Width = scaledWidth, Height = (uint)tile.Height },
                };
                using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                    transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(ct);
                var result = await engine.RecognizeAsync(bitmap).AsTask(ct);
                foreach (var line in result.Lines)
                    if (OwnedBy(line, tile, first: i == 0, last: i == tiles.Count - 1)) lines.Add(line.Text);
            }
            return new ImageAnalysis(string.Join("\n", lines), []);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) when (e is COMException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            Log.Warn("text recognition failed: {E}", e);
            return ImageAnalysis.Empty;
        }
    }

    /// <summary>
    /// Neighbouring tiles share an overlap band: each line belongs to the tile where its middle is
    /// away from the shared edge, so a line cut by one tile's edge is taken whole from the other.
    /// </summary>
    static bool OwnedBy(OcrLine line, OcrTile tile, bool first, bool last)
    {
        if (line.Words.Count == 0) return false;
        var middle = (line.Words.Min(w => w.BoundingRect.Top) + line.Words.Max(w => w.BoundingRect.Bottom)) / 2;
        return (first || middle >= OcrTiles.Overlap / 2.0) && (last || middle < tile.Height - OcrTiles.Overlap / 2.0);
    }

    /// <summary>The language text is read in (the first of the user's languages with OCR), or null.</summary>
    public static string? ActiveLanguage()
    {
        try { return Engine()?.RecognizerLanguage.DisplayName; }
        catch (COMException) { return null; }
    }

    static OcrEngine? Engine() => OcrEngine.TryCreateFromUserProfileLanguages() ?? FirstInstalled();

    /// <summary>When none of the user's languages has OCR, any installed OCR language beats none.</summary>
    static OcrEngine? FirstInstalled() =>
        OcrEngine.AvailableRecognizerLanguages.FirstOrDefault() is Language l ? OcrEngine.TryCreateFromLanguage(l) : null;
}

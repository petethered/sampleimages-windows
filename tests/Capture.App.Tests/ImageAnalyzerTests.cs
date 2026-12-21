using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Capture.App.Platform;
using Capture.Core.Image;

namespace Capture.App.Tests;

/// <summary>OCR through Windows.Media.Ocr. Needs an installed OCR language (English on this PC and on CI).</summary>
public class ImageAnalyzerTests
{
    readonly WindowsOcr ocr = new();

    [Fact]
    public async Task OcrReadsRenderedText()
    {
        RequireOcr();
        var result = await ocr.AnalyzeAsync(Text("Error 502 Bad Gateway"), CancellationToken.None);
        Assert.Contains("502", result.Ocr);
        Assert.Contains("Bad Gateway", result.Ocr);
    }

    [Fact]
    public async Task LinesAreJoinedWithNewlines()
    {
        RequireOcr();
        var result = await ocr.AnalyzeAsync(Text("First line here\nSecond line here"), CancellationToken.None);
        Assert.Equal(["First line here", "Second line here"], result.Ocr.Split('\n'));
    }

    [Fact]
    public async Task TagsAreAlwaysEmpty()
    {
        RequireOcr();
        Assert.Empty((await ocr.AnalyzeAsync(Text("Error 502 Bad Gateway"), CancellationToken.None)).Tags);
    }

    [Fact]
    public async Task BlankImageGivesEmptyText()
    {
        await RequireWorkingOcrAsync();
        byte[] png = [];
        Sta.Run(() => png = ImageFixtures.Encode(ImageFixtures.Blocks(), "png"));
        Assert.Equal("", (await ocr.AnalyzeAsync(png, CancellationToken.None)).Ocr);
    }

    [Fact]
    public async Task NotAnImageGivesEmptyText()
    {
        await RequireWorkingOcrAsync();
        Assert.Equal(ImageAnalysis.Empty, await ocr.AnalyzeAsync("not an image"u8.ToArray(), CancellationToken.None));
    }

    /// <summary>
    /// For the tests that expect no text: the same analyzer reads a line of text first, so their empty result
    /// is about the image, not an engine that reads nothing.
    /// </summary>
    async Task RequireWorkingOcrAsync()
    {
        RequireOcr();
        Assert.Contains("502", (await ocr.AnalyzeAsync(Text("Error 502 Bad Gateway"), CancellationToken.None)).Ocr);
    }

    [Fact]
    public async Task ReadsTextBelowTheFirstTile()
    {
        RequireOcr();
        // Taller than the engine's largest image, so the text is only in a later tile.
        var height = (int)Windows.Media.Ocr.OcrEngine.MaxImageDimension + 3000;
        var result = await ocr.AnalyzeAsync(Text("Deep down text", width: 900, height: height, top: height - 1500), CancellationToken.None);
        Assert.Contains("Deep down text", result.Ocr);
        Assert.Single(result.Ocr.Split('\n'), l => l.Contains("Deep down"));
    }

    [Fact]
    public async Task LineAcrossATileEdgeIsReadOnce()
    {
        RequireOcr();
        // The first tile ends at the engine's limit: this line is cut by it, and read whole in the next tile.
        var max = (int)Windows.Media.Ocr.OcrEngine.MaxImageDimension;
        var result = await ocr.AnalyzeAsync(Text("Straddling line here", width: 900, height: max + 2000, top: max - 20), CancellationToken.None);
        Assert.Equal(["Straddling line here"], result.Ocr.Split('\n'));
    }

    [Fact]
    public void InstalledLanguagesAreListed()
    {
        RequireOcr();
        Assert.NotEmpty(WindowsOcr.InstalledLanguages());
    }

    /// <summary>Windows Server (CI) may have no OCR language: those runs skip rather than fail.</summary>
    internal static void RequireOcr()
    {
        if (WindowsOcr.InstalledLanguages().Count == 0) Assert.Skip("no OCR language installed on this machine");
    }

    /// <summary>Black text on white, as a PNG, rendered by WPF.</summary>
    internal static byte[] Text(string text, int width = 900, int height = 200, int top = 40)
    {
        byte[] png = [];
        Sta.Run(() =>
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
                var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 32, Brushes.Black, 1.0);
                dc.DrawText(formatted, new Point(30, top));
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            png = ImageFixtures.Encode(bitmap, "png");
        });
        return png;
    }
}

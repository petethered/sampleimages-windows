using System.Windows.Media;
using System.Windows.Media.Imaging;
using Capture.App.Platform;

namespace Capture.App.Tests;

public class ImageNormalizerTests
{
    readonly WicImageNormalizer normalizer = new();

    [Fact]
    public void PngPassesThroughUnchanged()
    {
        var png = ImageFixtures.Encode(ImageFixtures.Blocks(), "png");
        var n = normalizer.Normalize(png)!;
        Assert.Equal(png, n.Data);
        Assert.Equal("image/png", n.Mime);
        Assert.Equal("png", n.Ext);
        Assert.Equal((320, 200), (n.Width, n.Height));
        Assert.False(n.IsScreenshot);
    }

    [Fact]
    public void JpegPassesThroughUnchanged()
    {
        var jpeg = ImageFixtures.Encode(ImageFixtures.Blocks(), "jpeg");
        var n = normalizer.Normalize(jpeg)!;
        Assert.Equal(jpeg, n.Data);
        Assert.Equal("image/jpeg", n.Mime);
        Assert.Equal("jpg", n.Ext);
    }

    [Theory]
    [InlineData("tiff")]
    [InlineData("bmp")]
    [InlineData("gif")]
    public void TiffBecomesPNG(string format)
    {
        var n = normalizer.Normalize(ImageFixtures.Encode(ImageFixtures.Blocks(), format))!;
        Assert.Equal("image/png", n.Mime);
        Assert.Equal("png", n.Ext);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], n.Data[..4]);
    }

    [Fact]
    public void SamePixelsSameHashAcrossFormats()
    {
        var image = ImageFixtures.Blocks(seed: 3);
        var fromPng = normalizer.Normalize(ImageFixtures.Encode(image, "png"))!;
        var fromTiff = normalizer.Normalize(ImageFixtures.Encode(image, "tiff"))!;
        var fromBmp = normalizer.Normalize(ImageFixtures.Encode(image, "bmp"))!;
        Assert.Equal(fromPng.PixelHash, fromTiff.PixelHash);
        Assert.Equal(fromPng.PixelHash, fromBmp.PixelHash);
        Assert.Matches("^[0-9a-f]{64}$", fromPng.PixelHash);
    }

    [Fact]
    public void DifferentPixelsDifferentHash() =>
        Assert.NotEqual(
            normalizer.Normalize(ImageFixtures.Encode(ImageFixtures.Blocks(seed: 1), "png"))!.PixelHash,
            normalizer.Normalize(ImageFixtures.Encode(ImageFixtures.Blocks(seed: 2), "png"))!.PixelHash);

    [Fact]
    public void OversizeFitsUnderCap()
    {
        var png = ImageFixtures.Encode(ImageFixtures.Noise(1600, 1200), "png");
        Assert.True(png.Length > 2_000_000);
        var n = normalizer.Normalize(png, maxBytes: 2_000_000)!;
        Assert.True(n.Data.Length <= 2_000_000);
        Assert.Equal("image/jpeg", n.Mime);
        Assert.Equal("jpg", n.Ext);
        Assert.Equal((n.Width, n.Height), ImageFixtures.Size(n.Data));
    }

    [Fact]
    public void GarbageThrows()
    {
        Assert.Null(normalizer.Normalize("hello"u8.ToArray()));
        Assert.Null(normalizer.Normalize([]));
    }

    [Fact]
    public void ThumbnailLongEdgeIs240()
    {
        var thumb = normalizer.Thumbnail(ImageFixtures.Encode(ImageFixtures.Blocks(1200, 600), "png"));
        Assert.Equal((240, 120), ImageFixtures.Size(thumb));
        Assert.Equal([0xFF, 0xD8], thumb[..2]);
    }

    [Fact]
    public void SmallImagesAreNotEnlargedForThumbnails() =>
        Assert.Equal((100, 50), ImageFixtures.Size(normalizer.Thumbnail(ImageFixtures.Encode(ImageFixtures.Blocks(100, 50), "png"))));

    [Fact]
    public async Task DecodesForAnalysis()
    {
        ImageAnalyzerTests.RequireOcr();
        // A BMP is normalised to PNG or JPEG; OCR must read what Normalize hands on.
        var bmp = ImageFixtures.Encode(BitmapFrame.Create(new PngBitmapDecoder(new MemoryStream(ImageAnalyzerTests.Text("Error 502 Bad Gateway")),
            BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0]), "bmp");
        var n = normalizer.Normalize(bmp)!;
        Assert.Contains("502", (await new WindowsOcr().AnalyzeAsync(n.Data, CancellationToken.None)).Ocr);
    }

    [Fact(Skip = "mac only: Windows has no screenshot marker; screenshots are known by their source")]
    public void MacOSScreenshotMarkerDetected() { }

    [Fact(Skip = "mac only: Windows has no screenshot marker; screenshots are known by their source")]
    public void MarkerSurvivesTIFFConversion() { }

    [Fact]
    public void ToPngReencodesJpeg()
    {
        var png = normalizer.ToPng(ImageFixtures.Encode(ImageFixtures.Blocks(), "jpeg"));
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], png[..4]);
        Assert.Equal((320, 200), ImageFixtures.Size(png));
    }

    // --- Clipboard DIBs ---------------------------------------------------------------

    [Fact]
    public void DibWithZeroAlphaBecomesOpaque()
    {
        var png = WicImageNormalizer.DibToPng(ImageFixtures.Dib(ImageFixtures.Blocks(4, 4), v5: true, alpha: 0))!;
        var px = ImageFixtures.Pixels(png);
        for (var i = 3; i < px.Length; i += 4) Assert.Equal(255, px[i]);
        Assert.NotEqual(0, px[0] | px[1] | px[2]);
    }

    [Fact]
    public void PlainDibIsOpaque()
    {
        var png = WicImageNormalizer.DibToPng(ImageFixtures.Dib(ImageFixtures.Blocks(4, 4), v5: false, alpha: 0))!;
        var px = ImageFixtures.Pixels(png);
        for (var i = 3; i < px.Length; i += 4) Assert.Equal(255, px[i]);
    }

    [Fact]
    public void RealAlphaIsKept()
    {
        var png = WicImageNormalizer.DibToPng(ImageFixtures.Dib(ImageFixtures.Blocks(4, 4), v5: true, alpha: 128))!;
        Assert.Equal(128, ImageFixtures.Pixels(png)[3]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BottomUpDibIsNotFlipped(bool topDown)
    {
        // Red top row, blue bottom row.
        var px = new byte[2 * 2 * 4];
        byte[] red = [0, 0, 255, 255], blue = [255, 0, 0, 255];
        red.CopyTo(px, 0); red.CopyTo(px, 4); blue.CopyTo(px, 8); blue.CopyTo(px, 12);
        var source = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, px, 8);
        var png = WicImageNormalizer.DibToPng(ImageFixtures.Dib(source, topDown: topDown))!;
        var outPx = ImageFixtures.Pixels(png);
        Assert.Equal(red, outPx[..4]);
        Assert.Equal(blue, outPx[8..12]);
    }

    [Fact]
    public void SnippingToolPngAndDibHashTheSame()
    {
        var image = ImageFixtures.Blocks(seed: 7);
        var fromPng = normalizer.Normalize(ImageFixtures.Encode(image, "png"))!;
        var fromDib = normalizer.Normalize(WicImageNormalizer.DibToPng(ImageFixtures.Dib(image, v5: true, alpha: 0))!)!;
        Assert.Equal(fromPng.PixelHash, fromDib.PixelHash);
    }

    [Fact]
    public void GarbageDibGivesNull()
    {
        Assert.Null(WicImageNormalizer.DibToPng([1, 2, 3]));
        Assert.Null(WicImageNormalizer.DibToPng(new byte[60]));
    }
}

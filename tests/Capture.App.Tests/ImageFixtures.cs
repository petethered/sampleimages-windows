using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Capture.App.Tests;

/// <summary>Generated test images with distinct pixels, like the Mac's Fixtures.swift.</summary>
public static class ImageFixtures
{
    /// <summary>Opaque coloured blocks; a different seed gives different pixels.</summary>
    public static BitmapSource Blocks(int width = 320, int height = 200, int seed = 0)
    {
        var px = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 4;
                var block = (x / 40 + y / 40 * 7 + seed * 13) % 9;
                px[i] = (byte)(block * 28);            // B
                px[i + 1] = (byte)(255 - block * 20);  // G
                px[i + 2] = (byte)((block * 57 + seed * 31) % 256); // R
                px[i + 3] = 255;
            }
        return Frozen(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, px, width * 4));
    }

    /// <summary>Random opaque pixels: compresses badly, for the size-cap tests.</summary>
    public static BitmapSource Noise(int width, int height)
    {
        var px = new byte[width * height * 4];
        new Random(42).NextBytes(px);
        for (var i = 3; i < px.Length; i += 4) px[i] = 255;
        return Frozen(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, px, width * 4));
    }

    public static byte[] Encode(BitmapSource source, string format, int quality = 80)
    {
        BitmapEncoder encoder = format switch
        {
            "png" => new PngBitmapEncoder(),
            "jpeg" => new JpegBitmapEncoder { QualityLevel = quality },
            "tiff" => new TiffBitmapEncoder(),
            "bmp" => new BmpBitmapEncoder(),
            "gif" => new GifBitmapEncoder(),
            _ => throw new ArgumentException(format),
        };
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// A clipboard DIB body (no file header): 32 bpp BGRA rows, bottom-up unless <paramref name="topDown"/>.
    /// With <paramref name="v5"/>, a BITMAPV5HEADER with BI_BITFIELDS and an alpha mask, as apps put on
    /// CF_DIBV5. <paramref name="alpha"/> overrides every pixel's alpha (0 = the junk-alpha case).
    /// </summary>
    public static byte[] Dib(BitmapSource source, bool v5 = true, byte? alpha = null, bool topDown = false)
    {
        var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        bgra.CopyPixels(px, stride, 0);
        if (alpha is { } a) for (var i = 3; i < px.Length; i += 4) px[i] = a;

        var headerSize = v5 ? 124 : 40;
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write(headerSize);
        bw.Write(w);
        bw.Write(topDown ? -h : h);
        bw.Write((short)1);       // planes
        bw.Write((short)32);      // bits per pixel
        bw.Write(v5 ? 3 : 0);     // BI_BITFIELDS : BI_RGB
        bw.Write(px.Length);
        bw.Write(2835); bw.Write(2835);
        bw.Write(0); bw.Write(0);
        if (v5)
        {
            bw.Write(0x00FF0000); bw.Write(0x0000FF00); bw.Write(0x000000FF); bw.Write(unchecked((int)0xFF000000));
            bw.Write(0x73524742);                 // LCS_sRGB
            bw.Write(new byte[36]);               // endpoints
            bw.Write(0); bw.Write(0); bw.Write(0); // gamma
            bw.Write(4); bw.Write(0); bw.Write(0); bw.Write(0); // intent, profile data/size, reserved
        }
        for (var row = 0; row < h; row++)
        {
            var srcRow = topDown ? row : h - 1 - row;
            bw.Write(px, srcRow * stride, stride);
        }
        return ms.ToArray();
    }

    public static (int Width, int Height) Size(byte[] data)
    {
        var frame = BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        return (frame.PixelWidth, frame.PixelHeight);
    }

    /// <summary>Every pixel as BGRA, top row first.</summary>
    public static byte[] Pixels(byte[] data)
    {
        var frame = BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var px = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
        bgra.CopyPixels(px, bgra.PixelWidth * 4, 0);
        return px;
    }

    static BitmapSource Frozen(BitmapSource b) { b.Freeze(); return b; }
}

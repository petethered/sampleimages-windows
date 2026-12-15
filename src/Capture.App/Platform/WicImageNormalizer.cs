using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Capture.Core.Image;

namespace Capture.App.Platform;

/// <summary>
/// Turns clipboard or file bytes into something the API accepts (BEHAVIOR.md §4), with WPF's WIC
/// codecs. PNG and JPEG under the cap pass through unchanged; other formats become PNG; anything
/// over the cap becomes JPEG at quality 90, shrinking by 0.75 until it fits. Safe on any thread.
/// </summary>
public sealed class WicImageNormalizer : IImageNormalizer
{
    public const long MaxBytes = 26_214_400;
    const int ThumbEdge = 240;
    const int ShrinkSteps = 12;

    public NormalizedImage? Normalize(byte[] data) => Normalize(data, MaxBytes);

    internal NormalizedImage? Normalize(byte[] data, long maxBytes)
    {
        if (Decode(data) is not var (frame, container)) return null;
        string hash;
        try { hash = PixelHash(frame); }
        catch (Exception e) when (IsDecodeFailure(e)) { return null; }
        NormalizedImage Result(byte[] bytes, bool jpeg, BitmapSource image) =>
            new(bytes, jpeg ? "image/jpeg" : "image/png", jpeg ? "jpg" : "png", image.PixelWidth, image.PixelHeight, hash, false);

        var isPng = container == Container.Png;
        var isJpeg = container == Container.Jpeg;
        if ((isPng || isJpeg) && data.Length <= maxBytes) return Result(data, isJpeg, frame);
        if (!isPng && !isJpeg && Encode(frame, png: true) is { } png && png.Length <= maxBytes) return Result(png, false, frame);

        BitmapSource current = Opaque(frame);
        for (var step = 0; step < ShrinkSteps; step++)
        {
            var jpeg = Encode(current, png: false, quality: 90);
            if (jpeg.Length <= maxBytes) return Result(jpeg, true, current);
            int w = Math.Max(1, (int)(current.PixelWidth * 0.75)), h = Math.Max(1, (int)(current.PixelHeight * 0.75));
            if (w >= current.PixelWidth) break;
            current = Scaled(current, w, h);
        }
        Capture.Core.Log.Warn("image never fit under the cap ({N} bytes)", data.Length);
        return null;
    }

    /// <summary>A JPEG (quality 80) whose long edge is 240 px, never enlarged, orientation applied.</summary>
    public byte[] Thumbnail(byte[] normalized)
    {
        if (Decode(normalized) is not var (frame, _)) return [];
        BitmapSource image = Oriented(frame);
        var scale = Math.Min(1.0, (double)ThumbEdge / Math.Max(image.PixelWidth, image.PixelHeight));
        if (scale < 1)
            image = Scaled(image, Math.Max(1, (int)Math.Round(image.PixelWidth * scale)), Math.Max(1, (int)Math.Round(image.PixelHeight * scale)));
        return Encode(Opaque(image), png: false, quality: 80);
    }

    public byte[] ToPng(byte[] data) =>
        Decode(data) is var (frame, container) ? (container == Container.Png ? data : Encode(frame, png: true)) : [];

    /// <summary>
    /// A clipboard <c>CF_DIB</c>/<c>CF_DIBV5</c> body (a BITMAPINFO with no file header) as PNG, or
    /// null if it can't be read. Honours bottom-up and top-down rows. An alpha channel that is zero
    /// everywhere is junk (many apps leave it so) and becomes opaque.
    /// </summary>
    public static byte[]? DibToPng(byte[] dib)
    {
        if (dib.Length < 40) return null;
        var headerSize = BitConverter.ToInt32(dib, 0);
        if (headerSize < 40 || headerSize > dib.Length) return null;
        int bitCount = BitConverter.ToInt16(dib, 14), compression = BitConverter.ToInt32(dib, 16), colorsUsed = BitConverter.ToInt32(dib, 32);
        var masks = headerSize == 40 ? compression switch { 3 => 12, 6 => 16, _ => 0 } : 0;
        var colors = colorsUsed > 0 ? colorsUsed : bitCount is > 0 and <= 8 ? 1 << bitCount : 0;
        var pixelOffset = 14 + headerSize + masks + colors * 4;
        if (pixelOffset > dib.Length + 14 || colors < 0) return null;

        var file = new byte[14 + dib.Length];
        file[0] = (byte)'B'; file[1] = (byte)'M';
        BitConverter.GetBytes(file.Length).CopyTo(file, 2);
        BitConverter.GetBytes(pixelOffset).CopyTo(file, 10);
        dib.CopyTo(file, 14);
        if (Decode(file) is not var (frame, _)) return null;

        try
        {
            var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
            var px = new byte[(long)stride * h];
            bgra.CopyPixels(px, stride, 0);
            var anyAlpha = false;
            for (var i = 3; i < px.Length && !anyAlpha; i += 4) anyAlpha = px[i] != 0;
            if (!anyAlpha) for (var i = 3; i < px.Length; i += 4) px[i] = 255;
            var fixedUp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, stride);
            return Encode(fixedUp, png: true);
        }
        catch (Exception e) when (IsDecodeFailure(e)) { return null; }
    }

    /// <summary>
    /// A PNG as a CF_DIBV5 body for apps that don't read PNG from the clipboard: 32 bpp BGRA,
    /// bottom-up, BI_BITFIELDS with an alpha mask. Null if the PNG can't be read.
    /// </summary>
    public static byte[]? PngToDib(byte[] png)
    {
        if (Decode(png) is not var (frame, _)) return null;
        var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
        var px = new byte[(long)stride * h];
        bgra.CopyPixels(px, stride, 0);
        using var ms = new MemoryStream(124 + px.Length);
        using var bw = new BinaryWriter(ms);
        bw.Write(124); bw.Write(w); bw.Write(h); bw.Write((short)1); bw.Write((short)32);
        bw.Write(3); bw.Write(px.Length); bw.Write(2835); bw.Write(2835); bw.Write(0); bw.Write(0);
        bw.Write(0x00FF0000); bw.Write(0x0000FF00); bw.Write(0x000000FF); bw.Write(unchecked((int)0xFF000000));
        bw.Write(0x73524742);              // LCS_sRGB
        bw.Write(new byte[36 + 12]);       // endpoints, gamma
        bw.Write(4); bw.Write(0); bw.Write(0); bw.Write(0);
        for (var row = h - 1; row >= 0; row--) bw.Write(px, row * stride, stride);
        return ms.ToArray();
    }

    // --- Helpers ---
    enum Container { Png, Jpeg, Other }

    /// <summary>The first frame, decoded now and frozen, or null when the bytes aren't an image WIC reads.</summary>
    static (BitmapFrame Frame, Container Container)? Decode(byte[] data)
    {
        if (data.Length == 0) return null;
        try
        {
            var decoder = BitmapDecoder.Create(new MemoryStream(data, writable: false),
                BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) return null;
            var frame = decoder.Frames[0];
            if (frame.PixelWidth <= 0 || frame.PixelHeight <= 0) return null;
            frame.Freeze();
            var container = decoder switch
            {
                PngBitmapDecoder => Container.Png,
                JpegBitmapDecoder => Container.Jpeg,
                _ => Container.Other,
            };
            return (frame, container);
        }
        catch (Exception e) when (IsDecodeFailure(e)) { return null; }
    }

    static bool IsDecodeFailure(Exception e) =>
        e is NotSupportedException or FileFormatException or ArgumentException or IOException or COMException
            or OverflowException or InvalidOperationException or OutOfMemoryException;

    /// <summary>
    /// Lowercase hex SHA-256 of "{w}x{h}:" and the pixels as premultiplied BGRA, row-major. Only
    /// compared with hashes from this same code, so it needn't match the Mac's RGBA bytes.
    /// </summary>
    static string PixelHash(BitmapSource frame)
    {
        var pbgra = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
        int w = pbgra.PixelWidth, h = pbgra.PixelHeight, stride = w * 4;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(Encoding.UTF8.GetBytes($"{w}x{h}:"));
        const int band = 256;
        var buffer = new byte[(long)stride * Math.Min(band, h)];
        for (var y = 0; y < h; y += band)
        {
            var rows = Math.Min(band, h - y);
            pbgra.CopyPixels(new Int32Rect(0, y, w, rows), buffer, stride, 0);
            sha.AppendData(buffer, 0, stride * rows);
        }
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    static byte[] Encode(BitmapSource image, bool png, int quality = 90)
    {
        BitmapEncoder encoder = png ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = quality };
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    /// <summary>JPEG has no alpha: flatten to 24-bit colour.</summary>
    static BitmapSource Opaque(BitmapSource image)
    {
        var bgr = new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0);
        bgr.Freeze();
        return bgr;
    }

    static BitmapSource Scaled(BitmapSource image, int width, int height)
    {
        var scaled = new TransformedBitmap(image, new ScaleTransform((double)width / image.PixelWidth, (double)height / image.PixelHeight));
        scaled.Freeze();
        return scaled;
    }

    /// <summary>Applies the EXIF orientation of a JPEG, if it has one.</summary>
    static BitmapSource Oriented(BitmapFrame frame)
    {
        ushort orientation = 1;
        try
        {
            if (frame.Metadata is BitmapMetadata meta && meta.GetQuery("System.Photo.Orientation") is ushort o) orientation = o;
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or COMException) { }
        var transform = orientation switch
        {
            3 => new RotateTransform(180),
            6 => new RotateTransform(90),
            8 => new RotateTransform(270),
            _ => null,
        };
        if (transform is null) return frame;
        var rotated = new TransformedBitmap(frame, transform);
        rotated.Freeze();
        return rotated;
    }
}

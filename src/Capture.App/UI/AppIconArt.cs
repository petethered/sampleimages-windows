using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Capture.App.UI;

/// <summary>
/// Capture's app icon, direction A "Viewfinder link": the same shapes as mac/Resources/art/AppIcon.svg
/// (an orange rounded square, four white viewfinder corners, a chain link), drawn with WPF. It is the
/// tray icon and, rendered by <see cref="Ico"/>, Assets/AppIcon.ico (the exe, taskbar and window icon).
/// The Mac's 1024 canvas keeps a 100-unit margin for macOS's grid; Windows icons fill more of the square,
/// so the view is cropped to the body plus <see cref="Margin"/>.
/// </summary>
public static class AppIconArt
{
    const double Margin = 16;
    const double ViewStart = 100 - Margin, ViewSize = 824 + 2 * Margin;

    const string Strokes =
        "M262 390 V310 A48 48 0 0 1 310 262 H390 " +
        "M634 262 H714 A48 48 0 0 1 762 310 V390 " +
        "M762 634 V714 A48 48 0 0 1 714 762 H634 " +
        "M390 762 H310 A48 48 0 0 1 262 714 V634 " +
        "M478 546 l-38 38 a62 62 0 0 1 -88 -88 l66 -66 a62 62 0 0 1 88 0 " +
        "M546 478 l38 -38 a62 62 0 0 1 88 88 l-66 66 a62 62 0 0 1 -88 0";

    /// <summary>The sizes Windows asks an .ico for, from the tray (16) to large Explorer icons (256).</summary>
    public static readonly int[] IcoSizes = [16, 20, 24, 32, 40, 48, 64, 256];

    /// <summary>Draws the art into a <paramref name="size"/> square at the origin.</summary>
    public static void Draw(DrawingContext dc, double size, double opacity = 1)
    {
        var scale = size / ViewSize;
        dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, -ViewStart * scale, -ViewStart * scale));
        dc.PushOpacity(opacity);
        var body = new LinearGradientBrush(Color.FromRgb(0xE8, 0x68, 0x3D), Color.FromRgb(0xC9, 0x48, 0x20), 90);
        dc.DrawRoundedRectangle(body, null, new Rect(100, 100, 824, 824), 185, 185);
        var pen = new Pen(Brushes.White, 52) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        dc.DrawGeometry(null, pen, Geometry.Parse(Strokes));
        dc.Pop();
        dc.Pop();
    }

    /// <summary>The art as a <paramref name="size"/>-pixel square PNG with a transparent outside.</summary>
    public static byte[] RenderPng(int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) Draw(dc, size);
        return Png(visual, size);
    }

    internal static byte[] Png(Visual visual, int size)
    {
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var png = new MemoryStream();
        encoder.Save(png);
        return png.ToArray();
    }

    /// <summary>An .ico file holding a PNG frame for each of <see cref="IcoSizes"/>.</summary>
    public static byte[] Ico()
    {
        var frames = IcoSizes.Select(RenderPng).ToArray();
        using var ico = new MemoryStream();
        using var w = new BinaryWriter(ico);
        w.Write((ushort)0);
        w.Write((ushort)1);
        w.Write((ushort)frames.Length);
        var offset = 6 + 16 * frames.Length;
        for (var i = 0; i < frames.Length; i++)
        {
            var size = IcoSizes[i];
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)0);     // no palette
            w.Write((byte)0);     // reserved
            w.Write((ushort)1);   // colour planes
            w.Write((ushort)32);  // bits per pixel
            w.Write(frames[i].Length);
            w.Write(offset);
            offset += frames[i].Length;
        }
        foreach (var frame in frames) w.Write(frame);
        w.Flush();
        return ico.ToArray();
    }
}

using System.Drawing;
using Capture.App.UI;

namespace Capture.App.Tests;

public class AppIconArtTests
{
    static readonly string Ico = Path.Combine(AppContext.BaseDirectory, "AppIcon.ico");

    static bool IsAccent(Color c) => c.A > 200 && c.R > 170 && c.G is > 50 and < 130 && c.B < 90;

    static Bitmap Decode(byte[] png) => new(new MemoryStream(png));

    [Fact]
    public void RenderedIconIsTheOrangeViewfinder() => Sta.Run(() =>
    {
        using var bitmap = Decode(AppIconArt.RenderPng(64));
        Assert.Equal(64, bitmap.Width);
        Assert.True(IsAccent(bitmap.GetPixel(32, 10)), "the body is the accent orange");
        // The white link strokes cross the middle.
        var white = 0;
        for (var x = 20; x < 44; x++)
            if (bitmap.GetPixel(x, x).R > 230 && bitmap.GetPixel(x, x).B > 230) white++;
        Assert.True(white > 3, $"only {white} white pixels along the link");
        Assert.True(bitmap.GetPixel(0, 0).A < 20, "the corners are transparent (rounded body)");
    });

    [Fact]
    public void IcoHasEveryWindowsSize() => Sta.Run(() =>
    {
        var bytes = AppIconArt.Ico();
        Assert.Equal(new[] { 16, 20, 24, 32, 40, 48, 64, 256 }, IcoSizes(bytes));
    });

    [Fact]
    public void CommittedIcoMatchesTheArt() => Sta.Run(() =>
    {
        // Set CAPTURE_WRITE_ICON=1 to regenerate src/Capture.App/Assets/AppIcon.ico after changing AppIconArt.
        if (Environment.GetEnvironmentVariable("CAPTURE_WRITE_ICON") == "1")
        {
            var source = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..",
                "src", "Capture.App", "Assets", "AppIcon.ico"));
            File.WriteAllBytes(source, AppIconArt.Ico());
        }
        Assert.True(File.Exists(Ico), "AppIcon.ico is copied next to the tests");
        var committed = File.ReadAllBytes(Ico);
        Assert.Equal(new[] { 16, 20, 24, 32, 40, 48, 64, 256 }, IcoSizes(committed));
        using var icon = new Icon(Ico, 32, 32);
        using var bitmap = icon.ToBitmap();
        Assert.True(IsAccent(bitmap.GetPixel(16, 5)), "the committed icon is the orange art");
    });

    [Fact]
    public void ExeCarriesTheAppIcon()
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "Capture.exe");
        Assert.True(File.Exists(exe));
        using var icon = Icon.ExtractAssociatedIcon(exe)!;
        using var bitmap = icon.ToBitmap();
        Assert.True(IsAccent(bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 6)), "Capture.exe shows the orange icon");
    }

    static int[] IcoSizes(byte[] ico)
    {
        var count = BitConverter.ToUInt16(ico, 4);
        return Enumerable.Range(0, count).Select(i => ico[6 + 16 * i] is 0 ? 256 : ico[6 + 16 * i]).ToArray();
    }
}

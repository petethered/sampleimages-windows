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
            var source = TestPaths.Repo("src", "Capture.App", "Assets", "AppIcon.ico");
            File.WriteAllBytes(source, AppIconArt.Ico());
        }
        Assert.True(File.Exists(Ico), "AppIcon.ico is copied next to the tests");
        var committed = File.ReadAllBytes(Ico);
        Assert.Equal(new[] { 16, 20, 24, 32, 40, 48, 64, 256 }, IcoSizes(committed));
        using var icon = new Icon(Ico, 32, 32);
        using var bitmap = icon.ToBitmap();
        Assert.True(IsAccent(bitmap.GetPixel(16, 5)), "the committed icon is the orange art");
        // And it is today's art, not an older drawing: every solid pixel matches a fresh render.
        using var art = Decode(AppIconArt.RenderPng(32));
        var differ = 0;
        for (var y = 0; y < 32; y++)
            for (var x = 0; x < 32; x++)
            {
                Color a = art.GetPixel(x, y), b = bitmap.GetPixel(x, y);
                if (a.A < 200 || b.A < 200) continue;
                if (Math.Abs(a.R - b.R) > 24 || Math.Abs(a.G - b.G) > 24 || Math.Abs(a.B - b.B) > 24) differ++;
            }
        Assert.True(differ <= 10, $"{differ} pixels of the committed 32 px icon differ from the art (CAPTURE_WRITE_ICON=1 regenerates it)");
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

    /// <summary>
    /// Every logo the share package carries. The plain names are what the manifest names, and resources.pri counts
    /// them as the scale-100 candidates; the scale- and targetsize-qualified ones are what the shell asks it for.
    /// The Win11 share flyout draws the small logo at a target size, and without those it showed no icon (1.0.5).
    /// </summary>
    public static TheoryData<string, int> ShareLogos()
    {
        var logos = new TheoryData<string, int> { { "Square44x44Logo.png", 44 }, { "Square150x150Logo.png", 150 }, { "StoreLogo.png", 50 } };
        foreach (var (scale, px) in new[] { (125, 55), (150, 66), (200, 88), (400, 176) })
            logos.Add($"Square44x44Logo.scale-{scale}.png", px);
        foreach (var target in new[] { 16, 24, 32, 48, 256 })
        {
            logos.Add($"Square44x44Logo.targetsize-{target}.png", target);
            logos.Add($"Square44x44Logo.targetsize-{target}_altform-unplated.png", target);
        }
        logos.Add("Square150x150Logo.scale-200.png", 300);
        logos.Add("StoreLogo.scale-200.png", 100);
        return logos;
    }

    [Theory]
    [MemberData(nameof(ShareLogos))]
    public void SharePackageLogosAreTheArt(string name, int size) => Sta.Run(() =>
    {
        var path = TestPaths.Repo("packaging", "share", "Assets", name);
        // Set CAPTURE_WRITE_ICON=1 to regenerate them too.
        if (Environment.GetEnvironmentVariable("CAPTURE_WRITE_ICON") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, AppIconArt.RenderPng(size));
        }
        Assert.True(File.Exists(path), $"{name} is missing (CAPTURE_WRITE_ICON=1 makes it)");
        using var bitmap = new Bitmap(path);
        Assert.Equal(size, bitmap.Width);
        Assert.Equal(size, bitmap.Height);
        Assert.True(IsAccent(bitmap.GetPixel(size / 2, size / 8)), $"{name} is the orange art");
    });

    static int[] IcoSizes(byte[] ico)
    {
        var count = BitConverter.ToUInt16(ico, 4);
        return Enumerable.Range(0, count).Select(i => ico[6 + 16 * i] is 0 ? 256 : ico[6 + 16 * i]).ToArray();
    }
}

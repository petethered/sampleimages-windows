using Capture.App.UI;

namespace Capture.App.Tests;

public class TrayIconTests
{
    [Fact]
    public void GlyphFontIsOneInstalledFamily()
    {
        // GDI+ (which draws the generated icon) takes one family name, not a fallback list.
        var name = TrayIcon.GlyphFont();
        Assert.DoesNotContain(",", name);
        using var gdi = new System.Drawing.FontFamily(name);
        Assert.Equal(name, gdi.Name);
    }

    [Theory]
    [InlineData(TrayState.Idle, "", "SampleImages")]
    [InlineData(TrayState.Uploading, "", "SampleImages: uploading")]
    [InlineData(TrayState.Warning, "", "SampleImages: needs attention")]
    [InlineData(TrayState.Paused, "", "SampleImages: paused")]
    public void GlyphAndTooltipPerState(TrayState state, string glyph, string tooltip)
    {
        Assert.Equal(glyph, TrayIcon.Glyph(state));
        Assert.Equal(tooltip, TrayIcon.Tooltip(state));
    }
}

public class TrayIconImageTests
{
    [Fact]
    public void IdleIconIsTheAppIcon() => Sta.Run(() =>
    {
        using var icon = TrayIcon.IconFor(TrayState.Idle);
        using var bitmap = icon.ToBitmap();
        var top = bitmap.GetPixel(16, 4);
        Assert.True(top.R > 170 && top.G is > 50 and < 130 && top.B < 90, $"top middle is {top}, not the accent orange");
        Assert.True(IsAccentOrWhite(bitmap.GetPixel(26, 26)), "no badge while idle");
    });

    [Theory]
    [InlineData(TrayState.Uploading)]
    [InlineData(TrayState.Warning)]
    [InlineData(TrayState.Paused)]
    public void OtherStatesWearABadge(TrayState state) => Sta.Run(() =>
    {
        using var icon = TrayIcon.IconFor(state);
        using var bitmap = icon.ToBitmap();
        var notArt = 0;
        for (var y = 20; y < 32; y++)
            for (var x = 20; x < 32; x++)
                if (bitmap.GetPixel(x, y) is var c && c.A > 128 && !IsAccentOrWhite(c)) notArt++;
        Assert.True(notArt > 15, $"only {notArt} badge pixels in the bottom-right corner");
    });

    [Fact]
    public void PausedIconIsFaded() => Sta.Run(() =>
    {
        using var icon = TrayIcon.IconFor(TrayState.Paused);
        using var bitmap = icon.ToBitmap();
        Assert.True(bitmap.GetPixel(16, 4).A < 160, "paused fades the art");
    });

    static bool IsAccentOrWhite(System.Drawing.Color c) =>
        c.A < 40 || (c.R > 170 && c.B < 120) || (c.R > 200 && c.G > 200 && c.B > 200);
}

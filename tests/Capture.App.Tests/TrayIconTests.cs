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
    [InlineData(TrayState.Idle, "", "Capture")]
    [InlineData(TrayState.Uploading, "", "Capture: uploading")]
    [InlineData(TrayState.Warning, "", "Capture: needs attention")]
    [InlineData(TrayState.Paused, "", "Capture: paused")]
    public void GlyphAndTooltipPerState(TrayState state, string glyph, string tooltip)
    {
        Assert.Equal(glyph, TrayIcon.Glyph(state));
        Assert.Equal(tooltip, TrayIcon.Tooltip(state));
    }
}

public class TrayIconImageTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IconImageHasTheGlyph(bool light) => Sta.Run(() =>
    {
        using var icon = TrayIcon.IconFor(TrayState.Idle, light);
        using var bitmap = icon.ToBitmap();
        var inked = 0;
        for (var y = 0; y < bitmap.Height; y++)
            for (var x = 0; x < bitmap.Width; x++)
                if (bitmap.GetPixel(x, y).A > 128) inked++;
        Assert.True(inked > 30, $"only {inked} visible pixels in a {bitmap.Width}x{bitmap.Height} icon");
    });
}

using Capture.Core.Inputs;
using Capture.Core.Settings;
using static Capture.Core.Inputs.ClipboardFilter;

namespace Capture.Core.Tests;

public class PasteboardFilterTests
{
    static ClipboardSnapshot Snap(string[] formats, string[]? files = null, string? foreground = null,
        uint? history = null, uint? cloud = null, string? owner = null) =>
        new(formats.ToHashSet(), files ?? [], foreground, owner, history, cloud);

    /// <summary>name, snapshot, expected decision (null = any skip).</summary>
    public static TheoryData<string, ClipboardSnapshot, ClipboardDecision?> Cases => new()
    {
        { "exclude-from-monitoring + png", Snap([ExcludeMonitor, Png]), null },
        { "history disallowed + png", Snap(["CanIncludeInClipboardHistory", Png], history: 0), null },
        { "cloud disallowed + png", Snap(["CanUploadToCloudClipboard", Png], cloud: 0), null },
        { "history allowed + png", Snap(["CanIncludeInClipboardHistory", Png], history: 1), new ClipboardDecision.ReadFormat(Png) },
        { "self marker", Snap([SelfMarker, Png]), null },
        { "marker with a copied file", Snap([ExcludeMonitor, HDrop], files: [@"C:\a.png"]), null },
        { "excluded foreground", Snap([Png], foreground: "1Password"), null },
        { "excluded foreground, any case, .exe", Snap([Png], foreground: "1password.EXE"), null },
        { "png + dibv5", Snap([DibV5, Png], foreground: "WindowsTerminal"), new ClipboardDecision.ReadFormat(Png) },
        { "dibv5 + dib", Snap([Dib, DibV5]), new ClipboardDecision.ReadFormat(DibV5) },
        { "dib only", Snap([Dib]), new ClipboardDecision.ReadFormat(Dib) },
        { "text only", Snap(["CF_UNICODETEXT"]), null },
        { "file: one png, with an icon dib", Snap([HDrop, Dib], files: [@"C:\shots\a.PNG"], foreground: "explorer"), new ClipboardDecision.ReadFile(@"C:\shots\a.PNG") },
        { "file: pdf", Snap([HDrop, Dib], files: [@"C:\a.pdf"], foreground: "explorer"), null },
        { "file: text with an icon dib", Snap([HDrop, Dib], files: [@"C:\a.txt"], foreground: "explorer"), null },
        { "two files", Snap([HDrop], files: [@"C:\a.png", @"C:\b.jpg"], foreground: "explorer"), null },
        { "hdrop with no files", Snap([HDrop, Png]), null },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Decide(string name, ClipboardSnapshot snapshot, ClipboardDecision? expected)
    {
        var decision = ClipboardFilter.Decide(snapshot, AppSettings.DefaultExcludedApps);
        if (expected is not null) Assert.Equal(expected, decision);
        else Assert.True(decision is ClipboardDecision.Skip, $"{name}: expected skip, got {decision}");
    }

    [Theory]
    [InlineData("SnippingTool", true)]
    [InlineData("ScreenClippingHost", true)]
    [InlineData("snippingtool.exe", true)]
    [InlineData("notepad", false)]
    [InlineData(null, false)]
    public void SnippingToolOwnerMarksScreenshot(string? process, bool expected) =>
        Assert.Equal(expected, ClipboardFilter.IsSnippingTool(process));

    [Fact]
    public void ImageExtensions()
    {
        foreach (var ok in new[] { "a.png", "a.JPG", "a.jpeg", "a.bmp", "a.gif", "a.tif", "a.tiff", "a.heic", "a.webp" })
            Assert.True(ImageFiles.IsImageExtension(ok), ok);
        foreach (var no in new[] { "a.pdf", "a.txt", "a", "a.png.lnk" })
            Assert.False(ImageFiles.IsImageExtension(no), no);
    }
}

using Capture.Core.Api;
using Capture.Core.Clipboard;

namespace Capture.Core.Tests;

public class AIPasteFormatterTests
{
    static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    // 2026-12-14 09:57:00 UTC
    static readonly DateTimeOffset When = DateTimeOffset.FromUnixTimeSeconds(1_797_242_220);

    static string Format(string? app = "Terminal", string? window = null, string? url = null, string ocr = "",
                         string[]? tags = null, CaptureKind kind = CaptureKind.Screenshot, string link = "L") =>
        AiPasteFormatter.Format(
            new CaptureMeta(kind, When.ToUnixTimeSeconds(), app, window, url, ocr, tags ?? [], null),
            kind, When, link, Utc);

    [Fact]
    public void FullBlock() =>
        Assert.Equal(
            "Screenshot (Terminal — \"ssh user@host\", 2026-12-14 09:57):\n" +
            "https://capture.sampleimages.com/i/7fKq2ZxN9mWb4RtY.png?t=…\n" +
            "Text in image: \"Error 502 Bad Gateway …\"\n" +
            "Tags: terminal, error message",
            Format(window: "ssh user@host", ocr: "Error 502 Bad Gateway …", tags: ["terminal", "error message"],
                   link: "https://capture.sampleimages.com/i/7fKq2ZxN9mWb4RtY.png?t=…"));

    [Fact]
    public void NoWindowNoQuotes() =>
        Assert.StartsWith("Screenshot (Preview, 2026-12-14 09:57):\nL", Format(app: "Preview"));

    [Fact]
    public void NoAppOrWindowJustDate() =>
        Assert.Equal("Screenshot (2026-12-14 09:57):\nL", Format(app: null));

    [Fact]
    public void WindowOnlyIsQuoted() =>
        Assert.StartsWith("Screenshot (\"Docs\", 2026-12-14 09:57):", Format(app: "  ", window: "Docs"));

    [Fact]
    public void BrowserAddsPageLine() =>
        Assert.Equal("Screenshot (Edge — \"Docs\", 2026-12-14 09:57):\nL\nPage: https://example.com/a",
            Format(app: "Edge", window: "Docs", url: "https://example.com/a"));

    [Fact]
    public void OcrTrimmedTo500WithEllipsis()
    {
        var line = Format(ocr: string.Concat(Enumerable.Repeat("word\n\n  ", 200))).Split('\n')[2];
        var quoted = line["Text in image: \"".Length..^1];
        Assert.Equal(501, quoted.Length);
        Assert.EndsWith("…", quoted);
        Assert.DoesNotContain("  ", quoted);
        Assert.DoesNotContain("\n", quoted);
    }

    [Fact]
    public void EmptyOcrAndTagsOmitLines() =>
        Assert.Equal("Screenshot (Terminal, 2026-12-14 09:57):\nL", Format(ocr: "  \n "));

    [Fact]
    public void AtMostEightTags() =>
        Assert.EndsWith("Tags: t1, t2, t3, t4, t5, t6, t7, t8",
            Format(app: null, tags: [.. Enumerable.Range(1, 12).Select(i => $"t{i}")]));

    [Fact]
    public void ClipboardKindSaysImage() =>
        Assert.StartsWith("Image (", Format(app: null, kind: CaptureKind.Clipboard));

    [Fact]
    public void UsesTheGivenTimeZone() =>
        Assert.Contains("2026-12-14 10:57", AiPasteFormatter.Format(
            new CaptureMeta(CaptureKind.Screenshot, 0, null, null, null, "", [], null), CaptureKind.Screenshot, When, "L",
            TimeZoneInfo.CreateCustomTimeZone("plus1", TimeSpan.FromHours(1), "plus1", "plus1")));
}

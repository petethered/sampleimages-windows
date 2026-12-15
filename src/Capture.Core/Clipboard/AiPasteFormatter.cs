using System.Globalization;
using System.Text.RegularExpressions;
using Capture.Core.Api;

namespace Capture.Core.Clipboard;

/// <summary>
/// The "Copy for AI paste" block (BEHAVIOR.md §8.1): the link plus enough context for a remote
/// Claude session to know what it's looking at. Byte-identical to the Mac's.
/// </summary>
public static partial class AiPasteFormatter
{
    public const int OcrLimit = 500;
    public const int TagLimit = 8;

    public static string Format(CaptureMeta meta, CaptureKind kind, DateTimeOffset createdAt, string link, TimeZoneInfo zone)
    {
        var source = new List<string>(2);
        var app = NonBlank(meta.App);
        var window = NonBlank(meta.Window);
        if (app is not null && window is not null) source.Add($"{app} — \"{window}\"");
        else if (app is not null) source.Add(app);
        else if (window is not null) source.Add($"\"{window}\"");
        source.Add(TimeZoneInfo.ConvertTime(createdAt, zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));

        var word = kind == CaptureKind.Screenshot ? "Screenshot" : "Image";
        var lines = new List<string> { $"{word} ({string.Join(", ", source)}):", link };
        if (NonBlank(meta.Url) is { } url) lines.Add($"Page: {url}");
        var ocr = Whitespace().Replace(meta.Ocr, " ").Trim();
        if (ocr.Length > 0)
        {
            var info = new StringInfo(ocr);
            var cut = info.LengthInTextElements > OcrLimit ? info.SubstringByTextElements(0, OcrLimit) + "…" : ocr;
            lines.Add($"Text in image: \"{cut}\"");
        }
        if (meta.Tags.Count > 0) lines.Add("Tags: " + string.Join(", ", meta.Tags.Take(TagLimit)));
        return string.Join("\n", lines);
    }

    static string? NonBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}

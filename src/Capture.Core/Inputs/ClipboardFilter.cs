namespace Capture.Core.Inputs;

/// <summary>What to do with a clipboard change.</summary>
public abstract record ClipboardDecision
{
    /// <summary>Read the one copied image file.</summary>
    public sealed record ReadFile(string Path) : ClipboardDecision;
    /// <summary>Read this clipboard format.</summary>
    public sealed record ReadFormat(string Format) : ClipboardDecision;
    public sealed record Skip(string Reason) : ClipboardDecision;
}

/// <summary>Decides whether a clipboard change is an image to capture (BEHAVIOR.md §3). Pure, so it's tested directly.</summary>
public static class ClipboardFilter
{
    public const string Png = "PNG";
    public const string DibV5 = "CF_DIBV5";
    public const string Dib = "CF_DIB";
    public const string HDrop = "CF_HDROP";
    /// <summary>Password managers set this to say "don't record this".</summary>
    public const string ExcludeMonitor = "ExcludeClipboardContentFromMonitorProcessing";
    public const string HistoryFormat = "CanIncludeInClipboardHistory";
    public const string CloudFormat = "CanUploadToCloudClipboard";
    /// <summary>The private format the app adds to its own clipboard writes.</summary>
    public const string SelfMarker = "Capture.Own";

    /// <summary>Image formats in order of preference.</summary>
    static readonly string[] ImageFormats = [Png, DibV5, Dib];

    /// <summary>Snipping Tool's processes (the app, and the overlay that does the snip).</summary>
    static readonly string[] SnippingTool = ["SnippingTool", "ScreenClippingHost"];

    public static ClipboardDecision Decide(ClipboardSnapshot s, IReadOnlyList<string> excludedApps)
    {
        // Markers first, before anything else is looked at, file paths included.
        if (s.Formats.Contains(ExcludeMonitor)) return new ClipboardDecision.Skip("marked do-not-record");
        if (s.Formats.Contains(SelfMarker)) return new ClipboardDecision.Skip("own write");
        if (s.CanIncludeInClipboardHistory == 0) return new ClipboardDecision.Skip("marked not for history");
        if (s.CanUploadToCloudClipboard == 0) return new ClipboardDecision.Skip("marked not for cloud");
        if (ProcessName(s.ForegroundProcess) is { } front && excludedApps.Any(a => string.Equals(ProcessName(a), front, StringComparison.OrdinalIgnoreCase)))
            return new ClipboardDecision.Skip("excluded app");
        // Copied files: judge the files only. Explorer also puts an icon image on the clipboard.
        if (s.Formats.Contains(HDrop))
        {
            if (s.Files is not [var file]) return new ClipboardDecision.Skip("not a single file");
            return ImageFiles.IsImageExtension(file) ? new ClipboardDecision.ReadFile(file) : new ClipboardDecision.Skip("file isn't an image");
        }
        foreach (var format in ImageFormats)
            if (s.Formats.Contains(format)) return new ClipboardDecision.ReadFormat(format);
        return new ClipboardDecision.Skip("no image");
    }

    /// <summary>Whether the clipboard owner is Snipping Tool, so the image counts as a screenshot.</summary>
    public static bool IsSnippingTool(string? process) =>
        ProcessName(process) is { } name && SnippingTool.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>A process name without ".exe".</summary>
    static string? ProcessName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null
        : name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
}

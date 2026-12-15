namespace Capture.Core.Inputs;

/// <summary>
/// What the clipboard holds, without reading any data: the formats present, copied file paths,
/// the foreground and owner processes, and the values of the do-not-record DWORD formats.
/// </summary>
/// <param name="CanIncludeInClipboardHistory">The DWORD in that format, if present.</param>
/// <param name="CanUploadToCloudClipboard">The DWORD in that format, if present.</param>
public sealed record ClipboardSnapshot(
    IReadOnlySet<string> Formats,
    IReadOnlyList<string> Files,
    string? ForegroundProcess,
    string? OwnerProcess,
    uint? CanIncludeInClipboardHistory,
    uint? CanUploadToCloudClipboard);

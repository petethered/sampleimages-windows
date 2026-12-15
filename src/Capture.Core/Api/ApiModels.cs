namespace Capture.Core.Api;

/// <summary>How a capture was made, as the API stores it ("screenshot" | "clipboard").</summary>
public enum CaptureKind { Screenshot, Clipboard }

/// <summary>The context sent with an upload (swagger <c>CaptureMeta</c>, API.md §5.1).</summary>
public sealed record CaptureMeta(
    CaptureKind Kind,
    long CreatedAt,
    string? App,
    string? Window,
    string? Url,
    string Ocr,
    IReadOnlyList<string> Tags,
    string? Filename);

/// <summary>The parts of the API's <c>Capture</c> the app uses.</summary>
/// <param name="Url">The default link: <c>ShareUrl</c> when shared, otherwise <c>PrivateUrl</c>.</param>
public sealed record RemoteCapture(
    string PublicId,
    string Url,
    string ShareUrl,
    string PrivateUrl,
    bool Shared,
    long CreatedAt,
    CaptureKind? Kind = null,
    RemoteContext? Context = null);

/// <summary>The parts of a capture's <c>context</c> the menu, search and AI paste need.</summary>
public sealed record RemoteContext(string? App, string? Window, string? Url, string Ocr, IReadOnlyList<string> Tags);

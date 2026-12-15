using System.Text.Json.Serialization;

namespace Capture.Core.Api;

/// <summary>How a capture was made, as the API stores it ("screenshot" | "clipboard").</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CaptureKind>))]
public enum CaptureKind
{
    [JsonStringEnumMemberName("screenshot")] Screenshot,
    [JsonStringEnumMemberName("clipboard")] Clipboard,
}

/// <summary>The context sent with an upload (swagger <c>CaptureMeta</c>, API.md §5.1).</summary>
public sealed record CaptureMeta(
    [property: JsonRequired] CaptureKind Kind,
    [property: JsonRequired] long CreatedAt,
    string? App,
    string? Window,
    string? Url,
    string Ocr,
    IReadOnlyList<string> Tags,
    string? Filename)
{
    /// <summary>The API's field limits. The server cuts silently, but cutting here keeps meta under its 1 MB cap.</summary>
    public static class Limit
    {
        public const int App = 200, Window = 1000, Url = 4000, Ocr = 100_000, TagCount = 50, TagLength = 100, Filename = 500;
    }

    /// <summary>A copy cut down to the API's limits (UTF-16 units, never splitting a surrogate pair).</summary>
    public CaptureMeta Truncated() => this with
    {
        App = Cut(App, Limit.App),
        Window = Cut(Window, Limit.Window),
        Url = Cut(Url, Limit.Url),
        Ocr = Cut(Ocr, Limit.Ocr)!,
        Tags = [.. Tags.Take(Limit.TagCount).Select(t => Cut(t, Limit.TagLength)!)],
        Filename = Cut(Filename, Limit.Filename),
    };

    internal static string? Cut(string? s, int max)
    {
        if (s is null || s.Length <= max) return s;
        return char.IsHighSurrogate(s[max - 1]) ? s[..(max - 1)] : s[..max];
    }

    public bool Equals(CaptureMeta? other) =>
        other is not null && Kind == other.Kind && CreatedAt == other.CreatedAt && App == other.App && Window == other.Window
        && Url == other.Url && Ocr == other.Ocr && Tags.SequenceEqual(other.Tags) && Filename == other.Filename;

    public override int GetHashCode() => HashCode.Combine(Kind, CreatedAt, App, Window, Url, Ocr, Tags.Count, Filename);
}

/// <summary>The parts of the API's <c>Capture</c> the app uses.</summary>
/// <param name="Url">The default link: <c>ShareUrl</c> when shared, otherwise <c>PrivateUrl</c>.</param>
public sealed record RemoteCapture(
    [property: JsonRequired] string PublicId,
    [property: JsonRequired] string Url,
    [property: JsonRequired] string ShareUrl,
    [property: JsonRequired] string PrivateUrl,
    [property: JsonRequired] bool Shared,
    [property: JsonRequired] long CreatedAt,
    CaptureKind? Kind = null,
    RemoteContext? Context = null);

/// <summary>The parts of a capture's <c>context</c> the menu, search and AI paste need.</summary>
public sealed record RemoteContext(string? App, string? Window, string? Url, string Ocr, IReadOnlyList<string> Tags)
{
    public bool Equals(RemoteContext? other) =>
        other is not null && App == other.App && Window == other.Window && Url == other.Url && Ocr == other.Ocr
        && Tags.SequenceEqual(other.Tags);

    public override int GetHashCode() => HashCode.Combine(App, Window, Url, Ocr, Tags.Count);
}

public sealed record SignInResult(string Token, bool EmailVerified);

public sealed record UploadResult(RemoteCapture Capture, bool Existing);

public sealed record Account([property: JsonRequired] string Email, [property: JsonRequired] bool EmailVerified);

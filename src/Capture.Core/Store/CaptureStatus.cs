using System.Text.Json;
using System.Text.Json.Serialization;

namespace Capture.Core.Store;

/// <summary>
/// Where a capture is in its upload. Stored as the Mac does: <c>{"queued":{}}</c>,
/// <c>{"failed":{"_0":"message"}}</c>.
/// </summary>
[JsonConverter(typeof(CaptureStatusConverter))]
public abstract record CaptureStatus
{
    public static CaptureStatus Queued { get; } = new QueuedStatus();
    public static CaptureStatus Uploading { get; } = new UploadingStatus();
    public static CaptureStatus Uploaded { get; } = new UploadedStatus();

    sealed record QueuedStatus : CaptureStatus;
    sealed record UploadingStatus : CaptureStatus;
    sealed record UploadedStatus : CaptureStatus;

    /// <summary>Won't upload without the user's help (too large, wrong type). The message says why.</summary>
    public sealed record Failed(string Message) : CaptureStatus;

    /// <summary>Waiting on the account, such as an unverified email. Rechecked every 5 minutes.</summary>
    public sealed record Held(string Message) : CaptureStatus;

    /// <summary>Still owed an upload attempt (or waiting on one), so it's never pruned.</summary>
    public bool IsPending => this is QueuedStatus or UploadingStatus or Held;
}

sealed class CaptureStatusConverter : JsonConverter<CaptureStatus>
{
    public override CaptureStatus Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var prop = doc.RootElement.EnumerateObject().FirstOrDefault();
        string Message() => prop.Value.TryGetProperty("_0", out var m) ? m.GetString() ?? "" : "";
        return prop.Name switch
        {
            "queued" => CaptureStatus.Queued,
            "uploading" => CaptureStatus.Uploading,
            "uploaded" => CaptureStatus.Uploaded,
            "failed" => new CaptureStatus.Failed(Message()),
            "held" => new CaptureStatus.Held(Message()),
            _ => throw new JsonException("unknown status"),
        };
    }

    public override void Write(Utf8JsonWriter writer, CaptureStatus value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteStartObject(value switch
        {
            CaptureStatus.Failed => "failed",
            CaptureStatus.Held => "held",
            _ when value == CaptureStatus.Uploading => "uploading",
            _ when value == CaptureStatus.Uploaded => "uploaded",
            _ => "queued",
        });
        if (value is CaptureStatus.Failed f) writer.WriteString("_0", f.Message);
        if (value is CaptureStatus.Held h) writer.WriteString("_0", h.Message);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }
}

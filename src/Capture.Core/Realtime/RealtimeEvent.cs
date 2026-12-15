using System.Text.Json;
using System.Text.Json.Serialization;

namespace Capture.Core.Realtime;

public enum RealtimeEventKind { Created, Updated, Deleted, Settings }

/// <summary>
/// A change notice from the account's Ably channel (API.md §6.3). It names what changed and
/// nothing more; the app fetches the capture itself from the API.
/// </summary>
public sealed record RealtimeEvent(RealtimeEventKind Kind, string? PublicId)
{
    /// <summary>The data of one message, or null if it isn't an event this app knows.</summary>
    public static RealtimeEvent? Parse(string data)
    {
        string? type, publicId = null;
        try
        {
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var t) || t.ValueKind != JsonValueKind.String) return null;
            type = t.GetString();
            if (root.TryGetProperty("publicId", out var p) && p.ValueKind == JsonValueKind.String) publicId = p.GetString();
        }
        catch (JsonException) { return null; }

        RealtimeEventKind? kind = type switch
        {
            "capture.created" => RealtimeEventKind.Created,
            "capture.updated" => RealtimeEventKind.Updated,
            "capture.deleted" => RealtimeEventKind.Deleted,
            "settings.updated" => RealtimeEventKind.Settings,
            _ => null,
        };
        if (kind is not { } k) return null;
        if (k == RealtimeEventKind.Settings) return new RealtimeEvent(k, null);
        return IsPublicId(publicId) ? new RealtimeEvent(k, publicId) : null;
    }

    /// <summary>Exactly 16 ASCII letters and digits.</summary>
    public static bool IsPublicId(string? id) => id is { Length: 16 } && id.All(char.IsAsciiLetterOrDigit);
}

/// <summary><c>GET /api/realtime/token?client=windows</c>: a 1-hour, subscribe-only token for the account's channel.</summary>
/// <param name="Expires">Unix milliseconds, by Ably's clock.</param>
/// <param name="Ttl">Milliseconds the token lasts from when it was fetched; refresh is timed from this by the local clock.</param>
public sealed record RealtimeToken(
    [property: JsonRequired] string Token,
    [property: JsonRequired] long Expires,
    long? Ttl,
    [property: JsonRequired] string Channel,
    [property: JsonRequired] string Host);

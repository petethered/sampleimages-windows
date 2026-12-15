namespace Capture.Core.Realtime;

/// <summary>One server-sent event.</summary>
public sealed record SseMessage(string? Id, string Event, string Data);

/// <summary>
/// Reads an SSE stream a line at a time (the <c>text/event-stream</c> format, API.md §6.2):
/// <c>id:</c>, <c>event:</c> and <c>data:</c> fields, a blank line ending each message, <c>:</c>
/// lines being comments (Ably's keepalives). The last id carries over, as the format specifies.
/// </summary>
public sealed class SseParser
{
    string? lastId;
    string? eventName;
    readonly List<string> data = [];

    /// <summary>Feeds one line (no line ending); returns a message when a blank line ends one.</summary>
    public SseMessage? Feed(string line)
    {
        if (line.Length == 0)
        {
            var message = data.Count > 0 ? new SseMessage(lastId, eventName ?? "message", string.Join("\n", data)) : null;
            eventName = null;
            data.Clear();
            return message;
        }
        if (line[0] == ':') return null;
        var colon = line.IndexOf(':');
        var field = colon < 0 ? line : line[..colon];
        var value = colon < 0 ? "" : line[(colon + 1)..];
        if (value.StartsWith(' ')) value = value[1..];
        switch (field)
        {
            case "id": lastId = value; break;
            case "event": eventName = value; break;
            case "data": data.Add(value); break;
        }
        return null;
    }
}

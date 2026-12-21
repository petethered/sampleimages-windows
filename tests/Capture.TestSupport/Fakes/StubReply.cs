using System.Text;
using System.Text.Json;

namespace Capture.Core.Tests;

/// <summary>One canned HTTP answer, or a transport failure.</summary>
public abstract record StubReply
{
    public sealed record Http(int Status, string Body, Dictionary<string, string>? Headers = null) : StubReply;
    public sealed record Failure(Exception Error) : StubReply;
}

/// <summary>A request as the stub saw it, with its body read.</summary>
public sealed record RecordedRequest(string Method, string Path, string Query, Dictionary<string, string> Headers, byte[] Body)
{
    public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;
    public JsonElement Json => JsonDocument.Parse(Body).RootElement;
    public string BodyText => Encoding.UTF8.GetString(Body);
}

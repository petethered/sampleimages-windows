using System.Net;
using System.Text;
using System.Text.Json;
using Capture.Core.Api;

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

/// <summary>Answers requests with scripted replies in order (the last one repeats).</summary>
public sealed class StubHandler(params StubReply[] replies) : HttpMessageHandler
{
    readonly Queue<StubReply> queue = new(replies);
    readonly List<RecordedRequest> requests = [];

    public IReadOnlyList<RecordedRequest> Requests { get { lock (requests) return [.. requests]; } }
    public RecordedRequest? Last => Requests.LastOrDefault();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in request.Headers) headers[h.Key] = string.Join(",", h.Value);
        if (request.Content is not null)
            foreach (var h in request.Content.Headers) headers[h.Key] = string.Join(",", h.Value);
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(ct);
        lock (requests)
            requests.Add(new(request.Method.Method, request.RequestUri!.AbsolutePath, request.RequestUri.Query, headers, body));

        StubReply reply;
        lock (queue) reply = queue.Count > 1 ? queue.Dequeue() : queue.Peek();
        switch (reply)
        {
            case StubReply.Failure f: throw f.Error;
            case StubReply.Http h:
                var response = new HttpResponseMessage((HttpStatusCode)h.Status) { Content = new StringContent(h.Body, Encoding.UTF8, "application/json") };
                foreach (var (k, v) in h.Headers ?? [])
                    if (!response.Headers.TryAddWithoutValidation(k, v)) response.Content.Headers.TryAddWithoutValidation(k, v);
                return response;
            default: throw new InvalidOperationException();
        }
    }
}

public static class Json
{
    public static string Envelope(string data, int code = 200) =>
        $$"""{"meta":{"code":{{code}},"timestamp":1797273334},"data":{{data}}}""";

    public static string ErrorEnvelope(string type, string message = "message", int code = 400) =>
        $$"""{"meta":{"code":{{code}},"timestamp":1797273334,"errorType":"{{type}}","errorMessage":"{{message}}"},"data":null,"error":"{{message}}"}""";

    public const string Capture = """
        {"publicId":"7fKq2ZxN9mWb4RtY","kind":"screenshot","createdAt":1797273334,"uploadedAt":1797273335,
         "width":800,"height":600,"sizeBytes":1234,"mime":"image/png","shared":false,
         "url":"https://capture.sampleimages.com/i/7fKq2ZxN9mWb4RtY.png?t=abc",
         "shareUrl":"https://capture.sampleimages.com/i/7fKq2ZxN9mWb4RtY.png",
         "privateUrl":"https://capture.sampleimages.com/i/7fKq2ZxN9mWb4RtY.png?t=abc",
         "thumbUrl":"https://capture.sampleimages.com/i/7fKq2ZxN9mWb4RtY.thumb.webp?t=abc",
         "originalUrl":"https://capture.sampleimages.com/i/7fKq2ZxN9mWb4RtY.png?t=abc",
         "context":{"app":"Terminal","window":null,"url":null,"ocr":"","tags":[],"userTags":[],"notes":"","filename":null}}
        """;
}

public static class Samples
{
    public static RemoteCapture Remote(string id = "7fKq2ZxN9mWb4RtY", string token = "abc", bool shared = false)
    {
        var share = $"https://capture.sampleimages.com/i/{id}.png";
        var priv = $"{share}?t={token}";
        return new RemoteCapture(id, shared ? share : priv, share, priv, shared, 1_797_273_334);
    }
}

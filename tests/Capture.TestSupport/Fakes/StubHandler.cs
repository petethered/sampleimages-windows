using System.Net;
using System.Text;

namespace Capture.Core.Tests;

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
        // User-Agent's parts go on the wire separated by spaces, not commas.
        if (request.Headers.UserAgent.Count > 0) headers["User-Agent"] = request.Headers.UserAgent.ToString();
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

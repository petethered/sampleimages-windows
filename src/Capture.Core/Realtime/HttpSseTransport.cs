using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;

namespace Capture.Core.Realtime;

/// <summary>
/// An SSE stream over HTTP. Ably sends a keepalive about every 15 s, so 90 s of silence means the
/// line is dead (after sleep, or a dropped Wi-Fi): the read then fails and the client reconnects.
/// </summary>
public sealed class HttpSseTransport(HttpMessageHandler handler, TimeSpan? idleTimeout = null) : ISseTransport
{
    public static TimeSpan DefaultIdleTimeout { get; } = TimeSpan.FromSeconds(90);

    readonly HttpClient http = new(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
    readonly TimeSpan idle = idleTimeout ?? DefaultIdleTimeout;

    public async Task<IAsyncEnumerable<string>> OpenAsync(Uri url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using var connect = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connect.CancelAfter(idle);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, connect.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("realtime connect timed out");
        }
        if (response.StatusCode != HttpStatusCode.OK)
        {
            var status = (int)response.StatusCode;
            response.Dispose();
            throw new HttpRequestException($"realtime answered {status}", null, (HttpStatusCode)status);
        }
        return Lines(response, ct);
    }

    /// <summary>Line by line, blank lines kept (they end SSE messages); null from the reader is the end.</summary>
    async IAsyncEnumerable<string> Lines(HttpResponseMessage response, [EnumeratorCancellation] CancellationToken ct)
    {
        using (response)
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (true)
            {
                string? line;
                using (var wait = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    wait.CancelAfter(idle);
                    try
                    {
                        line = await reader.ReadLineAsync(wait.Token);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw new TimeoutException("realtime stream went quiet");
                    }
                }
                if (line is null) yield break;
                yield return line;
            }
        }
    }
}

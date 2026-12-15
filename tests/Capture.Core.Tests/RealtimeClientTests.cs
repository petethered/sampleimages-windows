using System.Net;
using System.Text;
using Capture.Core.Api;
using Capture.Core.Realtime;
using Microsoft.Extensions.Time.Testing;

namespace Capture.Core.Tests;

/// <summary>One scripted SSE connection step: a line to deliver, a clock move, or a dropped line.</summary>
public abstract record SseStep
{
    public sealed record Line(string Text) : SseStep;
    public sealed record Advance(double Seconds) : SseStep;
    public sealed record Fail : SseStep;
}

/// <summary>Hands out scripted connections in order and records the URLs asked for.</summary>
public sealed class ScriptedTransport(List<List<SseStep>> connections, FakeTimeProvider clock) : ISseTransport
{
    public List<string> Urls { get; } = [];

    public Task<IAsyncEnumerable<string>> OpenAsync(Uri url, CancellationToken ct)
    {
        Urls.Add(url.OriginalString);
        var steps = connections.Count > 0 ? connections[0] : [];
        if (connections.Count > 0) connections.RemoveAt(0);
        return Task.FromResult(Lines(steps));
    }

    async IAsyncEnumerable<string> Lines(List<SseStep> steps)
    {
        await Task.Yield();
        foreach (var step in steps)
        {
            switch (step)
            {
                case SseStep.Line line: yield return line.Text; break;
                case SseStep.Advance a: clock.Advance(TimeSpan.FromSeconds(a.Seconds)); break;
                case SseStep.Fail: throw new HttpRequestException("connection lost");
            }
        }
    }
}

public class RealtimeClientTests
{
    readonly FakeTimeProvider clock = new(DateTimeOffset.FromUnixTimeSeconds(1_797_000_000));
    const string Created = """data: {"type":"capture.created","publicId":"7fKq2ZxN9mWb4RtY"}""";

    static SseStep L(string text) => new SseStep.Line(text);
    static SseStep Adv(double s) => new SseStep.Advance(s);
    static readonly SseStep Fail = new SseStep.Fail();

    sealed record Result(List<RealtimeEvent> Events, List<double> Sleeps, List<string> Urls, List<bool> Connects, int TokensIssued);

    /// <summary>Runs a client over the script until the tokens run out (then it's signed out).</summary>
    async Task<Result> Run(List<List<SseStep>> connections, int tokens, double lifetime = 3600, double skew = 0)
    {
        var issued = 0;
        var api = new FakeApi
        {
            Token = () =>
            {
                if (++issued > tokens) throw new ApiException(ApiErrorKind.Unauthorized, 401);
                var expires = (clock.GetUtcNow().ToUnixTimeMilliseconds()) + (long)((lifetime + skew) * 1000);
                return new RealtimeToken($"tok{issued}", expires, (long)(lifetime * 1000), "capture:abc", "main.realtime.ably.net");
            },
        };
        var transport = new ScriptedTransport(connections, clock);
        var sleeps = new List<double>();
        var events = new List<RealtimeEvent>();
        var connects = new List<bool>();
        var client = new RealtimeClient(api, transport, clock, (d, _) =>
        {
            sleeps.Add(d.TotalSeconds);
            clock.Advance(d);
            return Task.CompletedTask;
        });
        await client.RunAsync(e => { events.Add(e); return Task.CompletedTask; }, again => { connects.Add(again); return Task.CompletedTask; }, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));
        return new Result(events, sleeps, transport.Urls, connects, issued);
    }

    [Fact]
    public async Task DeliversParsedEvents()
    {
        var r = await Run([[L("event: message"), L(Created), L(""), L(":keepalive"), L("")]], tokens: 1);
        Assert.Equal([new RealtimeEvent(RealtimeEventKind.Created, "7fKq2ZxN9mWb4RtY")], r.Events);
        Assert.Equal("https://main.realtime.ably.net/sse?v=1.2&channels=capture:abc&accessToken=tok1&enveloped=false", r.Urls[0]);
    }

    [Fact]
    public async Task TokenErrorFetchesNewTokenWithoutBackoff()
    {
        var r = await Run([[L(":keepalive"), Adv(30), L("event: error"), L("""data: {"code":40142,"statusCode":401}"""), L("")], []], tokens: 2);
        Assert.Equal([1.0], r.Sleeps); // the only wait is after the script's last connection ends
        Assert.Contains("accessToken=tok2", r.Urls[^1]);
    }

    [Fact]
    public async Task TokenErrorRightAfterConnectingBacksOff()
    {
        List<SseStep> err = [L("event: error"), L("""data: {"code":40142}"""), L("")];
        var r = await Run([err, [.. err]], tokens: 2);
        Assert.Equal([1.0, 2.0], r.Sleeps);
    }

    [Fact]
    public async Task RefreshIsTimedFromTtlNotAblysClock()
    {
        // Ably's clock is an hour behind: by `expires` the token looks long dead.
        var r = await Run([[L(":keepalive"), Adv(60), L(":keepalive"), Adv(8 * 60), L(":keepalive"), L(":keepalive")], []],
            tokens: 2, lifetime: 600, skew: -3600);
        Assert.Equal(2, r.Urls.Count);
        Assert.Equal([1.0], r.Sleeps);
    }

    [Fact]
    public async Task NetworkErrorsBackOff1_2_4ThenCapAt60()
    {
        var r = await Run([.. Enumerable.Range(0, 9).Select(_ => new List<SseStep> { Fail })], tokens: 9);
        Assert.Equal([1.0, 2, 4, 8, 16, 32, 60, 60, 60], r.Sleeps);
    }

    [Fact]
    public async Task OtherAblyErrorsBackOff()
    {
        var r = await Run([[L("event: error"), L("""data: {"code":50000}"""), L("")]], tokens: 1);
        Assert.Equal([1.0], r.Sleeps);
    }

    [Fact]
    public async Task BackoffResetsAfterAMinuteLive()
    {
        var r = await Run([[Fail], [Fail], [L(":keepalive"), Adv(61), Fail]], tokens: 3);
        Assert.Equal([1.0, 2, 1], r.Sleeps);
    }

    [Fact]
    public async Task ReconnectsBeforeTokenExpiry()
    {
        // A 10-minute token: by 9 minutes in, the next line triggers a fresh token, no backoff.
        var r = await Run([[L(":keepalive"), Adv(9 * 60), L(":keepalive"), L(":keepalive")], []], tokens: 2, lifetime: 600);
        Assert.Equal(3, r.TokensIssued);
        Assert.Equal([1.0], r.Sleeps);
        Assert.Equal(2, r.Urls.Count);
    }

    [Fact]
    public async Task PassesLastEventWhenResumingQuickly()
    {
        var r = await Run([[L("id: ev-9"), L(Created), L(""), Fail], []], tokens: 2);
        Assert.EndsWith("&lastEvent=ev-9", r.Urls[^1]);
    }

    [Fact]
    public async Task NoLastEventAfterTwoMinutesAway()
    {
        var r = await Run([[L("id: ev-9"), L(Created), L(""), Adv(130), Fail], []], tokens: 2);
        Assert.DoesNotContain("lastEvent", r.Urls[^1]);
    }

    [Fact]
    public async Task UnauthorizedStopsTheClient()
    {
        var r = await Run([], tokens: 0);
        Assert.Empty(r.Urls);
        Assert.Empty(r.Sleeps);
    }

    [Fact]
    public async Task OnConnectSaysWhetherItIsAReconnect()
    {
        var r = await Run([[L(":keepalive"), Fail], [L(":keepalive")]], tokens: 2);
        Assert.Equal([false, true], r.Connects);
    }

    [Fact]
    public async Task CatchUpFailureKeepsTheStream()
    {
        // A catch-up that throws (a full disk) must not end the connection or leak it.
        var api = new FakeApi { Token = () => new RealtimeToken("t", 0, 3_600_000, "c", "h") };
        var transport = new ScriptedTransport([[L(Created), L("")]], clock);
        var events = new List<RealtimeEvent>();
        using var cts = new CancellationTokenSource();
        var client = new RealtimeClient(api, transport, clock, (_, _) => { cts.Cancel(); return Task.CompletedTask; });
        await client.RunAsync(e => { events.Add(e); return Task.CompletedTask; }, _ => throw new IOException("disk full"), cts.Token)
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(events);
    }

    [Fact]
    public async Task QueryValuesAreEscaped()
    {
        var api = new FakeApi { Token = () => new RealtimeToken("a+b/c=d&e", 0, 3_600_000, "capture:x y", "main.realtime.ably.net") };
        var transport = new ScriptedTransport([], clock);
        using var cts = new CancellationTokenSource();
        var client = new RealtimeClient(api, transport, clock, (_, _) => { cts.Cancel(); return Task.CompletedTask; });
        await client.RunAsync(_ => Task.CompletedTask, _ => Task.CompletedTask, cts.Token).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("https://main.realtime.ably.net/sse?v=1.2&channels=capture:x%20y&accessToken=a%2Bb/c%3Dd%26e&enveloped=false", transport.Urls[0]);
    }

    [Fact]
    public async Task CancellingStopsTheClient()
    {
        var api = new FakeApi { Token = () => new RealtimeToken("t", 0, 3_600_000, "c", "h") };
        using var cts = new CancellationTokenSource();
        var client = new RealtimeClient(api, new ScriptedTransport([], clock), clock, async (d, ct) => await Task.Delay(Timeout.Infinite, ct));
        var run = client.RunAsync(_ => Task.CompletedTask, _ => Task.CompletedTask, cts.Token);
        cts.Cancel();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }
}

public class HttpSseTransportTests
{
    /// <summary>Answers with a status and a body stream the test writes to.</summary>
    sealed class StreamHandler(HttpStatusCode status, Stream body) : HttpMessageHandler
    {
        public HttpRequestMessage? Request;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StreamContent(body) });
        }
    }

    static async Task<List<string>> ReadAll(IAsyncEnumerable<string> lines)
    {
        var all = new List<string>();
        await foreach (var line in lines) all.Add(line);
        return all;
    }

    [Fact]
    public async Task BlankLinesEndMessages()
    {
        var body = new MemoryStream(Encoding.UTF8.GetBytes("data: a\n\n:keepalive\n\ndata: b\n\n"));
        var handler = new StreamHandler(HttpStatusCode.OK, body);
        var lines = await ReadAll(await new HttpSseTransport(handler).OpenAsync(new Uri("https://h/sse"), CancellationToken.None));
        Assert.Equal(["data: a", "", ":keepalive", "", "data: b", ""], lines);
        Assert.Equal("text/event-stream", handler.Request!.Headers.Accept.ToString());
    }

    [Fact]
    public async Task CarriageReturnsStripped()
    {
        var body = new MemoryStream(Encoding.UTF8.GetBytes("data: a\r\n\r\n"));
        var lines = await ReadAll(await new HttpSseTransport(new StreamHandler(HttpStatusCode.OK, body)).OpenAsync(new Uri("https://h/sse"), CancellationToken.None));
        Assert.Equal(["data: a", ""], lines);
    }

    [Fact]
    public async Task Non200Fails() =>
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            new HttpSseTransport(new StreamHandler(HttpStatusCode.Unauthorized, new MemoryStream())).OpenAsync(new Uri("https://h/sse"), CancellationToken.None));

    [Fact]
    public async Task IdleStreamTimesOut()
    {
        var pipe = new System.IO.Pipelines.Pipe();
        await pipe.Writer.WriteAsync("data: a\n"u8.ToArray());
        var transport = new HttpSseTransport(new StreamHandler(HttpStatusCode.OK, pipe.Reader.AsStream()), idleTimeout: TimeSpan.FromMilliseconds(200));
        var lines = await transport.OpenAsync(new Uri("https://h/sse"), CancellationToken.None);
        var read = new List<string>();
        await Assert.ThrowsAsync<TimeoutException>(async () => { await foreach (var l in lines) read.Add(l); }).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["data: a"], read);
    }
}

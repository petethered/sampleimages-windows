using System.Text;
using System.Text.Json;
using Capture.Core.Api;

namespace Capture.Core.Realtime;

/// <summary>Delivers an SSE stream as lines. <see cref="HttpSseTransport"/> is the real one; tests script it.</summary>
public interface ISseTransport
{
    /// <summary>Connects (a non-200 answer throws); the lines follow, blank lines included.</summary>
    Task<IAsyncEnumerable<string>> OpenAsync(Uri url, CancellationToken ct);
}

/// <summary>
/// Listens on the account's Ably channel and hands each event to the app (API.md §6).
/// Reconnects by itself, with the Mac's and the web app's rules: a fresh token 60 s before the old
/// one runs out, or at once on Ably's token errors (40140–40149); otherwise it waits 1, 2, 4 … 60 s,
/// starting over after a connection that lasted a minute. A reconnect within two minutes resumes
/// from the last event. Stops when the account is signed out (401); the app starts it again on sign-in.
/// </summary>
public sealed class RealtimeClient(ICaptureApi api, ISseTransport transport, TimeProvider time,
    Func<TimeSpan, CancellationToken, Task>? sleep = null)
{
    static readonly TimeSpan RefreshEarly = TimeSpan.FromSeconds(60);
    static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(60);
    static readonly TimeSpan StableAfter = TimeSpan.FromSeconds(60);
    static readonly TimeSpan ResumeWithin = TimeSpan.FromSeconds(120);
    /// <summary>A token error on a connection younger than this backs off instead of retrying at once.</summary>
    static readonly TimeSpan TokenRetryAfter = TimeSpan.FromSeconds(10);

    readonly Func<TimeSpan, CancellationToken, Task> sleep = sleep ?? ((d, ct) => Task.Delay(d, time, ct));

    enum Ending { TokenExpired, Failed }

    /// <summary>Runs until cancelled or signed out. Never throws.</summary>
    /// <param name="onConnect">Called each time a stream opens; true for a reconnect.</param>
    public async Task RunAsync(Func<RealtimeEvent, Task> onEvent, Func<bool, Task> onConnect, CancellationToken ct)
    {
        var attempt = 0;
        var connections = 0;
        (string Id, DateTimeOffset At)? lastEvent = null;
        while (!ct.IsCancellationRequested)
        {
            RealtimeToken token;
            try
            {
                token = await api.RealtimeTokenAsync(ct);
            }
            catch (ApiException e) when (e.Kind == ApiErrorKind.Unauthorized)
            {
                Log.Info("realtime: signed out, stopping");
                return;
            }
            catch (ApiException e)
            {
                Log.Info("realtime: couldn't start ({K})", e.Kind);
                if (await WaitAsync(attempt++, ct)) continue;
                return;
            }
            catch (OperationCanceledException) { return; }

            var url = $"https://{token.Host}/sse?v=1.2&channels={Escape(token.Channel)}&accessToken={Escape(token.Token)}&enveloped=false";
            if (lastEvent is { } last && time.GetUtcNow() - last.At < ResumeWithin) url += $"&lastEvent={Escape(last.Id)}";
            // Timed from the token's ttl by this PC's clock, so a clock that's off can't cause a refresh
            // loop. Checked as lines arrive: Ably's keepalives come every ~15 s.
            var opened = time.GetUtcNow();
            var refreshAt = token.Ttl is { } ttl
                ? opened + TimeSpan.FromMilliseconds(ttl) - RefreshEarly
                : DateTimeOffset.FromUnixTimeMilliseconds(token.Expires) - RefreshEarly;
            var ending = Ending.Failed;
            try
            {
                var lines = await transport.OpenAsync(new Uri(url), ct);
                try { await onConnect(connections++ > 0); }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // Catch-up failed (a full disk, say): the stream is still good, and the next connect retries it.
                    Log.Warn("realtime: catch-up failed: {E}", e);
                }
                var parser = new SseParser();
                await foreach (var line in lines.WithCancellation(ct))
                {
                    if (time.GetUtcNow() >= refreshAt) { ending = Ending.TokenExpired; break; }
                    if (parser.Feed(line) is not { } message) continue;
                    if (message.Event == "error")
                    {
                        ending = IsTokenError(message.Data) ? Ending.TokenExpired : Ending.Failed;
                        break;
                    }
                    if (message.Id is { } id) lastEvent = (id, time.GetUtcNow());
                    if (message.Event == "message" && RealtimeEvent.Parse(message.Data) is { } ev) await onEvent(ev);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                // The type only: an HTTP error's message can carry the URL, which carries the token.
                Log.Info("realtime: stream ended: {E}", Log.Public(e.GetType().Name));
            }
            if (ct.IsCancellationRequested) return;
            var lived = time.GetUtcNow() - opened;
            if (lived >= StableAfter) attempt = 0;
            if (ending == Ending.TokenExpired && lived >= TokenRetryAfter) attempt = 0;
            else if (!await WaitAsync(attempt++, ct)) return;
        }
    }

    /// <summary>Waits min(2^attempt, 60) s; false if cancelled meanwhile.</summary>
    async Task<bool> WaitAsync(int attempt, CancellationToken ct)
    {
        var delay = TimeSpan.FromSeconds(Math.Min(Math.Pow(2, attempt), MaxBackoff.TotalSeconds));
        try
        {
            await sleep(delay, ct);
            return !ct.IsCancellationRequested;
        }
        catch (OperationCanceledException) { return false; }
    }

    static bool IsTokenError(string data)
    {
        try
        {
            using var doc = JsonDocument.Parse(data);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("code", out var c)
                && c.TryGetInt32(out var code) && code is >= 40140 and < 40150;
        }
        catch (JsonException) { return false; }
    }

    /// <summary>Percent-encodes like the Mac: the URL-query-allowed set minus <c>&amp; = + ? #</c>.</summary>
    static string Escape(string s)
    {
        const string allowed = "-._~!$'()*,/:;@";
        var sb = new StringBuilder(s.Length);
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            var c = (char)b;
            if (b < 0x80 && (char.IsAsciiLetterOrDigit(c) || allowed.Contains(c))) sb.Append(c);
            else sb.Append('%').Append(b.ToString("X2"));
        }
        return sb.ToString();
    }
}

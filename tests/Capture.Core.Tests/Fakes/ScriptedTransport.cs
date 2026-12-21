using Capture.Core.Realtime;
using Microsoft.Extensions.Time.Testing;

namespace Capture.Core.Tests;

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

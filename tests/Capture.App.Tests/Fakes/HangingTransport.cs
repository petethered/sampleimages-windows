using Capture.Core.Realtime;

namespace Capture.App.Tests;

/// <summary>Opens a stream that sends one keepalive, then stays open until cancelled.</summary>
public sealed class HangingTransport : ISseTransport
{
    int opens;
    public int Opens => Volatile.Read(ref opens);
    public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<IAsyncEnumerable<string>> OpenAsync(Uri url, CancellationToken ct)
    {
        Interlocked.Increment(ref opens);
        return Task.FromResult(Lines(ct));
    }

    async IAsyncEnumerable<string> Lines([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        yield return ":keepalive";
        try { await Task.Delay(Timeout.Infinite, ct); }
        finally { Closed.TrySetResult(); }
    }
}

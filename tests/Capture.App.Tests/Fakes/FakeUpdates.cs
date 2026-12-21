using Capture.Core.Updates;

namespace Capture.App.Tests;

public sealed class FakeUpdates : IUpdateSource
{
    public bool Installed { get; init; } = true;
    public string CurrentVersion { get; init; } = "1.0.0";
    public string? Newer { get; set; }
    public bool Fail { get; set; }
    public int Checks;
    public int Installs;
    /// <summary>When set, checks and installs wait for it.</summary>
    public TaskCompletionSource? Gate { get; set; }

    public Task<string?> NewerVersionAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref Checks);
        if (Gate is { } gate) return gate.Task.ContinueWith(_ => Fail ? throw new HttpRequestException("offline") : Newer);
        return Fail ? Task.FromException<string?>(new HttpRequestException("offline")) : Task.FromResult(Newer);
    }

    public Task DownloadAndRestartAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref Installs);
        if (Gate is { } gate) return gate.Task;
        return Fail ? Task.FromException(new HttpRequestException("offline")) : Task.CompletedTask;
    }
}

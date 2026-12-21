using System.IO.Pipes;
using System.Security.Principal;
using Capture.Core;

namespace Capture.App.Platform;

/// <summary>
/// A share that starts a second Capture.exe hands its files to the running copy over a named pipe, then
/// exits. Pipe names are machine-wide, so the name carries the user's SID: each signed-in user's Capture
/// has its own. Both ends are current-user only, and the running copy only accepts paths inside its
/// share inbox, so no other process can make it upload an arbitrary file.
/// </summary>
public static class ShareHandoff
{
    public static string PipeName { get; } = "com.meezer.capturesampleimages.share." + WindowsIdentity.GetCurrent().User?.Value;
    static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(1);
    /// <summary>How long one share may take to arrive once its sender connects.</summary>
    static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);
    static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(1);

    public static IDisposable Listen(string pipeName, string inbox, Action<IReadOnlyList<string>> received)
    {
        var stop = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            var backoff = TimeSpan.FromMilliseconds(500);
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(pipeName, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(stop.Token);
                    backoff = TimeSpan.FromMilliseconds(500);
                    using var reader = new StreamReader(server);
                    // A client that connects and never finishes mustn't hold the only listener.
                    using var read = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    read.CancelAfter(ReadTimeout);
                    var text = await reader.ReadToEndAsync(read.Token);
                    var paths = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Where(p => ShareInbox.Contains(inbox, p)).ToList();
                    if (paths.Count > 0) received(paths);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
                catch (Exception e)
                {
                    // A stalled client (timed out), a broken pipe, or anything unexpected: never end the listener.
                    Log.Warn("share pipe: {E}", e);
                    try { await Task.Delay(backoff, stop.Token); } catch (OperationCanceledException) { return; }
                    backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, MaxBackoff.Ticks));
                }
            }
        });
        return stop;
    }

    /// <summary>False when no copy is listening (Capture isn't running yet, or is busy).</summary>
    public static async Task<bool> TrySendAsync(string pipeName, IReadOnlyList<string> paths)
    {
        try
        {
            await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync((int)ConnectTimeout.TotalMilliseconds);
            await using var writer = new StreamWriter(client);
            await writer.WriteAsync(string.Join('\n', paths));
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { return false; }
    }
}

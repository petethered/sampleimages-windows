using Capture.Core;
using Capture.Core.Auth;
using Capture.Core.Realtime;

namespace Capture.App;

/// <summary>
/// Live updates from other devices (BEHAVIOR.md §13): connects to the account's channel while signed in,
/// catches up on every connect, and reports whether it's connected (<see cref="IAppModelState.Live"/>).
/// </summary>
/// <param name="realtime">None when null: live updates then stay off.</param>
/// <param name="loadAccount">Asks the server about the account when the connection stopped by itself.</param>
internal sealed class RealtimeRunner(IAppModelState model, RealtimeClient? realtime, CaptureEngine engine, ITokenStore tokens,
    Func<Task> loadAccount)
{
    readonly Lock realtimeGate = new();
    CancellationTokenSource? realtimeRun;
    Task? realtimeLoop;

    /// <summary>Connects to the account's channel while signed in; every connect catches up.</summary>
    public void Start()
    {
        if (realtime is null) return;
        lock (realtimeGate)
        {
            if (realtimeRun is not null) return;
            var cts = realtimeRun = new CancellationTokenSource();
            realtimeLoop = Task.Run(async () =>
            {
                try
                {
                    await realtime.RunAsync(e => engine.ApplyAsync(e), async _ =>
                    {
                        SetLive(cts, true);
                        await engine.CatchUpAsync();
                    }, cts.Token);
                }
                catch (Exception e) { Log.Error("live updates stopped: {E}", e); }
                SetLive(cts, false);
                var stoppedByItself = false;
                lock (realtimeGate)
                {
                    if (realtimeRun == cts)
                    {
                        realtimeRun = null;
                        stoppedByItself = true;
                    }
                }
                if (stoppedByItself) cts.Dispose();
                // Stopped by itself: a 401 for the token. Ask the server before signing out.
                if (stoppedByItself && tokens.Read() is not null)
                {
                    try { await loadAccount(); }
                    catch (Exception e) { Log.Error("account check after live updates stopped: {E}", e); }
                }
            });
        }
    }

    /// <summary>Only the current run may change Live: an old one ending after a quick sign-out and sign-in mustn't turn it off.</summary>
    void SetLive(CancellationTokenSource run, bool live) => model.Post(() =>
    {
        CancellationTokenSource? now;
        lock (realtimeGate) now = realtimeRun;
        if (live) { if (now == run) model.Live = true; }
        else if (now == run || now is null) model.Live = false;
    });

    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        Task? loop;
        lock (realtimeGate)
        {
            cts = realtimeRun;
            loop = realtimeLoop;
            realtimeRun = null;
        }
        if (cts is null) return;
        await cts.CancelAsync().ConfigureAwait(false);
        if (loop is not null) await loop.ConfigureAwait(false);
        cts.Dispose();
    }
}

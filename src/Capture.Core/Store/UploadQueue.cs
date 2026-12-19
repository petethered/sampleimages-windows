using System.Threading.Channels;
using Capture.Core.Api;

namespace Capture.Core.Store;

/// <summary>
/// Uploads queued captures one at a time, oldest first (BEHAVIOR.md §7.1). Survives restarts
/// because its state is the records in <see cref="LocalStore"/>.
/// </summary>
public sealed class UploadQueue
{
    public const string HeldMessage = "Verify your email to upload";
    public const string KeptFailing = "The server kept failing on this one.";
    public const string FileMissing = "The image file is missing.";
    public const int MaxBackoffSeconds = 300;
    /// <summary>
    /// Server errors (5xx, rate limits) on one capture before it's marked failed, so it can't
    /// block the queue forever. Network errors don't count: offline is offline for every capture.
    /// </summary>
    public const int ServerErrorCap = 8;
    public static TimeSpan HeldRecheck { get; } = TimeSpan.FromMinutes(5);

    readonly LocalStore store;
    readonly ICaptureApi api;
    readonly TimeProvider time;
    readonly Func<TimeSpan, CancellationToken, Task> delay;
    readonly Channel<bool> wakeups = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    readonly Lock gate = new();
    /// <summary>The backoff wait in progress, so <see cref="Kick"/> can cut it short.</summary>
    CancellationTokenSource? backoff;
    /// <summary>Set by a <see cref="Kick"/> that came while no backoff was running, so the next one ends at once.</summary>
    bool kickedSinceAttempt;
    volatile bool signedOut;

    /// <param name="delay">How to wait out a backoff; tests pass one that returns at once.</param>
    public UploadQueue(LocalStore store, ICaptureApi api, TimeProvider time, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        this.store = store;
        this.api = api;
        this.time = time;
        this.delay = delay ?? ((d, ct) => Task.Delay(d, time, ct));
    }

    /// <summary>Set when the API rejects the token. Nothing uploads until <see cref="ResumeAfterSignIn"/>.</summary>
    public bool SignedOut => signedOut;

    /// <summary>The long-lived loop: drains at start, on every <see cref="Kick"/>, and every 5 minutes.</summary>
    public async Task RunAsync(Func<CaptureRecord, Task> onChange, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var ticker = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try { await Task.Delay(HeldRecheck, time, stop.Token); } catch (OperationCanceledException) { return; }
                wakeups.Writer.TryWrite(true);
            }
        }, CancellationToken.None);
        wakeups.Writer.TryWrite(true);
        try
        {
            while (await wakeups.Reader.WaitToReadAsync(ct))
            {
                wakeups.Reader.TryRead(out _);
                await RequeueHeldAsync();
                await DrainAsync(onChange, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            await stop.CancelAsync();
            await ticker;
        }
    }

    /// <summary>
    /// Asks the loop to look for work now. A backoff wait in progress ends at once and the
    /// attempt count resets: a new capture after the network returns shouldn't wait 5 minutes.
    /// </summary>
    public void Kick()
    {
        lock (gate)
        {
            backoff?.Cancel();
            // Kicked mid-upload, before any wait began: the wait that follows must not swallow it.
            kickedSinceAttempt = backoff is null;
        }
        wakeups.Writer.TryWrite(true);
    }

    /// <summary>Clears the signed-out stop after a new sign-in, and looks for work.</summary>
    public void ResumeAfterSignIn()
    {
        signedOut = false;
        Kick();
    }

    /// <summary>Puts a failed or held capture back in the queue.</summary>
    public async Task RetryAsync(Guid id)
    {
        await store.UpdateAsync(id, r => r.Status is CaptureStatus.Failed or CaptureStatus.Held ? r with { Status = CaptureStatus.Queued } : r);
        Kick();
    }

    /// <summary>Held captures go back to queued, so the account check is retried.</summary>
    public async Task RequeueHeldAsync()
    {
        foreach (var r in store.Records.Where(r => r.Status is CaptureStatus.Held))
            await store.UpdateAsync(r.Id, x => x.Status is CaptureStatus.Held ? x with { Status = CaptureStatus.Queued } : x);
    }

    /// <summary>
    /// One pass: uploads every queued capture, oldest first, until none are left or something
    /// account-wide (signed out, unverified email) stops it.
    /// </summary>
    public async Task DrainAsync(Func<CaptureRecord, Task> onChange, CancellationToken ct = default)
    {
        while (!signedOut && !ct.IsCancellationRequested
               && store.Records.LastOrDefault(r => r.Status == CaptureStatus.Queued) is { } next)
        {
            try
            {
                if (!await UploadAsync(next, onChange, ct)) return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // records.json couldn't be saved (antivirus or the indexer holding it). Stop this pass;
                // the next kick, or the 5-minute tick, tries again. The loop itself must never die.
                Log.Error("upload pass stopped, the store couldn't be saved: {E}", e);
                await RequeueAsync(next.Id);
                return;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Anything else (a listener that threw, a bug): end this pass, keep the loop.
                Log.Error("upload pass stopped: {E}", e);
                await RequeueAsync(next.Id);
                return;
            }
        }
    }

    /// <summary>Puts a record left mid-upload back in the queue, best effort.</summary>
    async Task RequeueAsync(Guid id)
    {
        try { await store.UpdateAsync(id, r => r.Status is CaptureStatus.Uploading ? r with { Status = CaptureStatus.Queued } : r); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("couldn't requeue: {E}", e); }
    }

    /// <summary>Uploads one record, retrying transient errors with backoff. False means the whole queue stops.</summary>
    async Task<bool> UploadAsync(CaptureRecord record, Func<CaptureRecord, Task> onChange, CancellationToken ct)
    {
        await FinishAsync(record.Id, onChange, r => r with { Status = CaptureStatus.Uploading });
        byte[] file;
        try { file = await File.ReadAllBytesAsync(store.ImagePath(record), ct); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn("upload: image file unreadable: {E}", e);
            await FinishAsync(record.Id, onChange, r => r with { Status = new CaptureStatus.Failed(FileMissing) });
            return true;
        }

        var attempt = 0;
        var serverErrors = 0;
        while (true)
        {
            try
            {
                lock (gate) kickedSinceAttempt = false;
                var result = await api.UploadAsync(file, record.Mime, record.ImageFile, record.Meta, ct);
                var now = time.GetUtcNow();
                await FinishAsync(record.Id, onChange, r => r with { Status = CaptureStatus.Uploaded, Remote = result.Capture, RemoteFetchedAt = now });
                Log.Info("upload done ({N} bytes, existing {E})", file.Length, result.Existing);
                return true;
            }
            catch (ApiException e) when (e.Kind == ApiErrorKind.Unauthorized)
            {
                signedOut = true;
                await FinishAsync(record.Id, onChange, r => r with { Status = CaptureStatus.Queued });
                return false;
            }
            catch (ApiException e) when (e.Kind == ApiErrorKind.EmailNotVerified)
            {
                await FinishAsync(record.Id, onChange, r => r with { Status = new CaptureStatus.Held(HeldMessage) });
                return false;
            }
            catch (ApiException e) when (e.IsPermanent)
            {
                Log.Warn("upload failed for good: {K} {S}", e.Kind, e.Status);
                await FinishAsync(record.Id, onChange, r => r with { Status = new CaptureStatus.Failed(Message(e)) });
                return true;
            }
            catch (ApiException e) when (!ct.IsCancellationRequested)
            {
                if (e.Kind != ApiErrorKind.Network) serverErrors++;
                if (serverErrors >= ServerErrorCap)
                {
                    await FinishAsync(record.Id, onChange, r => r with { Status = new CaptureStatus.Failed(KeptFailing) });
                    return true;
                }
                attempt++;
                Log.Info("upload retry {A}: {K} {S}", attempt, e.Kind, e.Status);
                switch (await WaitAsync(Backoff(attempt, e.RetryAfter), ct))
                {
                    case WaitResult.Interrupted: attempt = 0; break;
                    case WaitResult.Cancelled:
                        await FinishAsync(record.Id, onChange, r => r with { Status = CaptureStatus.Queued });
                        return false;
                }
            }
            catch (Exception e) when (ct.IsCancellationRequested && e is OperationCanceledException or ApiException)
            {
                // Shutting down: an ApiException thrown by the cancelled request lands here too.
                await FinishAsync(record.Id, onChange, r => r with { Status = CaptureStatus.Queued });
                return false;
            }
        }
    }

    enum WaitResult { Elapsed, Interrupted, Cancelled }

    /// <summary>Waits out a backoff unless <see cref="Kick"/> ends it early.</summary>
    async Task<WaitResult> WaitAsync(TimeSpan duration, CancellationToken ct)
    {
        using var kick = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (gate)
        {
            if (kickedSinceAttempt) { kickedSinceAttempt = false; return WaitResult.Interrupted; }
            backoff = kick;
        }
        try
        {
            await delay(duration, kick.Token);
            return WaitResult.Elapsed;
        }
        catch (OperationCanceledException)
        {
            return ct.IsCancellationRequested ? WaitResult.Cancelled : WaitResult.Interrupted;
        }
        finally
        {
            lock (gate) backoff = null;
        }
    }

    async Task FinishAsync(Guid id, Func<CaptureRecord, Task> onChange, Func<CaptureRecord, CaptureRecord> change)
    {
        if (await store.UpdateAsync(id, change) is { } r) await onChange(r);
    }

    /// <summary><c>min(2^attempt, 300)</c> seconds, or the server's Retry-After clamped to 1–300.</summary>
    public static TimeSpan Backoff(int attempt, int? retryAfter) =>
        TimeSpan.FromSeconds(retryAfter is { } after
            ? Math.Clamp(after, 1, MaxBackoffSeconds)
            : Math.Min(1 << Math.Min(attempt, 16), MaxBackoffSeconds));

    /// <summary>The failure text shown under a capture (BEHAVIOR.md §7.1).</summary>
    public static string Message(ApiException e) => e.Kind switch
    {
        ApiErrorKind.TooLarge => "Too large to upload (25 MB limit).",
        ApiErrorKind.UnsupportedType => "This kind of image can't be uploaded.",
        ApiErrorKind.InvalidField or ApiErrorKind.Rejected when !string.IsNullOrEmpty(e.ServerMessage) => e.ServerMessage!,
        _ => "Upload failed.",
    };
}

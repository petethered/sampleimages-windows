using Capture.Core.Api;
using Capture.Core.Inputs;
using Capture.Core.Store;

namespace Capture.Core;

/// <summary>
/// Images dropped together (BEHAVIOR.md §14.3): ingests them, then copies their links together, one
/// per line in drop order, once all have uploaded within the hotkey's 60 s.
/// </summary>
/// <param name="ingest">The engine's ingest for one dropped image.</param>
internal sealed class DropBatcher(IEngineContext ctx, LinkCopier copier, Func<DroppedImage, FrontApp?, Task<Guid?>> ingest)
{
    /// <summary>Images dropped together: their links are copied together once all have uploaded.</summary>
    sealed record DropBatch(List<Guid> Ids, DateTimeOffset Deadline);
    /// <summary>Guarded by the engine's gate.</summary>
    readonly Dictionary<Guid, DropBatch> dropBatches = [];
    readonly List<ITimer> dropTimers = [];

    /// <summary>
    /// Images dropped on the flyout. Each becomes a capture; once all have uploaded, their links are
    /// copied together, one per line in drop order, if that happens within the same 60 s as the
    /// hotkey. Images already captured count as uploaded straight away.
    /// </summary>
    public async Task IngestDroppedAsync(IReadOnlyList<DroppedImage> images, int failedDownloads, FrontApp? frontmost)
    {
        var ids = new List<Guid>();
        foreach (var image in images)
            if (await ingest(image, frontmost) is { } id && !ids.Contains(id))
                ids.Add(id);
        if (ids.Count == 0)
        {
            ctx.Announce(failedDownloads > 0 ? HudMessages.DownloadFailed : HudMessages.OnlyImages);
            return;
        }
        if (!ctx.SignedIn || ctx.Queue.SignedOut)
        {
            ctx.Announce(HudMessages.SignInForLink);
            return;
        }
        var batchId = Guid.NewGuid();
        lock (ctx.Gate)
        {
            dropBatches[batchId] = new DropBatch(ids, ctx.Time.GetUtcNow() + CaptureEngine.HotkeyCopyWindow);
            ITimer? timer = null;
            timer = ctx.Time.CreateTimer(_ =>
            {
                lock (ctx.Gate) { dropTimers.Remove(timer!); }
                timer?.Dispose();
                ExpireDropBatches();
            }, null, CaptureEngine.HotkeyCopyWindow + TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan);
            dropTimers.Add(timer);
        }
        await SettleDropBatchesAsync();
        bool waiting;
        lock (ctx.Gate) waiting = dropBatches.ContainsKey(batchId);
        if (waiting) ctx.Announce(ids.Count == 1 ? HudMessages.DropUploading : HudMessages.DropUploadingSeveral);
    }

    /// <summary>Settles the batches when a record in one of them changed.</summary>
    public async Task RecordDidChangeAsync(CaptureRecord record)
    {
        bool inBatch;
        lock (ctx.Gate) inBatch = dropBatches.Values.Any(b => b.Ids.Contains(record.Id));
        if (inBatch) await SettleDropBatchesAsync();
    }

    /// <summary>Batches whose 60 s are up stop waiting: their links stay in the flyout.</summary>
    public void ExpireDropBatches()
    {
        var now = ctx.Time.GetUtcNow();
        int expired;
        lock (ctx.Gate)
        {
            var due = dropBatches.Where(b => b.Value.Deadline < now).Select(b => b.Key).ToList();
            foreach (var id in due) dropBatches.Remove(id);
            expired = due.Count;
        }
        if (expired > 0) ctx.Announce(HudMessages.LinksReady);
    }

    /// <summary>
    /// Copies the links of every batch whose images have all uploaded; drops failed images from
    /// their batch, and whole batches that wait on email verification.
    /// </summary>
    async Task SettleDropBatchesAsync()
    {
        List<(Guid Id, DropBatch Batch)> batches;
        lock (ctx.Gate) batches = [.. dropBatches.Select(b => (b.Key, b.Value))];
        foreach (var (batchId, batch) in batches)
        {
            var remaining = new List<CaptureRecord>();
            bool failed = false, held = false;
            foreach (var id in batch.Ids)
            {
                if (ctx.Store.Find(id) is not { } record) continue;
                if (record.Status is CaptureStatus.Failed) failed = true;
                else if (record.Status is CaptureStatus.Held) held = true;
                else remaining.Add(record);
            }
            lock (ctx.Gate)
            {
                // Another settle may have acted on this batch meanwhile.
                if (!dropBatches.ContainsKey(batchId)) continue;
                if (held || remaining.Count == 0 || remaining.All(r => r.Status == CaptureStatus.Uploaded)) dropBatches.Remove(batchId);
                // Keep only members still in the batch now: another settle may have dropped some meanwhile.
                else dropBatches[batchId] = batch with { Ids = [.. remaining.Select(r => r.Id).Where(dropBatches[batchId].Ids.Contains)] };
            }
            if (held)
            {
                ctx.Announce(HudMessages.VerifyForLink);
                continue;
            }
            if (remaining.Count == 0 || !remaining.All(r => r.Status == CaptureStatus.Uploaded))
            {
                if (failed) ctx.Announce(HudMessages.UploadFailed);
                continue;
            }
            if (ctx.Time.GetUtcNow() > batch.Deadline)
            {
                ctx.Announce(HudMessages.LinksReady);
                continue;
            }
            var links = new List<string>();
            foreach (var record in remaining)
            {
                try { links.Add((await copier.FreshRemoteAsync(record.Id)).Url); }
                catch (ApiException) { }
            }
            if (links.Count == 0)
            {
                ctx.Announce(HudMessages.RefreshFailed);
                continue;
            }
            ctx.Announce(ctx.Writer.WriteText(string.Join("\n", links)) ? HudMessages.LinksCopied(links.Count) : HudMessages.CopyFailed);
        }
    }
}

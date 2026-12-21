using Capture.Core.Api;
using Capture.Core.Realtime;
using Capture.Core.Store;

namespace Capture.Core;

/// <summary>
/// Captures made on other devices (BEHAVIOR.md §13): applies realtime events, catches up after a
/// reconnect, adds, refreshes and removes remote records, and tracks the work it starts.
/// </summary>
/// <param name="settle">Waits before acting on another device's capture.created (see <see cref="CaptureEngine.EchoSettle"/>).</param>
internal sealed class RemoteSync(IEngineContext ctx, Func<TimeSpan, Task> settle)
{
    /// <summary>Work started by realtime events, each removed when it finishes (tests wait on it). Guarded by the engine's gate.</summary>
    readonly Dictionary<Guid, Task> remoteWork = [];
    /// <summary>Captures deleted elsewhere recently, so a download already under way can't bring one back.</summary>
    readonly List<string> deletedRemote = [];
    const int DeletedMemory = 200;
    /// <summary>publicIds being fetched from elsewhere right now.</summary>
    readonly HashSet<string> fetchingRemote = [];
    readonly SemaphoreSlim downloads = new(2);

    /// <summary>For tests: runs just before a capture from elsewhere is written.</summary>
    public Func<Task>? BeforeRemoteSave { get; set; }

    /// <summary>
    /// Acts on a change notice from the account's channel. Fetching and downloading run in the
    /// background, at most two downloads at once; deletes happen straight away.
    /// </summary>
    public async Task ApplyAsync(RealtimeEvent e)
    {
        if (e.PublicId is not { } publicId) return;
        switch (e.Kind)
        {
            case RealtimeEventKind.Created: Track(() => AddRemoteAsync(publicId, known: null, settleFirst: true)); break;
            case RealtimeEventKind.Updated: Track(() => RefreshRemoteAsync(publicId)); break;
            case RealtimeEventKind.Deleted: await RemoveRemoteAsync(publicId); break;
        }
    }

    /// <summary>
    /// After (re)connecting, makes the account's newest captures match the server: adds the ones
    /// this PC is missing (newer than the oldest it keeps, or any when it keeps none), refreshes the
    /// links and sharing of the ones it has, and removes uploaded ones the server no longer lists
    /// within that window (deleted while this PC was away).
    /// </summary>
    public async Task CatchUpAsync()
    {
        // Only records already uploaded when the list was asked for can be judged by it: an upload
        // finishing meanwhile isn't in the list, and mustn't be taken for one deleted elsewhere.
        var before = ctx.Store.Records.Where(r => r.Remote is not null).Select(r => r.Id).ToHashSet();
        IReadOnlyList<RemoteCapture> recent;
        try { recent = await ctx.Api.RecentCapturesAsync(CaptureEngine.CatchUpCount); }
        catch (ApiException e)
        {
            Log.Info("catch-up skipped ({K})", e.Kind);
            return;
        }
        var records = ctx.Store.Records;
        var listed = new Dictionary<string, RemoteCapture>();
        foreach (var c in recent) listed.TryAdd(c.PublicId, c);
        // The window the list speaks for: everything if it came back short, otherwise from its oldest entry.
        DateTimeOffset? windowStart = recent.Count < CaptureEngine.CatchUpCount ? null
            : Unix(recent.Min(c => c.CreatedAt));
        var now = ctx.Time.GetUtcNow();
        foreach (var record in records)
        {
            if (record.Remote?.PublicId is not { } publicId || !before.Contains(record.Id)) continue;
            if (listed.TryGetValue(publicId, out var fresh))
            {
                if (fresh.Shared != record.Remote.Shared || fresh.PrivateUrl != record.Remote.PrivateUrl)
                    await ctx.Store.UpdateAsync(record.Id, r => r with { Remote = fresh, RemoteFetchedAt = now });
            }
            else if (windowStart is not { } start || record.CreatedAt >= start)
            {
                await RemoveQuietlyAsync(record.Id);
            }
        }
        var oldest = ctx.Store.Records.LastOrDefault()?.CreatedAt;
        foreach (var capture in recent)
        {
            if (records.Any(r => r.Remote?.PublicId == capture.PublicId)) continue;
            if (oldest is { } o && Unix(capture.CreatedAt) <= o) continue;
            Track(() => AddRemoteAsync(capture.PublicId, capture, settleFirst: false));
        }
        ctx.RaiseRecordsChanged();
    }

    /// <summary>Waits for every fetch and download realtime events have started.</summary>
    public async Task WaitForRemoteWorkAsync()
    {
        while (true)
        {
            Task? next;
            lock (ctx.Gate) next = remoteWork.Values.FirstOrDefault();
            if (next is null) return;
            await next;
        }
    }

    /// <summary>How many realtime jobs are still running.</summary>
    public int PendingRemoteWork { get { lock (ctx.Gate) return remoteWork.Count; } }

    /// <summary>This device's upload finished: a copy that arrived from elsewhere for the same capture goes.</summary>
    public async Task DropRemoteCopiesAsync(string publicId, Guid keep)
    {
        var copies = RecordsFor(publicId).Where(r => r.Id != keep && r.Source == CaptureSource.Remote).ToList();
        foreach (var copy in copies) await RemoveQuietlyAsync(copy.Id);
        if (copies.Count > 0) ctx.RaiseRecordsChanged();
    }

    void Track(Func<Task> work)
    {
        var id = Guid.NewGuid();
        lock (ctx.Gate)
        {
            remoteWork[id] = Task.Run(async () =>
            {
                try { await work(); }
                catch (Exception e) { Log.Warn("remote capture work failed: {E}", e); }
                finally { lock (ctx.Gate) remoteWork.Remove(id); }
            });
        }
    }

    List<CaptureRecord> RecordsFor(string publicId) => [.. ctx.Store.Records.Where(r => r.Remote?.PublicId == publicId)];

    bool HasRecord(string publicId) => RecordsFor(publicId).Count > 0;

    /// <summary>Unix seconds as a time, clamped so a nonsense value from the server can't throw.</summary>
    static DateTimeOffset Unix(long seconds) =>
        DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(seconds, 0, DateTimeOffset.MaxValue.ToUnixTimeSeconds()));

    async Task AddRemoteAsync(string publicId, RemoteCapture? known, bool settleFirst)
    {
        lock (ctx.Gate)
            if (!fetchingRemote.Add(publicId)) return;
        try
        {
            if (HasRecord(publicId)) return;
            if (settleFirst)
            {
                await settle(CaptureEngine.EchoSettle);
                if (HasRecord(publicId)) return;
            }
            RemoteCapture remote;
            if (known is not null) remote = known;
            else
            {
                try { remote = await ctx.Api.GetCaptureAsync(publicId); }
                catch (ApiException) { return; } // deleted meanwhile, or offline: the next catch-up tries again
            }
            byte[] bytes;
            await downloads.WaitAsync();
            try { bytes = await ctx.Api.DownloadAsync(remote.PrivateUrl); }
            catch (ApiException e)
            {
                Log.Info("couldn't download a capture from elsewhere ({K})", e.Kind);
                return;
            }
            finally { downloads.Release(); }

            var normalizer = ctx.Normalizer;
            var prepared = await Task.Run(() => normalizer.Normalize(bytes) is { } image ? (image, normalizer.Thumbnail(image.Data)) : default);
            if (prepared.image is not { } normalized) return;
            lock (ctx.Gate)
            {
                // These pixels are already here: this device's own capture, still uploading.
                if (ctx.InFlight.Contains(normalized.PixelHash)) return;
                if (deletedRemote.Contains(publicId)) return;
            }
            if (ctx.Store.FindByPixelHash(normalized.PixelHash) is not null || HasRecord(publicId)) return;

            var id = Guid.NewGuid();
            var name = id.ToString().ToUpperInvariant();
            var kind = remote.Kind ?? CaptureKind.Screenshot;
            var c = remote.Context;
            var meta = new CaptureMeta(kind, remote.CreatedAt, c?.App, c?.Window, c?.Url, c?.Ocr ?? "", c?.Tags ?? [], null);
            var record = new CaptureRecord(id, Unix(remote.CreatedAt), kind, CaptureSource.Remote, meta,
                normalized.PixelHash, $"{name}.{normalized.Ext}", $"{name}.jpg", normalized.Mime, CaptureStatus.Uploaded,
                Remote: remote, RemoteFetchedAt: ctx.Time.GetUtcNow());
            if (BeforeRemoteSave is { } hook) await hook();
            try { await ctx.Store.AddAsync(record, normalized.Data, prepared.Item2); }
            catch (IOException e)
            {
                Log.Error("couldn't save a capture from elsewhere: {E}", e);
                return;
            }
            bool deletedMeanwhile;
            lock (ctx.Gate) deletedMeanwhile = deletedRemote.Contains(publicId);
            if (deletedMeanwhile)
            {
                // capture.deleted landed while it was being written.
                await RemoveQuietlyAsync(id);
                return;
            }
            Log.Info("added a capture from elsewhere ({N} bytes)", normalized.Data.Length);
            ctx.RaiseRecordsChanged();
        }
        finally
        {
            lock (ctx.Gate) fetchingRemote.Remove(publicId);
        }
    }

    async Task RefreshRemoteAsync(string publicId)
    {
        var ids = RecordsFor(publicId).Select(r => r.Id).ToList();
        if (ids.Count == 0) return;
        RemoteCapture remote;
        try { remote = await ctx.Api.GetCaptureAsync(publicId); }
        catch (ApiException) { return; }
        var now = ctx.Time.GetUtcNow();
        foreach (var id in ids) await ctx.Store.UpdateAsync(id, r => r with { Remote = remote, RemoteFetchedAt = now });
        ctx.RaiseRecordsChanged();
    }

    async Task RemoveRemoteAsync(string publicId)
    {
        lock (ctx.Gate)
        {
            deletedRemote.Add(publicId);
            if (deletedRemote.Count > DeletedMemory) deletedRemote.RemoveRange(0, deletedRemote.Count - DeletedMemory);
        }
        foreach (var record in RecordsFor(publicId))
            await RemoveQuietlyAsync(record.Id);
        ctx.RaiseRecordsChanged();
    }

    /// <summary>Removes the app's own record and files (never anything in the Screenshots folder).</summary>
    async Task RemoveQuietlyAsync(Guid id)
    {
        try { await ctx.Store.RemoveAsync(id); }
        catch (IOException e) { Log.Warn("couldn't remove a capture: {E}", e); }
    }
}

using Capture.Core.Api;
using Capture.Core.Clipboard;
using Capture.Core.Image;
using Capture.Core.Inputs;
using Capture.Core.Realtime;
using Capture.Core.Settings;
using Capture.Core.Store;

namespace Capture.Core;

/// <summary>
/// Ties the pieces together: turns captured bytes into a stored, analysed, queued capture, and
/// carries out the copy buttons (BEHAVIOR.md §2, §4, §8). Not tied to a thread: its own state is
/// locked, and its events fire on any thread.
/// </summary>
public sealed class CaptureEngine
{
    public const int RecentCount = 20;
    public static TimeSpan HotkeyCopyWindow { get; } = TimeSpan.FromSeconds(60);

    readonly AppSettings settings;
    readonly LocalStore store;
    readonly UploadQueue queue;
    readonly ICaptureApi api;
    readonly IImageNormalizer normalizer;
    readonly IImageAnalyzer analyzer;
    readonly IContextReader context;
    readonly IClipboardWriter writer;
    readonly TimeProvider time;
    readonly Lock gate = new();
    /// <summary>Pixel hashes being ingested right now, so two quick copies of one image make one capture.</summary>
    readonly HashSet<string> inFlight = [];
    /// <summary>
    /// Pixel hashes a hotkey capture arrived for while another ingest of the same pixels was under
    /// way (Snipping Tool copies and saves one snip): that ingest copies the link once it lands.
    /// </summary>
    readonly HashSet<string> hotkeyWaiting = [];
    /// <summary>The hotkey copy-window timers, kept so they aren't collected before they fire.</summary>
    readonly Dictionary<Guid, ITimer> hotkeyTimers = [];
    /// <summary>Waits before acting on another device's capture.created (see <see cref="EchoSettle"/>).</summary>
    readonly Func<TimeSpan, Task> settle;
    /// <summary>Work started by realtime events, each removed when it finishes (tests wait on it).</summary>
    readonly Dictionary<Guid, Task> remoteWork = [];
    /// <summary>Captures deleted elsewhere recently, so a download already under way can't bring one back.</summary>
    readonly List<string> deletedRemote = [];
    const int DeletedMemory = 200;
    /// <summary>publicIds being fetched from elsewhere right now.</summary>
    readonly HashSet<string> fetchingRemote = [];
    readonly SemaphoreSlim downloads = new(2);
    /// <summary>Images dropped together: their links are copied together once all have uploaded.</summary>
    sealed record DropBatch(List<Guid> Ids, DateTimeOffset Deadline);
    readonly Dictionary<Guid, DropBatch> dropBatches = [];
    readonly List<ITimer> dropTimers = [];

    /// <summary>
    /// How long a capture.created from elsewhere waits before it's fetched: this device's own
    /// upload can be announced before its response arrives, and must land first (API.md §6.5).
    /// </summary>
    public static TimeSpan EchoSettle { get; } = TimeSpan.FromSeconds(3);
    public const int CatchUpCount = 20;

    public CaptureEngine(AppSettings settings, LocalStore store, UploadQueue queue, ICaptureApi api, IImageNormalizer normalizer,
        IImageAnalyzer analyzer, IContextReader context, IClipboardWriter writer, TimeProvider time, Func<TimeSpan, Task>? settle = null)
    {
        this.settings = settings; this.store = store; this.queue = queue; this.api = api; this.normalizer = normalizer;
        this.analyzer = analyzer; this.context = context; this.writer = writer; this.time = time;
        this.settle = settle ?? (d => Task.Delay(d, time));
    }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<CaptureRecord> Records => store.Records;

    /// <summary>Set by the app from the account state; the hotkey says so when it can't upload.</summary>
    public bool SignedIn { get; set; } = true;

    /// <summary>The records changed (a capture, an upload step, a copy that refreshed links).</summary>
    public event Action? RecordsChanged;

    /// <summary>A message for the HUD. The same text twice is raised twice.</summary>
    public event Action<string>? HudRequested;

    public Task ReloadAsync()
    {
        RecordsChanged?.Invoke();
        return Task.CompletedTask;
    }

    public void Announce(string message) => HudRequested?.Invoke(message);

    // --- Capturing -----------------------------------------------------------------------

    /// <summary>
    /// Stores, analyses and queues a new capture. The same pixels twice make one capture.
    /// Returns the record's id (new, or the existing one with the same pixels), or null when the
    /// bytes aren't a usable image or the same image is being ingested right now.
    /// </summary>
    /// <param name="markedScreenshot">The image is a screenshot by its source (Snipping Tool owned the clipboard).</param>
    /// <param name="sourceUrl">A dropped browser image's own address: it overrides the page address as the url context.</param>
    public async Task<Guid?> IngestAsync(byte[] data, CaptureSource source, FrontApp? frontmost, string? filename, bool markedScreenshot = false,
        string? sourceUrl = null)
    {
        var now = time.GetUtcNow();
        // Read the context first, while the page that was copied from is most likely still in front;
        // it's dropped if the bytes turn out to be no new image.
        using var contextCancel = new CancellationTokenSource();
        var pendingContext = context.ReadAsync(frontmost, contextCancel.Token);
        var normalized = await Task.Run(() => normalizer.Normalize(data));
        if (normalized is null)
        {
            contextCancel.Cancel();
            Log.Info("ignored a capture that isn't a usable image ({N} bytes)", data.Length);
            return null;
        }
        if (store.FindByPixelHash(normalized.PixelHash) is { } existing)
        {
            contextCancel.Cancel();
            if (source == CaptureSource.Hotkey) await CopyExistingForHotkeyAsync(existing);
            if (source == CaptureSource.Folder) await MarkAsScreenshotAsync(existing, filename);
            return existing.Id;
        }
        lock (gate)
        {
            if (!inFlight.Add(normalized.PixelHash))
            {
                contextCancel.Cancel();
                if (source == CaptureSource.Hotkey) hotkeyWaiting.Add(normalized.PixelHash);
                return null;
            }
        }
        try
        {
            // Another ingest of these pixels may have finished between the lookup and the claim.
            if (store.FindByPixelHash(normalized.PixelHash) is { } landed)
            {
                contextCancel.Cancel();
                if (source == CaptureSource.Hotkey) await CopyExistingForHotkeyAsync(landed);
                return landed.Id;
            }

            var (thumb, analysis) = await Task.Run(async () =>
                (normalizer.Thumbnail(normalized.Data), await analyzer.AnalyzeAsync(normalized.Data, CancellationToken.None)));
            var ctx = await pendingContext;

            // Folder and hotkey captures are screenshots by where they come from; the clipboard
            // only when Snipping Tool made it.
            var kind = source is CaptureSource.Folder or CaptureSource.Hotkey || markedScreenshot || normalized.IsScreenshot
                ? CaptureKind.Screenshot : CaptureKind.Clipboard;
            var id = Guid.NewGuid();
            var name = id.ToString().ToUpperInvariant();
            var meta = new CaptureMeta(kind, now.ToUnixTimeSeconds(), ctx.App, ctx.Window, sourceUrl ?? ctx.Url, analysis.Ocr, analysis.Tags, filename).Truncated();
            var record = new CaptureRecord(id, now, kind, source, meta, normalized.PixelHash, $"{name}.{normalized.Ext}", $"{name}.jpg",
                normalized.Mime, CaptureStatus.Queued,
                CopyUrlWhenUploadedBy: source == CaptureSource.Hotkey ? now + HotkeyCopyWindow : null);
            try { await store.AddAsync(record, normalized.Data, thumb); }
            catch (IOException e)
            {
                Log.Error("couldn't save a capture: {E}", e);
                return null;
            }
            Log.Info("captured {S} {K} ({N} bytes)", source, kind, normalized.Data.Length);
            RecordsChanged?.Invoke();
            queue.Kick();
            if (source == CaptureSource.Hotkey) StartHotkeyFeedback(id);
            return id;
        }
        finally
        {
            bool hotkeyArrived;
            lock (gate)
            {
                inFlight.Remove(normalized.PixelHash);
                hotkeyArrived = hotkeyWaiting.Remove(normalized.PixelHash);
            }
            if (hotkeyArrived && source != CaptureSource.Hotkey && store.FindByPixelHash(normalized.PixelHash) is { } done)
                await CopyExistingForHotkeyAsync(done);
        }
    }

    /// <summary>
    /// The same pixels arrived as a Screenshots-folder file, so it was a screenshot: Win+PrtScn copies to
    /// the clipboard first, then saves the file. Only while it's still queued, before its meta is sent.
    /// </summary>
    async Task MarkAsScreenshotAsync(CaptureRecord existing, string? filename)
    {
        if (existing.Kind == CaptureKind.Screenshot || existing.Status != CaptureStatus.Queued) return;
        var changed = await store.UpdateAsync(existing.Id, r => r.Status == CaptureStatus.Queued
            ? r with { Kind = CaptureKind.Screenshot, Meta = r.Meta with { Kind = CaptureKind.Screenshot, Filename = r.Meta.Filename ?? filename } }
            : r);
        if (changed is not null) RecordsChanged?.Invoke();
    }

    /// <summary>Tells the user at once when a hotkey link can't arrive, and checks back when the 60 s close.</summary>
    void StartHotkeyFeedback(Guid id)
    {
        if (!SignedIn || queue.SignedOut)
        {
            Announce(HudMessages.SignInForLink);
            return;
        }
        lock (gate)
        {
            hotkeyTimers.Remove(id, out var old);
            old?.Dispose();
            hotkeyTimers[id] = time.CreateTimer(_ =>
            {
                lock (gate) { hotkeyTimers.Remove(id, out var t); t?.Dispose(); }
                _ = HotkeyDeadlinePassedAsync(id);
            }, null, HotkeyCopyWindow + TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>The copy window closed: if the upload hasn't finished, say where the link will be.</summary>
    public Task HotkeyDeadlinePassedAsync(Guid id)
    {
        if (store.Find(id) is { CopyUrlWhenUploadedBy: not null } r && (r.Status == CaptureStatus.Queued || r.Status == CaptureStatus.Uploading))
            Announce(HudMessages.StillUploadingLink);
        return Task.CompletedTask;
    }

    /// <summary>The hotkey on something already captured: copy its link now, or when it uploads.</summary>
    async Task CopyExistingForHotkeyAsync(CaptureRecord existing)
    {
        if (existing.Status == CaptureStatus.Uploaded)
        {
            await CopyAsync(settings.ControlShift4Copies, existing.Id);
            return;
        }
        var deadline = time.GetUtcNow() + HotkeyCopyWindow;
        await store.UpdateAsync(existing.Id, r => r with { CopyUrlWhenUploadedBy = deadline });
        RecordsChanged?.Invoke();
        queue.Kick();
        StartHotkeyFeedback(existing.Id);
    }

    /// <summary>Called by the upload queue whenever a record changes.</summary>
    public async Task RecordDidChangeAsync(CaptureRecord record)
    {
        RecordsChanged?.Invoke();
        bool inBatch;
        lock (gate) inBatch = dropBatches.Values.Any(b => b.Ids.Contains(record.Id));
        if (inBatch) await SettleDropBatchesAsync();
        if (record.Status == CaptureStatus.Uploaded && record.Remote is { } uploaded) await DropRemoteCopiesAsync(uploaded.PublicId, record.Id);
        if (record.CopyUrlWhenUploadedBy is not { } deadline) return;
        switch (record.Status)
        {
            case var s when s == CaptureStatus.Uploaded:
                await ClearCopyDeadlineAsync(record.Id);
                if (time.GetUtcNow() <= deadline) await CopyAsync(settings.ControlShift4Copies, record.Id);
                else Announce(HudMessages.LinkReady);
                break;
            case CaptureStatus.Failed:
                await ClearCopyDeadlineAsync(record.Id);
                Announce(HudMessages.UploadFailed);
                break;
            case CaptureStatus.Held:
                Announce(HudMessages.VerifyForLink);
                break;
        }
    }

    async Task ClearCopyDeadlineAsync(Guid id)
    {
        await store.UpdateAsync(id, r => r with { CopyUrlWhenUploadedBy = null });
        RecordsChanged?.Invoke();
    }

    // --- Copy buttons ----------------------------------------------------------------------

    /// <summary>Copies the image itself, as PNG, so pasting locally works as before.</summary>
    public async Task CopyImageAsync(Guid id)
    {
        if (store.Find(id) is not { } record) return;
        byte[] png;
        try
        {
            var data = await File.ReadAllBytesAsync(store.ImagePath(record));
            png = record.Mime == "image/png" ? data : await Task.Run(() => normalizer.ToPng(data));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            Log.Warn("copy image failed: {E}", e);
            return;
        }
        Announce(writer.WritePng(png) ? HudMessages.ImageCopied : HudMessages.CopyFailed);
    }

    public Task CopyUrlAsync(Guid id) => CopyAsync(HotkeyCopies.DefaultLink, id);
    public Task CopyShareUrlAsync(Guid id) => CopyAsync(HotkeyCopies.ShareLink, id);
    public Task CopyAiPasteAsync(Guid id) => CopyAsync(HotkeyCopies.AiPaste, id);

    async Task CopyAsync(HotkeyCopies kind, Guid id)
    {
        if (store.Find(id) is not { } record) return;
        if (record.Status != CaptureStatus.Uploaded || record.Remote is not { } remote)
        {
            Announce(HudMessages.StillUploading);
            return;
        }
        var now = time.GetUtcNow();
        if (kind == HotkeyCopies.ShareLink)
        {
            // Always ask the server: it may have been unshared or deleted on the web since.
            try
            {
                remote = await api.SetSharedAsync(remote.PublicId, true);
                await SaveAsync(remote, id, now);
            }
            catch (ApiException e)
            {
                Announce(Message(e, HudMessages.ShareFailed));
                return;
            }
            Announce(writer.WriteText(remote.ShareUrl) ? HudMessages.ShareCopied : HudMessages.CopyFailed);
            return;
        }
        try
        {
            remote = await FreshRemoteAsync(id);
            record = store.Find(id) ?? record;
        }
        catch (ApiException e)
        {
            Announce(Message(e, HudMessages.RefreshFailed));
            return;
        }
        if (kind == HotkeyCopies.AiPaste)
        {
            var text = AiPasteFormatter.Format(record.Meta, record.Kind, record.CreatedAt, remote.Url, TimeZoneInfo.Local);
            Announce(writer.WriteText(text) ? HudMessages.AiCopied : HudMessages.CopyFailed);
        }
        else
        {
            Announce(writer.WriteText(remote.Url) ? HudMessages.LinkCopied : HudMessages.CopyFailed);
        }
    }

    /// <summary>
    /// The record's links, refreshed from the API first when they're over a day old. When the
    /// refresh fails only for a transient reason and the stored link is still safe, it's used.
    /// </summary>
    async Task<RemoteCapture> FreshRemoteAsync(Guid id)
    {
        if (store.Find(id) is not { Remote: { } remote } record) throw new ApiException(ApiErrorKind.Network);
        var now = time.GetUtcNow();
        if (!LinkPolicy.NeedsRefresh(record.RemoteFetchedAt, now)) return remote;
        try
        {
            var fresh = await api.GetCaptureAsync(remote.PublicId);
            await SaveAsync(fresh, id, now);
            return fresh;
        }
        catch (ApiException e) when (e.IsTransient && LinkPolicy.SafeToCopy(remote.Url, remote.Shared, now))
        {
            return remote;
        }
    }

    async Task SaveAsync(RemoteCapture remote, Guid id, DateTimeOffset now)
    {
        await store.UpdateAsync(id, r => r with { Remote = remote, RemoteFetchedAt = now });
        RecordsChanged?.Invoke();
    }

    static string Message(ApiException e, string fallback) => e switch
    {
        { Kind: ApiErrorKind.Unauthorized } => HudMessages.SignInToCopy,
        { Kind: ApiErrorKind.Rejected, Status: 404 } => HudMessages.DeletedOnWeb,
        _ => fallback,
    };

    // --- Dropped images (BEHAVIOR.md §14.3) -----------------------------------------------------

    /// <summary>
    /// Images dropped on the flyout. Each becomes a capture; once all have uploaded, their links are
    /// copied together, one per line in drop order, if that happens within the same 60 s as the
    /// hotkey. Images already captured count as uploaded straight away.
    /// </summary>
    public async Task IngestDroppedAsync(IReadOnlyList<DroppedImage> images, int skipped, int failedDownloads, FrontApp? frontmost)
    {
        var ids = new List<Guid>();
        foreach (var image in images)
            if (await IngestAsync(image.Data, CaptureSource.Dropped, frontmost, image.Filename, sourceUrl: image.SourceUrl) is { } id && !ids.Contains(id))
                ids.Add(id);
        if (ids.Count == 0)
        {
            Announce(failedDownloads > 0 ? HudMessages.DownloadFailed : HudMessages.OnlyImages);
            return;
        }
        if (!SignedIn || queue.SignedOut)
        {
            Announce(HudMessages.SignInForLink);
            return;
        }
        var batchId = Guid.NewGuid();
        lock (gate)
        {
            dropBatches[batchId] = new DropBatch(ids, time.GetUtcNow() + HotkeyCopyWindow);
            ITimer? timer = null;
            timer = time.CreateTimer(_ =>
            {
                lock (gate) { dropTimers.Remove(timer!); }
                timer?.Dispose();
                ExpireDropBatches();
            }, null, HotkeyCopyWindow + TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan);
            dropTimers.Add(timer);
        }
        await SettleDropBatchesAsync();
        bool waiting;
        lock (gate) waiting = dropBatches.ContainsKey(batchId);
        if (waiting) Announce(ids.Count == 1 ? HudMessages.DropUploading : HudMessages.DropUploadingSeveral);
    }

    /// <summary>Batches whose 60 s are up stop waiting: their links stay in the flyout.</summary>
    internal void ExpireDropBatches()
    {
        var now = time.GetUtcNow();
        int expired;
        lock (gate)
        {
            var due = dropBatches.Where(b => b.Value.Deadline < now).Select(b => b.Key).ToList();
            foreach (var id in due) dropBatches.Remove(id);
            expired = due.Count;
        }
        if (expired > 0) Announce(HudMessages.LinksReady);
    }

    /// <summary>
    /// Copies the links of every batch whose images have all uploaded; drops failed images from
    /// their batch, and whole batches that wait on email verification.
    /// </summary>
    async Task SettleDropBatchesAsync()
    {
        List<(Guid Id, DropBatch Batch)> batches;
        lock (gate) batches = [.. dropBatches.Select(b => (b.Key, b.Value))];
        foreach (var (batchId, batch) in batches)
        {
            var remaining = new List<CaptureRecord>();
            bool failed = false, held = false;
            foreach (var id in batch.Ids)
            {
                if (store.Find(id) is not { } record) continue;
                if (record.Status is CaptureStatus.Failed) failed = true;
                else if (record.Status is CaptureStatus.Held) held = true;
                else remaining.Add(record);
            }
            lock (gate)
            {
                // Another settle may have acted on this batch meanwhile.
                if (!dropBatches.ContainsKey(batchId)) continue;
                if (held || remaining.Count == 0 || remaining.All(r => r.Status == CaptureStatus.Uploaded)) dropBatches.Remove(batchId);
                // Keep only members still in the batch now: another settle may have dropped some meanwhile.
                else dropBatches[batchId] = batch with { Ids = [.. remaining.Select(r => r.Id).Where(dropBatches[batchId].Ids.Contains)] };
            }
            if (held)
            {
                Announce(HudMessages.VerifyForLink);
                continue;
            }
            if (remaining.Count == 0 || !remaining.All(r => r.Status == CaptureStatus.Uploaded))
            {
                if (failed) Announce(HudMessages.UploadFailed);
                continue;
            }
            if (time.GetUtcNow() > batch.Deadline)
            {
                Announce(HudMessages.LinksReady);
                continue;
            }
            var links = new List<string>();
            foreach (var record in remaining)
            {
                try { links.Add((await FreshRemoteAsync(record.Id)).Url); }
                catch (ApiException) { }
            }
            if (links.Count == 0)
            {
                Announce(HudMessages.RefreshFailed);
                continue;
            }
            Announce(writer.WriteText(string.Join("\n", links)) ? HudMessages.LinksCopied(links.Count) : HudMessages.CopyFailed);
        }
    }

    // --- Realtime: captures made elsewhere (BEHAVIOR.md §13) ----------------------------------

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
        var before = store.Records.Where(r => r.Remote is not null).Select(r => r.Id).ToHashSet();
        IReadOnlyList<RemoteCapture> recent;
        try { recent = await api.RecentCapturesAsync(CatchUpCount); }
        catch (ApiException e)
        {
            Log.Info("catch-up skipped ({K})", e.Kind);
            return;
        }
        var records = store.Records;
        var listed = new Dictionary<string, RemoteCapture>();
        foreach (var c in recent) listed.TryAdd(c.PublicId, c);
        // The window the list speaks for: everything if it came back short, otherwise from its oldest entry.
        DateTimeOffset? windowStart = recent.Count < CatchUpCount ? null
            : Unix(recent.Min(c => c.CreatedAt));
        var now = time.GetUtcNow();
        foreach (var record in records)
        {
            if (record.Remote?.PublicId is not { } publicId || !before.Contains(record.Id)) continue;
            if (listed.TryGetValue(publicId, out var fresh))
            {
                if (fresh.Shared != record.Remote.Shared || fresh.PrivateUrl != record.Remote.PrivateUrl)
                    await store.UpdateAsync(record.Id, r => r with { Remote = fresh, RemoteFetchedAt = now });
            }
            else if (windowStart is not { } start || record.CreatedAt >= start)
            {
                await RemoveQuietlyAsync(record.Id);
            }
        }
        var oldest = store.Records.LastOrDefault()?.CreatedAt;
        foreach (var capture in recent)
        {
            if (records.Any(r => r.Remote?.PublicId == capture.PublicId)) continue;
            if (oldest is { } o && Unix(capture.CreatedAt) <= o) continue;
            Track(() => AddRemoteAsync(capture.PublicId, capture, settleFirst: false));
        }
        RecordsChanged?.Invoke();
    }

    /// <summary>Waits for every fetch and download realtime events have started.</summary>
    public async Task WaitForRemoteWorkAsync()
    {
        while (true)
        {
            Task? next;
            lock (gate) next = remoteWork.Values.FirstOrDefault();
            if (next is null) return;
            await next;
        }
    }

    /// <summary>How many realtime jobs are still running.</summary>
    public int PendingRemoteWork { get { lock (gate) return remoteWork.Count; } }

    void Track(Func<Task> work)
    {
        var id = Guid.NewGuid();
        lock (gate)
        {
            remoteWork[id] = Task.Run(async () =>
            {
                try { await work(); }
                catch (Exception e) { Log.Warn("remote capture work failed: {E}", e); }
                finally { lock (gate) remoteWork.Remove(id); }
            });
        }
    }

    /// <summary>For tests: runs just before a capture from elsewhere is written.</summary>
    internal Func<Task>? BeforeRemoteSave { get; set; }

    List<CaptureRecord> RecordsFor(string publicId) => [.. store.Records.Where(r => r.Remote?.PublicId == publicId)];

    bool HasRecord(string publicId) => RecordsFor(publicId).Count > 0;

    /// <summary>Unix seconds as a time, clamped so a nonsense value from the server can't throw.</summary>
    static DateTimeOffset Unix(long seconds) =>
        DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(seconds, 0, DateTimeOffset.MaxValue.ToUnixTimeSeconds()));

    async Task AddRemoteAsync(string publicId, RemoteCapture? known, bool settleFirst)
    {
        lock (gate)
            if (!fetchingRemote.Add(publicId)) return;
        try
        {
            if (HasRecord(publicId)) return;
            if (settleFirst)
            {
                await settle(EchoSettle);
                if (HasRecord(publicId)) return;
            }
            RemoteCapture remote;
            if (known is not null) remote = known;
            else
            {
                try { remote = await api.GetCaptureAsync(publicId); }
                catch (ApiException) { return; } // deleted meanwhile, or offline: the next catch-up tries again
            }
            byte[] bytes;
            await downloads.WaitAsync();
            try { bytes = await api.DownloadAsync(remote.PrivateUrl); }
            catch (ApiException e)
            {
                Log.Info("couldn't download a capture from elsewhere ({K})", e.Kind);
                return;
            }
            finally { downloads.Release(); }

            var prepared = await Task.Run(() => normalizer.Normalize(bytes) is { } image ? (image, normalizer.Thumbnail(image.Data)) : default);
            if (prepared.image is not { } normalized) return;
            lock (gate)
            {
                // These pixels are already here: this device's own capture, still uploading.
                if (inFlight.Contains(normalized.PixelHash)) return;
                if (deletedRemote.Contains(publicId)) return;
            }
            if (store.FindByPixelHash(normalized.PixelHash) is not null || HasRecord(publicId)) return;

            var id = Guid.NewGuid();
            var name = id.ToString().ToUpperInvariant();
            var kind = remote.Kind ?? CaptureKind.Screenshot;
            var c = remote.Context;
            var meta = new CaptureMeta(kind, remote.CreatedAt, c?.App, c?.Window, c?.Url, c?.Ocr ?? "", c?.Tags ?? [], null);
            var record = new CaptureRecord(id, Unix(remote.CreatedAt), kind, CaptureSource.Remote, meta,
                normalized.PixelHash, $"{name}.{normalized.Ext}", $"{name}.jpg", normalized.Mime, CaptureStatus.Uploaded,
                Remote: remote, RemoteFetchedAt: time.GetUtcNow());
            if (BeforeRemoteSave is { } hook) await hook();
            try { await store.AddAsync(record, normalized.Data, prepared.Item2); }
            catch (IOException e)
            {
                Log.Error("couldn't save a capture from elsewhere: {E}", e);
                return;
            }
            bool deletedMeanwhile;
            lock (gate) deletedMeanwhile = deletedRemote.Contains(publicId);
            if (deletedMeanwhile)
            {
                // capture.deleted landed while it was being written.
                await RemoveQuietlyAsync(id);
                return;
            }
            Log.Info("added a capture from elsewhere ({N} bytes)", normalized.Data.Length);
            RecordsChanged?.Invoke();
        }
        finally
        {
            lock (gate) fetchingRemote.Remove(publicId);
        }
    }

    async Task RefreshRemoteAsync(string publicId)
    {
        var ids = RecordsFor(publicId).Select(r => r.Id).ToList();
        if (ids.Count == 0) return;
        RemoteCapture remote;
        try { remote = await api.GetCaptureAsync(publicId); }
        catch (ApiException) { return; }
        var now = time.GetUtcNow();
        foreach (var id in ids) await store.UpdateAsync(id, r => r with { Remote = remote, RemoteFetchedAt = now });
        RecordsChanged?.Invoke();
    }

    async Task RemoveRemoteAsync(string publicId)
    {
        lock (gate)
        {
            deletedRemote.Add(publicId);
            if (deletedRemote.Count > DeletedMemory) deletedRemote.RemoveRange(0, deletedRemote.Count - DeletedMemory);
        }
        foreach (var record in RecordsFor(publicId))
            await RemoveQuietlyAsync(record.Id);
        RecordsChanged?.Invoke();
    }

    /// <summary>This device's upload finished: a copy that arrived from elsewhere for the same capture goes.</summary>
    async Task DropRemoteCopiesAsync(string publicId, Guid keep)
    {
        var copies = RecordsFor(publicId).Where(r => r.Id != keep && r.Source == CaptureSource.Remote).ToList();
        foreach (var copy in copies) await RemoveQuietlyAsync(copy.Id);
        if (copies.Count > 0) RecordsChanged?.Invoke();
    }

    /// <summary>Removes the app's own record and files (never anything in the Screenshots folder).</summary>
    async Task RemoveQuietlyAsync(Guid id)
    {
        try { await store.RemoveAsync(id); }
        catch (IOException e) { Log.Warn("couldn't remove a capture: {E}", e); }
    }

    // --- Search ----------------------------------------------------------------------------

    /// <summary>
    /// Every term must appear (case-insensitive) in the OCR text, tags, app, window or page address.
    /// An empty query gives the newest 20.
    /// </summary>
    public IReadOnlyList<CaptureRecord> Search(string query)
    {
        var terms = query.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var records = store.Records;
        if (terms.Length == 0) return [.. records.Take(RecentCount)];
        return [.. records.Where(r =>
        {
            var haystack = string.Join("\n", [r.Meta.Ocr, r.Meta.App ?? "", r.Meta.Window ?? "", r.Meta.Url ?? "", .. r.Meta.Tags]).ToLowerInvariant();
            return terms.All(haystack.Contains);
        })];
    }
}

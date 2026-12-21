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
/// locked, and its events fire on any thread. Drops, copies and captures from elsewhere are done by
/// <see cref="DropBatcher"/>, <see cref="LinkCopier"/> and <see cref="RemoteSync"/>, behind the
/// methods here.
/// </summary>
public sealed class CaptureEngine : IEngineContext
{
    public const int RecentCount = 20;
    public static TimeSpan HotkeyCopyWindow { get; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long a capture.created from elsewhere waits before it's fetched: this device's own
    /// upload can be announced before its response arrives, and must land first (API.md §6.5).
    /// </summary>
    public static TimeSpan EchoSettle { get; } = TimeSpan.FromSeconds(3);
    public const int CatchUpCount = 20;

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
    readonly LinkCopier copier;
    readonly DropBatcher drops;
    readonly RemoteSync remote;

    public CaptureEngine(AppSettings settings, LocalStore store, UploadQueue queue, ICaptureApi api, IImageNormalizer normalizer,
        IImageAnalyzer analyzer, IContextReader context, IClipboardWriter writer, TimeProvider time, Func<TimeSpan, Task>? settle = null)
    {
        this.settings = settings; this.store = store; this.queue = queue; this.api = api; this.normalizer = normalizer;
        this.analyzer = analyzer; this.context = context; this.writer = writer; this.time = time;
        copier = new LinkCopier(this);
        drops = new DropBatcher(this, copier, (image, frontmost) =>
            IngestAsync(image.Data, CaptureSource.Dropped, frontmost, image.Filename, sourceUrl: image.SourceUrl));
        remote = new RemoteSync(this, settle ?? (d => Task.Delay(d, time)));
    }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<CaptureRecord> Records => store.Records;

    /// <summary>Set by the app from the account state; the hotkey says so when it can't upload.</summary>
    public bool SignedIn { get; set; } = true;

    /// <summary>The records changed (a capture, an upload step, a copy that refreshed links).</summary>
    public event Action? RecordsChanged;

    /// <summary>A message for the HUD. The same text twice is raised twice.</summary>
    public event Action<string>? HudRequested;

    public Task ReloadAsync() { RecordsChanged?.Invoke(); return Task.CompletedTask; }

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
            if (source == CaptureSource.Hotkey) await copier.CopyExistingForHotkeyAsync(existing);
            if (source == CaptureSource.Folder) await MarkAsScreenshotAsync(existing, filename);
            return existing.Id;
        }
        lock (gate)
        {
            if (!inFlight.Add(normalized.PixelHash))
            {
                contextCancel.Cancel();
                if (source == CaptureSource.Hotkey) copier.WaitForInFlight(normalized.PixelHash);
                return null;
            }
        }
        try
        {
            // Another ingest of these pixels may have finished between the lookup and the claim.
            if (store.FindByPixelHash(normalized.PixelHash) is { } landed)
            {
                contextCancel.Cancel();
                if (source == CaptureSource.Hotkey) await copier.CopyExistingForHotkeyAsync(landed);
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
            if (source == CaptureSource.Hotkey) copier.StartHotkeyFeedback(id);
            return id;
        }
        finally
        {
            bool hotkeyArrived;
            lock (gate)
            {
                inFlight.Remove(normalized.PixelHash);
                hotkeyArrived = copier.TakeHotkeyWaiting(normalized.PixelHash);
            }
            if (hotkeyArrived && source != CaptureSource.Hotkey && store.FindByPixelHash(normalized.PixelHash) is { } done)
                await copier.CopyExistingForHotkeyAsync(done);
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

    /// <summary>Called by the upload queue whenever a record changes.</summary>
    public async Task RecordDidChangeAsync(CaptureRecord record)
    {
        RecordsChanged?.Invoke();
        await drops.RecordDidChangeAsync(record);
        if (record.Status == CaptureStatus.Uploaded && record.Remote is { } uploaded) await remote.DropRemoteCopiesAsync(uploaded.PublicId, record.Id);
        await copier.RecordDidChangeAsync(record);
    }

    /// <summary>The hotkey's copy window closed: if the upload hasn't finished, say where the link will be.</summary>
    public Task HotkeyDeadlinePassedAsync(Guid id) => copier.HotkeyDeadlinePassedAsync(id);

    // --- Copy buttons (LinkCopier) -----------------------------------------------------------

    public Task CopyImageAsync(Guid id) => copier.CopyImageAsync(id);
    public Task CopyUrlAsync(Guid id) => copier.CopyAsync(HotkeyCopies.DefaultLink, id);
    public Task CopyShareUrlAsync(Guid id) => copier.CopyAsync(HotkeyCopies.ShareLink, id);
    public Task CopyAiPasteAsync(Guid id) => copier.CopyAsync(HotkeyCopies.AiPaste, id);

    // --- Dropped images (DropBatcher, BEHAVIOR.md §14.3) -------------------------------------

    /// <summary>Images dropped on the flyout; their links are copied together once all have uploaded.</summary>
    public Task IngestDroppedAsync(IReadOnlyList<DroppedImage> images, int skipped, int failedDownloads, FrontApp? frontmost) =>
        drops.IngestDroppedAsync(images, failedDownloads, frontmost);

    /// <summary>Batches whose 60 s are up stop waiting: their links stay in the flyout.</summary>
    internal void ExpireDropBatches() => drops.ExpireDropBatches();

    // --- Realtime: captures made elsewhere (RemoteSync, BEHAVIOR.md §13) ---------------------

    /// <summary>Acts on a change notice from the account's channel.</summary>
    public Task ApplyAsync(RealtimeEvent e) => remote.ApplyAsync(e);

    /// <summary>After (re)connecting, makes the account's newest captures match the server.</summary>
    public Task CatchUpAsync() => remote.CatchUpAsync();

    /// <summary>Waits for every fetch and download realtime events have started.</summary>
    public Task WaitForRemoteWorkAsync() => remote.WaitForRemoteWorkAsync();

    /// <summary>How many realtime jobs are still running.</summary>
    public int PendingRemoteWork => remote.PendingRemoteWork;

    /// <summary>For tests: runs just before a capture from elsewhere is written.</summary>
    internal Func<Task>? BeforeRemoteSave { get => remote.BeforeRemoteSave; set => remote.BeforeRemoteSave = value; }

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

    // --- What the helpers share (IEngineContext) ---------------------------------------------
    AppSettings IEngineContext.Settings => settings;
    LocalStore IEngineContext.Store => store;
    UploadQueue IEngineContext.Queue => queue;
    ICaptureApi IEngineContext.Api => api;
    IImageNormalizer IEngineContext.Normalizer => normalizer;
    IClipboardWriter IEngineContext.Writer => writer;
    TimeProvider IEngineContext.Time => time;
    Lock IEngineContext.Gate => gate;
    IReadOnlySet<string> IEngineContext.InFlight => inFlight;
    void IEngineContext.RaiseRecordsChanged() => RecordsChanged?.Invoke();
}

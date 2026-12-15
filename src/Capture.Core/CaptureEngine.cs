using Capture.Core.Api;
using Capture.Core.Clipboard;
using Capture.Core.Image;
using Capture.Core.Inputs;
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
    /// <summary>The hotkey copy-window timers, kept so they aren't collected before they fire.</summary>
    readonly Dictionary<Guid, ITimer> hotkeyTimers = [];

    public CaptureEngine(AppSettings settings, LocalStore store, UploadQueue queue, ICaptureApi api, IImageNormalizer normalizer,
        IImageAnalyzer analyzer, IContextReader context, IClipboardWriter writer, TimeProvider time)
    {
        this.settings = settings; this.store = store; this.queue = queue; this.api = api; this.normalizer = normalizer;
        this.analyzer = analyzer; this.context = context; this.writer = writer; this.time = time;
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
    public async Task<Guid?> IngestAsync(byte[] data, CaptureSource source, FrontApp? frontmost, string? filename, bool markedScreenshot = false)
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
            if (!inFlight.Add(normalized.PixelHash)) { contextCancel.Cancel(); return null; }
        try
        {
            // Another ingest of these pixels may have finished between the lookup and the claim.
            if (store.FindByPixelHash(normalized.PixelHash) is { } landed) { contextCancel.Cancel(); return landed.Id; }

            var (thumb, analysis) = await Task.Run(async () =>
                (normalizer.Thumbnail(normalized.Data), await analyzer.AnalyzeAsync(normalized.Data, CancellationToken.None)));
            var ctx = await pendingContext;

            // Folder and hotkey captures are screenshots by where they come from; the clipboard
            // only when Snipping Tool made it.
            var kind = source is CaptureSource.Folder or CaptureSource.Hotkey || markedScreenshot || normalized.IsScreenshot
                ? CaptureKind.Screenshot : CaptureKind.Clipboard;
            var id = Guid.NewGuid();
            var name = id.ToString().ToUpperInvariant();
            var meta = new CaptureMeta(kind, now.ToUnixTimeSeconds(), ctx.App, ctx.Window, ctx.Url, analysis.Ocr, analysis.Tags, filename).Truncated();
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
            lock (gate) inFlight.Remove(normalized.PixelHash);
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

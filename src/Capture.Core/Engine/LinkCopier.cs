using Capture.Core.Api;
using Capture.Core.Clipboard;
using Capture.Core.Settings;
using Capture.Core.Store;

namespace Capture.Core;

/// <summary>
/// The copy buttons and the hotkey's link feedback (BEHAVIOR.md §4, §8): picks what to copy, fetches
/// fresh links when they're over a day old, writes the clipboard, and runs the hotkey's 60 s copy window.
/// </summary>
internal sealed class LinkCopier(IEngineContext ctx)
{
    /// <summary>
    /// Pixel hashes a hotkey capture arrived for while another ingest of the same pixels was under
    /// way (Snipping Tool copies and saves one snip): that ingest copies the link once it lands.
    /// Guarded by the engine's gate.
    /// </summary>
    readonly HashSet<string> hotkeyWaiting = [];
    /// <summary>The hotkey copy-window timers, kept so they aren't collected before they fire.</summary>
    readonly Dictionary<Guid, ITimer> hotkeyTimers = [];

    /// <summary>A hotkey capture of pixels already being ingested: copy once that ingest lands.</summary>
    public void WaitForInFlight(string pixelHash)
    {
        lock (ctx.Gate) hotkeyWaiting.Add(pixelHash);
    }

    /// <summary>Whether a hotkey capture waited on this ingest; clears the wait.</summary>
    public bool TakeHotkeyWaiting(string pixelHash)
    {
        lock (ctx.Gate) return hotkeyWaiting.Remove(pixelHash);
    }

    /// <summary>Tells the user at once when a hotkey link can't arrive, and checks back when the 60 s close.</summary>
    public void StartHotkeyFeedback(Guid id)
    {
        if (!ctx.SignedIn || ctx.Queue.SignedOut)
        {
            ctx.Announce(HudMessages.SignInForLink);
            return;
        }
        lock (ctx.Gate)
        {
            hotkeyTimers.Remove(id, out var old);
            old?.Dispose();
            hotkeyTimers[id] = ctx.Time.CreateTimer(_ =>
            {
                lock (ctx.Gate) { hotkeyTimers.Remove(id, out var t); t?.Dispose(); }
                _ = HotkeyDeadlinePassedAsync(id);
            }, null, CaptureEngine.HotkeyCopyWindow + TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>The copy window closed: if the upload hasn't finished, say where the link will be.</summary>
    public Task HotkeyDeadlinePassedAsync(Guid id)
    {
        if (ctx.Store.Find(id) is { CopyUrlWhenUploadedBy: not null } r && (r.Status == CaptureStatus.Queued || r.Status == CaptureStatus.Uploading))
            ctx.Announce(HudMessages.StillUploadingLink);
        return Task.CompletedTask;
    }

    /// <summary>The hotkey on something already captured: copy its link now, or when it uploads.</summary>
    public async Task CopyExistingForHotkeyAsync(CaptureRecord existing)
    {
        if (existing.Status == CaptureStatus.Uploaded)
        {
            await CopyAsync(ctx.Settings.ControlShift4Copies, existing.Id);
            return;
        }
        var deadline = ctx.Time.GetUtcNow() + CaptureEngine.HotkeyCopyWindow;
        await ctx.Store.UpdateAsync(existing.Id, r => r with { CopyUrlWhenUploadedBy = deadline });
        ctx.RaiseRecordsChanged();
        ctx.Queue.Kick();
        StartHotkeyFeedback(existing.Id);
    }

    /// <summary>The copy part of a record change: a hotkey capture's link once it uploads, or why not.</summary>
    public async Task RecordDidChangeAsync(CaptureRecord record)
    {
        if (record.CopyUrlWhenUploadedBy is not { } deadline) return;
        switch (record.Status)
        {
            case var s when s == CaptureStatus.Uploaded:
                await ClearCopyDeadlineAsync(record.Id);
                if (ctx.Time.GetUtcNow() <= deadline) await CopyAsync(ctx.Settings.ControlShift4Copies, record.Id);
                else ctx.Announce(HudMessages.LinkReady);
                break;
            case CaptureStatus.Failed:
                await ClearCopyDeadlineAsync(record.Id);
                ctx.Announce(HudMessages.UploadFailed);
                break;
            case CaptureStatus.Held:
                ctx.Announce(HudMessages.VerifyForLink);
                break;
        }
    }

    async Task ClearCopyDeadlineAsync(Guid id)
    {
        await ctx.Store.UpdateAsync(id, r => r with { CopyUrlWhenUploadedBy = null });
        ctx.RaiseRecordsChanged();
    }

    /// <summary>Copies the image itself, as PNG, so pasting locally works as before.</summary>
    public async Task CopyImageAsync(Guid id)
    {
        if (ctx.Store.Find(id) is not { } record) return;
        byte[] png;
        try
        {
            var data = await File.ReadAllBytesAsync(ctx.Store.ImagePath(record));
            png = record.Mime == "image/png" ? data : await Task.Run(() => ctx.Normalizer.ToPng(data));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            Log.Warn("copy image failed: {E}", e);
            return;
        }
        ctx.Announce(ctx.Writer.WritePng(png) ? HudMessages.ImageCopied : HudMessages.CopyFailed);
    }

    public async Task CopyAsync(HotkeyCopies kind, Guid id)
    {
        if (ctx.Store.Find(id) is not { } record) return;
        if (record.Status != CaptureStatus.Uploaded || record.Remote is not { } remote)
        {
            ctx.Announce(HudMessages.StillUploading);
            return;
        }
        var now = ctx.Time.GetUtcNow();
        if (kind == HotkeyCopies.ShareLink)
        {
            // Always ask the server: it may have been unshared or deleted on the web since.
            try
            {
                remote = await ctx.Api.SetSharedAsync(remote.PublicId, true);
                await SaveAsync(remote, id, now);
            }
            catch (ApiException e)
            {
                ctx.Announce(Message(e, HudMessages.ShareFailed));
                return;
            }
            ctx.Announce(ctx.Writer.WriteText(remote.ShareUrl) ? HudMessages.ShareCopied : HudMessages.CopyFailed);
            return;
        }
        try
        {
            remote = await FreshRemoteAsync(id);
            record = ctx.Store.Find(id) ?? record;
        }
        catch (ApiException e)
        {
            ctx.Announce(Message(e, HudMessages.RefreshFailed));
            return;
        }
        if (kind == HotkeyCopies.AiPaste)
        {
            var text = AiPasteFormatter.Format(record.Meta, record.Kind, record.CreatedAt, remote.Url, TimeZoneInfo.Local);
            ctx.Announce(ctx.Writer.WriteText(text) ? HudMessages.AiCopied : HudMessages.CopyFailed);
        }
        else
        {
            ctx.Announce(ctx.Writer.WriteText(remote.Url) ? HudMessages.LinkCopied : HudMessages.CopyFailed);
        }
    }

    /// <summary>
    /// The record's links, refreshed from the API first when they're over a day old. When the
    /// refresh fails only for a transient reason and the stored link is still safe, it's used.
    /// </summary>
    public async Task<RemoteCapture> FreshRemoteAsync(Guid id)
    {
        if (ctx.Store.Find(id) is not { Remote: { } remote } record) throw new ApiException(ApiErrorKind.Network);
        var now = ctx.Time.GetUtcNow();
        if (!LinkPolicy.NeedsRefresh(record.RemoteFetchedAt, now)) return remote;
        try
        {
            var fresh = await ctx.Api.GetCaptureAsync(remote.PublicId);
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
        await ctx.Store.UpdateAsync(id, r => r with { Remote = remote, RemoteFetchedAt = now });
        ctx.RaiseRecordsChanged();
    }

    static string Message(ApiException e, string fallback) => e switch
    {
        { Kind: ApiErrorKind.Unauthorized } => HudMessages.SignInToCopy,
        { Kind: ApiErrorKind.Rejected, Status: 404 } => HudMessages.DeletedOnWeb,
        _ => fallback,
    };
}

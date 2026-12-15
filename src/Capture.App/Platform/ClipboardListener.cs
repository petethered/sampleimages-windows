using Capture.Core;
using Capture.Core.Inputs;

namespace Capture.App.Platform;

/// <summary>
/// Turns clipboard changes into copied images (BEHAVIOR.md §2.1, §3). Whatever was on the
/// clipboard at start isn't new; the app's own writes and anything marked do-not-record are
/// skipped; a busy clipboard is retried a few times, then let go.
/// </summary>
public sealed class ClipboardListener : IClipboardSource
{
    public const int OpenTries = 10;
    /// <summary>Copied image files bigger than this are ignored rather than read into memory.</summary>
    public const long MaxFileBytes = 200L * 1024 * 1024;
    const int WmClipboardUpdate = 0x031D;

    readonly IClipboardAccess access;
    readonly IContextReader context;
    readonly Func<IReadOnlyList<string>> excluded;
    readonly TimeSpan retryDelay;
    readonly SemaphoreSlim serial = new(1, 1);
    readonly Lock gate = new();
    readonly HashSet<uint> ignored = [];
    uint last;

    public ClipboardListener(IClipboardAccess access, IContextReader context, Func<IReadOnlyList<string>> excluded, TimeSpan? retryDelay = null)
    {
        this.access = access;
        this.context = context;
        this.excluded = excluded;
        this.retryDelay = retryDelay ?? TimeSpan.FromMilliseconds(30);
        last = access.SequenceNumber;
    }

    public event Action<CopiedImage>? ImageCopied;
    public bool Paused { get; set; }

    /// <summary>Starts listening through <paramref name="window"/> (WM_CLIPBOARDUPDATE, no polling).</summary>
    public void Listen(HiddenWindow window)
    {
        window.Message += (msg, _, _) => { if (msg == WmClipboardUpdate) _ = HandleChangeAsync(); };
        if (!Native.AddClipboardFormatListener(window.Handle)) Log.Error("clipboard listener not added: {E}", System.Runtime.InteropServices.Marshal.GetLastPInvokeError());
    }

    /// <summary>The sequence number of a write the app made itself, so it isn't captured.</summary>
    public void Ignore(uint sequence)
    {
        lock (gate) ignored.Add(sequence);
    }

    /// <summary>Looks at the clipboard after a change. Safe to call when nothing changed.</summary>
    public async Task HandleChangeAsync()
    {
        await serial.WaitAsync();
        try
        {
            var sequence = access.SequenceNumber;
            lock (gate)
            {
                if (sequence == last) return;
                last = sequence;
                if (ignored.Remove(sequence)) return;
                ignored.RemoveWhere(s => s < sequence);
            }
            if (Paused) return;
            // The foreground app at the moment of the copy, before any waiting.
            var front = context.Frontmost();
            var copied = await Task.Run(() => ReadImage(front));
            if (copied is not null) ImageCopied?.Invoke(copied);
        }
        catch (Exception e)
        {
            Log.Error("clipboard read failed: {E}", e);
        }
        finally { serial.Release(); }
    }

    CopiedImage? ReadImage(FrontApp? front)
    {
        if (!Open()) return null;
        ClipboardDecision decision;
        byte[]? data = null;
        string? owner;
        try
        {
            var formats = access.Formats();
            // The do-not-record markers come before anything else is read, file paths included.
            if (formats.Contains(ClipboardFilter.ExcludeMonitor) || formats.Contains(ClipboardFilter.SelfMarker)) return null;
            owner = access.OwnerProcess();
            var snapshot = new ClipboardSnapshot(formats,
                formats.Contains(ClipboardFilter.HDrop) ? access.Files() : [],
                front?.ProcessName, owner,
                formats.Contains(ClipboardFilter.HistoryFormat) ? access.ReadDword(ClipboardFilter.HistoryFormat) : null,
                formats.Contains(ClipboardFilter.CloudFormat) ? access.ReadDword(ClipboardFilter.CloudFormat) : null);
            decision = ClipboardFilter.Decide(snapshot, excluded());
            if (decision is ClipboardDecision.ReadFormat f) data = access.Read(f.Format);
        }
        finally { access.Close(); }

        switch (decision)
        {
            case ClipboardDecision.ReadFormat { Format: ClipboardFilter.Dib or ClipboardFilter.DibV5 } when data is { Length: > 0 }:
                data = WicImageNormalizer.DibToPng(data);
                break;
            case ClipboardDecision.ReadFile file:
                data = ReadFile(file.Path);
                break;
            case ClipboardDecision.Skip skip:
                Log.Debug("clipboard skipped: {R}", Log.Public(skip.Reason));
                return null;
        }
        if (data is not { Length: > 0 }) return null;
        Log.Info("clipboard image ({F}, {N} bytes)", Log.Public(decision is ClipboardDecision.ReadFormat r ? r.Format : "file"), data.Length);
        return new CopiedImage(data, front, ClipboardFilter.IsSnippingTool(owner));
    }

    bool Open()
    {
        for (var i = 0; i < OpenTries; i++)
        {
            if (access.TryOpen()) return true;
            if (retryDelay > TimeSpan.Zero) Thread.Sleep(retryDelay);
        }
        Log.Warn("clipboard busy, skipped after {N} tries", OpenTries);
        return false;
    }

    /// <summary>Reads a copied image file, never changing it.</summary>
    static byte[]? ReadFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxFileBytes) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var data = new byte[stream.Length];
            stream.ReadExactly(data);
            return data;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn("copied file unreadable: {E}", e);
            return null;
        }
    }
}

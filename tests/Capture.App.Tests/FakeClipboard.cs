using Capture.App.Platform;
using Capture.Core.Inputs;

namespace Capture.App.Tests;

/// <summary>An in-memory clipboard: a sequence number, formats with data, files, and an owner.</summary>
public sealed class FakeClipboard : IClipboardAccess
{
    readonly Lock gate = new();
    Dictionary<string, byte[]> formats = [];
    List<string> files = [];
    string? owner;
    uint sequence = 1;
    bool open;

    /// <summary>How many more times <see cref="TryOpen"/> fails, as when another app holds the clipboard.</summary>
    public int BusyFor { get; set; }
    public int OpenAttempts { get; private set; }

    /// <summary>Another app copies something.</summary>
    public void Copy(Dictionary<string, byte[]> items, string? ownerProcess = null, params string[] copiedFiles)
    {
        lock (gate)
        {
            formats = new(items);
            files = [.. copiedFiles];
            if (files.Count > 0) formats[ClipboardFilter.HDrop] = [];
            owner = ownerProcess;
            sequence++;
        }
    }

    public uint SequenceNumber { get { lock (gate) return sequence; } }

    public bool TryOpen()
    {
        lock (gate)
        {
            OpenAttempts++;
            if (BusyFor > 0) { BusyFor--; return false; }
            open = true;
            return true;
        }
    }

    public void Close() { lock (gate) open = false; }

    public IReadOnlySet<string> Formats() { lock (gate) { Assert.True(open); return formats.Keys.ToHashSet(); } }
    public IReadOnlyList<string> Files() { lock (gate) { Assert.True(open); return [.. files]; } }
    public byte[]? Read(string format) { lock (gate) { Assert.True(open); return formats.GetValueOrDefault(format); } }
    public uint? ReadDword(string format) => Read(format) is { Length: >= 4 } b ? BitConverter.ToUInt32(b) : null;
    public string? OwnerProcess() { lock (gate) return owner; }

    public uint Write(IReadOnlyList<(string Format, byte[] Data)> items)
    {
        lock (gate)
        {
            formats = items.ToDictionary(i => i.Format, i => i.Data);
            files = [];
            owner = "Capture";
            return ++sequence;
        }
    }

    public byte[]? Get(string format) { lock (gate) return formats.GetValueOrDefault(format); }
}

public sealed class FixedContext(FrontApp? app) : IContextReader
{
    public FrontApp? Frontmost() => app;
    public Task<CaptureContext> ReadAsync(FrontApp? a, CancellationToken ct) =>
        Task.FromResult(new CaptureContext(a?.DisplayName, a?.WindowTitle, null));
}

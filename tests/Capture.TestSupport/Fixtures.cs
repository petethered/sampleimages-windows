using Capture.Core.Api;
using Capture.Core.Store;

namespace Capture.Core.Tests;

public static class Fixtures
{
    /// <summary>The harnesses' fake-clock instant (Unix 1_797_000_000, 2026-12-11 UTC); records default to just after it.</summary>
    const long Epoch = 1_797_000_000_000;
    static long made;

    /// <summary>A record with sensible defaults, like the Mac's <c>CaptureRecord.sample</c>.</summary>
    public static CaptureRecord Record(Guid? id = null, DateTimeOffset? createdAt = null, CaptureStatus? status = null,
        string? pixelHash = null, CaptureKind kind = CaptureKind.Screenshot, CaptureSource source = CaptureSource.Clipboard,
        string ocr = "", string[]? tags = null, string? app = "Terminal", string? window = null, string? url = null,
        RemoteCapture? remote = null)
    {
        var i = id ?? Guid.NewGuid();
        // Milliseconds, as records.json keeps them. A fixed clock, a millisecond later for each record, so
        // records made in turn are newer in turn without reading the real time.
        var at = createdAt ?? DateTimeOffset.FromUnixTimeMilliseconds(Epoch + Interlocked.Increment(ref made));
        return new CaptureRecord(i, at, kind, source,
            new CaptureMeta(kind, at.ToUnixTimeSeconds(), app, window, url, ocr, tags ?? [], null),
            pixelHash ?? Guid.NewGuid().ToString(), $"{i.ToString().ToUpperInvariant()}.png",
            $"{i.ToString().ToUpperInvariant()}.jpg", "image/png", status ?? CaptureStatus.Queued, remote);
    }

    public static string TempDir() => Directory.CreateTempSubdirectory("capture-tests-").FullName;
}


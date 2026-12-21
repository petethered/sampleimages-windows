using Capture.Core.Api;
using Capture.Core.Store;

namespace Capture.Core.Tests;

public static class Fixtures
{
    /// <summary>A record with sensible defaults, like the Mac's <c>CaptureRecord.sample</c>.</summary>
    public static CaptureRecord Record(Guid? id = null, DateTimeOffset? createdAt = null, CaptureStatus? status = null,
        string? pixelHash = null, CaptureKind kind = CaptureKind.Screenshot, CaptureSource source = CaptureSource.Clipboard,
        string ocr = "", string[]? tags = null, string? app = "Terminal", string? window = null, string? url = null,
        RemoteCapture? remote = null)
    {
        var i = id ?? Guid.NewGuid();
        // Milliseconds, as records.json keeps them.
        var at = createdAt ?? DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return new CaptureRecord(i, at, kind, source,
            new CaptureMeta(kind, at.ToUnixTimeSeconds(), app, window, url, ocr, tags ?? [], null),
            pixelHash ?? Guid.NewGuid().ToString(), $"{i.ToString().ToUpperInvariant()}.png",
            $"{i.ToString().ToUpperInvariant()}.jpg", "image/png", status ?? CaptureStatus.Queued, remote);
    }

    public static string TempDir() => Directory.CreateTempSubdirectory("capture-tests-").FullName;
}


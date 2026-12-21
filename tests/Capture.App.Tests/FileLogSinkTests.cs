using Capture.App.Platform;
using Capture.Core;
using Microsoft.Extensions.Time.Testing;
using Capture.Core.Tests;

namespace Capture.App.Tests;

public sealed class FileLogSinkTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("capture-logs-").FullName;
    public void Dispose() => TempFolder.Remove(dir);

    [Fact]
    public void RollsDailyAndKeepsSevenDays()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 9, 30, 0, TimeSpan.Zero));
        time.SetLocalTimeZone(TimeZoneInfo.Utc);
        File.WriteAllText(Path.Combine(dir, "capture-20261206.log"), "old");   // 8 days ago
        File.WriteAllText(Path.Combine(dir, "capture-20261208.log"), "kept");  // 6 days ago
        File.WriteAllText(Path.Combine(dir, "notes.txt"), "not ours");

        var sink = new FileLogSink(dir, time);
        sink.Write(LogLevel.Info, "first");
        time.Advance(TimeSpan.FromDays(1));
        sink.Write(LogLevel.Warn, "second");

        Assert.False(File.Exists(Path.Combine(dir, "capture-20261206.log")));
        Assert.True(File.Exists(Path.Combine(dir, "capture-20261208.log")));
        Assert.True(File.Exists(Path.Combine(dir, "notes.txt")));
        Assert.Equal("09:30:00.000 INFO first", File.ReadAllText(Path.Combine(dir, "capture-20261214.log")).TrimEnd());
        Assert.Equal("09:30:00.000 WARN second", File.ReadAllText(Path.Combine(dir, "capture-20261215.log")).TrimEnd());
    }
}

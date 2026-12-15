using System.Diagnostics;
using Capture.App.Platform;
using Capture.Core.Settings;

namespace Capture.App.Tests;

public sealed class FolderWatcherTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("capture-shots-").FullName;
    readonly List<string> seen = [];
    ScreenshotFolder? watcher;

    public void Dispose()
    {
        watcher?.Dispose();
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }

    ScreenshotFolder Watch(Func<string?>? locate = null, FolderWatchMode mode = FolderWatchMode.Auto, double recheck = 60)
    {
        watcher = new ScreenshotFolder(locate ?? (() => dir), TimeProvider.System, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(recheck));
        watcher.FileAppeared += p => { lock (seen) seen.Add(p); };
        watcher.Apply(mode);
        return watcher;
    }

    List<string> Seen { get { lock (seen) return [.. seen]; } }

    static async Task<bool> WaitFor(Func<bool> condition, double seconds = 3)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(seconds))
        {
            if (condition()) return true;
            await Task.Delay(50);
        }
        return condition();
    }

    [Fact]
    public void StartReportsAMissingFolder()
    {
        var missing = Watch(() => Path.Combine(dir, "nope"));
        Assert.False(missing.Watching);
        missing.Dispose();
        Assert.True(Watch().Watching);
    }

    [Fact]
    public async Task EmitsScreenshotByName()
    {
        Watch();
        var file = Path.Combine(dir, "Screenshot (12).png");
        File.WriteAllBytes(file, "png"u8.ToArray());
        Assert.True(await WaitFor(() => Seen.Count == 1));
        Assert.Equal(file, Seen[0]);
    }

    [Fact]
    public async Task EmitsAnyNewImageFile()
    {
        Watch();
        File.WriteAllBytes(Path.Combine(dir, "Snip 2026-12-14 095700.JPG"), "jpg"u8.ToArray());
        Assert.True(await WaitFor(() => Seen.Count == 1));
    }

    [Fact]
    public void EmitsByXattr() => Assert.Skip("mac only: the screen-capture xattr");

    [Fact]
    public async Task IgnoresOtherFiles()
    {
        Watch();
        File.WriteAllText(Path.Combine(dir, "notes.txt"), "x");
        File.WriteAllText(Path.Combine(dir, "Screenshot 2026.pdf"), "x");
        var hidden = Path.Combine(dir, "hidden.png");
        File.WriteAllText(hidden, "x");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        Directory.CreateDirectory(Path.Combine(dir, "folder.png"));
        await Task.Delay(600);
        Assert.Empty(Seen);
    }

    [Fact]
    public async Task IgnoresFilesOlderThanSince()
    {
        var old = Path.Combine(dir, "Screenshot (1).png");
        File.WriteAllText(old, "old");
        File.SetCreationTimeUtc(old, DateTime.UtcNow.AddHours(-1));
        Watch();
        var fresh = Path.Combine(dir, "Screenshot (2).png");
        File.WriteAllText(fresh, "new");
        Assert.True(await WaitFor(() => Seen.Count == 1));
        await Task.Delay(400);
        Assert.Equal([fresh], Seen);
    }

    [Fact]
    public async Task WaitsForStableSize()
    {
        Watch();
        var file = Path.Combine(dir, "Screenshot (3).png");
        await using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            stream.Write("a"u8);
            stream.Flush();
            for (var i = 0; i < 5; i++)
            {
                await Task.Delay(80);
                stream.Write("more"u8);
                stream.Flush();
            }
        }
        Assert.True(await WaitFor(() => Seen.Count == 1));
        await Task.Delay(500);
        Assert.Single(Seen);
        Assert.Equal(21, new FileInfo(file).Length);
    }

    [Fact]
    public async Task NeverModifiesFile()
    {
        Watch();
        var file = Path.Combine(dir, "Screenshot (4).png");
        File.WriteAllText(file, "png bytes");
        var before = new FileInfo(file);
        var (written, created, length) = (before.LastWriteTimeUtc, before.CreationTimeUtc, before.Length);
        Assert.True(await WaitFor(() => Seen.Count == 1));
        var after = new FileInfo(file);
        Assert.Equal(written, after.LastWriteTimeUtc);
        Assert.Equal(created, after.CreationTimeUtc);
        Assert.Equal(length, after.Length);
        Assert.Equal("png bytes", File.ReadAllText(file));
    }

    [Fact]
    public async Task StartsWatchingWhenFolderAppears()
    {
        var later = Path.Combine(dir, "Screenshots");
        var w = Watch(() => later, recheck: 0.2);
        Assert.False(w.Watching);
        Directory.CreateDirectory(later);
        Assert.True(await WaitFor(() => w.Watching));
        Assert.Equal(later, w.Path);
        File.WriteAllText(Path.Combine(later, "Screenshot (5).png"), "x");
        Assert.True(await WaitFor(() => Seen.Count == 1));
    }

    [Fact]
    public async Task FollowsTheFolderWhenItMoves()
    {
        // OneDrive can move the Screenshots folder.
        var first = Directory.CreateDirectory(Path.Combine(dir, "a")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(dir, "b")).FullName;
        var current = first;
        var w = Watch(() => current, recheck: 0.2);
        Assert.Equal(first, w.Path);
        current = second;
        Assert.True(await WaitFor(() => w.Path == second));
        File.WriteAllText(Path.Combine(second, "Screenshot (6).png"), "x");
        Assert.True(await WaitFor(() => Seen.Count == 1));
    }

    [Fact]
    public async Task OffStopsWatching()
    {
        var w = Watch();
        w.Apply(FolderWatchMode.Off);
        Assert.False(w.Watching);
        File.WriteAllText(Path.Combine(dir, "Screenshot (7).png"), "x");
        await Task.Delay(500);
        Assert.Empty(Seen);
        w.Apply(FolderWatchMode.On);
        Assert.True(w.Watching);
    }
}

public class ScreenshotSettingsTests
{
    [Fact] public void PetesMac() => Assert.Skip("mac only: reads macOS screencapture defaults");
    [Fact] public void ClipboardTargetDoesNotWatch() => Assert.Skip("mac only: macOS screenshot settings");
    [Fact] public void AllSaveShortcutsOffDoesNotWatch() => Assert.Skip("mac only: macOS screenshot settings");
    [Fact] public void DefaultLocationIsDesktop() => Assert.Skip("mac only: macOS screenshot settings");
    [Fact] public void AbsoluteLocationKept() => Assert.Skip("mac only: macOS screenshot settings");

    [Fact]
    public void CurrentReadsThisMac()
    {
        // The Windows version: the known Screenshots folder resolves to a path (it may not exist yet).
        var path = ScreenshotFolder.LocateScreenshots();
        Assert.False(string.IsNullOrEmpty(path));
        Assert.True(Path.IsPathRooted(path));
    }

    [Fact]
    public void AutoWatchesWhenFolderExists()
    {
        var dir = Directory.CreateTempSubdirectory("capture-auto-").FullName;
        try
        {
            using var w = new ScreenshotFolder(() => dir, TimeProvider.System);
            w.Apply(FolderWatchMode.Auto);
            Assert.True(w.Watching);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

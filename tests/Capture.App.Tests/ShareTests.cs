using Capture.App.Platform;
using Capture.Core.Inputs;
using Capture.Core.Store;
using Capture.Core.Tests;

namespace Capture.App.Tests;

public sealed class FakeSharedData : ISharedData
{
    public List<(string Name, byte[] Bytes)> Files { get; } = [];
    public byte[]? Bitmap { get; init; }
    public Action? OnCompleted { get; init; }
    public bool Completed;

    public Task<IReadOnlyList<SharedFile>> FilesAsync() =>
        Task.FromResult<IReadOnlyList<SharedFile>>([.. Files.Select(f => new SharedFile(f.Name, () => Task.FromResult<Stream>(new MemoryStream(f.Bytes))))]);

    public Task<Stream?> BitmapAsync() => Task.FromResult<Stream?>(Bitmap is null ? null : new MemoryStream(Bitmap));

    public void ReportCompleted()
    {
        OnCompleted?.Invoke();
        Completed = true;
    }
}

public class ShareReceiverTests
{
    static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 1, 2, 3];

    [Fact]
    public async Task SharedFilesAreCopiedBeforeCompleting()
    {
        var inbox = Fixtures.TempDir();
        IReadOnlyList<string> seen = [];
        var data = new FakeSharedData { OnCompleted = () => seen = ShareInbox.Pending(inbox) };
        data.Files.Add(("Screenshot 2026-12-15.png", Png));
        data.Files.Add(("notes.txt", "hello"u8.ToArray()));
        var paths = await ShareReceiver.CollectAsync(data, inbox);
        Assert.True(data.Completed);
        var path = Assert.Single(paths);
        Assert.Equal("Screenshot 2026-12-15.png", Path.GetFileName(path));
        Assert.Equal(Png, File.ReadAllBytes(path));
        Assert.Equal(paths, seen);
        Directory.Delete(inbox, true);
    }

    [Fact]
    public async Task SharedBitmapBecomesAFile()
    {
        var inbox = Fixtures.TempDir();
        var paths = await ShareReceiver.CollectAsync(new FakeSharedData { Bitmap = Png }, inbox);
        var path = Assert.Single(paths);
        Assert.EndsWith(".png", path);
        Assert.Equal(Png, File.ReadAllBytes(path));
        Directory.Delete(inbox, true);
    }

    [Fact]
    public async Task NothingUsableStillCompletes()
    {
        var inbox = Fixtures.TempDir();
        var data = new FakeSharedData();
        data.Files.Add(("notes.txt", "hello"u8.ToArray()));
        Assert.Empty(await ShareReceiver.CollectAsync(data, inbox));
        Assert.True(data.Completed);
        Directory.Delete(inbox, true);
    }

    [Fact]
    public async Task TwoSharesWithTheSameNameDontCollide()
    {
        var inbox = Fixtures.TempDir();
        var a = new FakeSharedData(); a.Files.Add(("shot.png", Png));
        var b = new FakeSharedData(); b.Files.Add(("shot.png", [.. Png, 9]));
        var first = await ShareReceiver.CollectAsync(a, inbox);
        var second = await ShareReceiver.CollectAsync(b, inbox);
        Assert.NotEqual(first[0], second[0]);
        Assert.Equal(2, ShareInbox.Pending(inbox).Count);
        Directory.Delete(inbox, true);
    }
}

public class ShareHandoffTests
{
    [Fact]
    public async Task ShareHandsFilesToTheRunningCopy()
    {
        var inbox = Fixtures.TempDir();
        var pipe = "capture-test-" + Guid.NewGuid().ToString("N");
        var got = new TaskCompletionSource<IReadOnlyList<string>>();
        using var listener = ShareHandoff.Listen(pipe, inbox, paths => got.TrySetResult(paths));
        var file = Path.Combine(inbox, "one", "shot.png");
        Assert.True(await ShareHandoff.TrySendAsync(pipe, [file]));
        Assert.Equal([file], await got.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Directory.Delete(inbox, true);
    }

    [Fact]
    public async Task NoListenerMeansNotSent()
    {
        var pipe = "capture-test-" + Guid.NewGuid().ToString("N");
        var started = DateTime.UtcNow;
        Assert.False(await ShareHandoff.TrySendAsync(pipe, [@"C:\x\shot.png"]));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task PipeIgnoresPathsOutsideTheShareFolder()
    {
        var inbox = Fixtures.TempDir();
        var pipe = "capture-test-" + Guid.NewGuid().ToString("N");
        var got = new TaskCompletionSource<IReadOnlyList<string>>();
        using var listener = ShareHandoff.Listen(pipe, inbox, paths => got.TrySetResult(paths));
        var inside = Path.Combine(inbox, "one", "shot.png");
        Assert.True(await ShareHandoff.TrySendAsync(pipe,
            [@"C:\Windows\secret.png", Path.Combine(inbox, "..", "escape.png"), inbox + "-sibling\\x.png", inside]));
        Assert.Equal([inside], await got.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Directory.Delete(inbox, true);
    }
}

public class AppModelShareTests
{
    [Fact]
    public async Task SharedImageUploadsWithoutContextAndItsCopyIsDeleted()
    {
        var front = new FixedContext(new FrontApp("SnippingTool", "Snipping Tool", "Snip"));
        using var h = await AppHarness.CreateAsync(token: "dev", context: front);
        var inbox = Path.Combine(h.Root, "share");
        var folder = Path.Combine(inbox, "abc");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "shot.png");
        File.WriteAllBytes(path, FixtureImages.Image("shared"));
        h.Model.Start();
        await h.Model.IngestSharedAsync([path], inbox);
        Assert.True(await AppHarness.Eventually(() => h.Store.Records.Any(r => r.Status == CaptureStatus.Uploaded)));
        var r = Assert.Single(h.Store.Records);
        Assert.Equal(CaptureSource.Dropped, r.Source);
        Assert.Null(r.Meta.App);
        Assert.True(await AppHarness.Eventually(() => h.Hud.Contains("✓ Link copied")));
        Assert.False(Directory.Exists(folder));
        Assert.True(Directory.Exists(inbox));
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task PendingSharesAreFoundAtStartup()
    {
        var inbox = Fixtures.TempDir();
        Directory.CreateDirectory(Path.Combine(inbox, "a"));
        Directory.CreateDirectory(Path.Combine(inbox, "b"));
        File.WriteAllBytes(Path.Combine(inbox, "a", "one.png"), [1]);
        File.WriteAllBytes(Path.Combine(inbox, "b", "two.jpg"), [2]);
        Assert.Equal(2, ShareInbox.Pending(inbox).Count);
        Assert.Empty(ShareInbox.Pending(Path.Combine(inbox, "missing")));
        Directory.Delete(inbox, true);
    }
}

public class SharePackageTests
{
    static string Repo(params string[] parts) =>
        Path.GetFullPath(Path.Combine([AppContext.BaseDirectory, "..", "..", "..", "..", "..", .. parts]));

    [Fact]
    public void ManifestIdentityMatchesSharePackage()
    {
        var package = System.Xml.Linq.XDocument.Load(Repo("packaging", "share", "AppxManifest.xml"));
        var identity = package.Descendants().Single(e => e.Name.LocalName == "Identity");
        var app = System.Xml.Linq.XDocument.Load(Repo("src", "Capture.App", "app.manifest"));
        var msix = app.Descendants().Single(e => e.Name.LocalName == "msix");
        Assert.Equal((string?)identity.Attribute("Name"), (string?)msix.Attribute("packageName"));
        Assert.Equal((string?)identity.Attribute("Publisher"), (string?)msix.Attribute("publisher"));
        Assert.Equal(ShareRegistration.PackageName, (string?)identity.Attribute("Name"));
        var application = package.Descendants().Single(e => e.Name.LocalName == "Application");
        Assert.Equal((string?)application.Attribute("Id"), (string?)msix.Attribute("applicationId"));
        Assert.Equal("Capture.exe", (string?)application.Attribute("Executable"));
    }

    [Fact]
    public void SharePackageTakesEveryImageTypeCaptureReads()
    {
        var package = System.Xml.Linq.XDocument.Load(Repo("packaging", "share", "AppxManifest.xml"));
        var types = package.Descendants().Where(e => e.Name.LocalName == "FileType").Select(e => e.Value).ToHashSet();
        foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".webp", ".heic" })
        {
            Assert.Contains(ext, types);
            Assert.True(ImageFiles.IsImageExtension("x" + ext), ext);
        }
    }
}

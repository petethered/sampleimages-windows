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
        using var inboxFolder = new TempFolder();
        var inbox = inboxFolder.Path;
        string[] seen = [];
        var data = new FakeSharedData { OnCompleted = () => seen = Directory.GetFiles(inbox, "*", SearchOption.AllDirectories) };
        data.Files.Add(("Screenshot 2026-12-15.png", Png));
        data.Files.Add(("notes.txt", "hello"u8.ToArray()));
        var paths = await ShareReceiver.CollectAsync(data, inbox);
        Assert.True(data.Completed);
        var path = Assert.Single(paths);
        Assert.Equal("Screenshot 2026-12-15.png", Path.GetFileName(path));
        Assert.Equal(Png, File.ReadAllBytes(path));
        var copied = Assert.Single(seen);
        Assert.Equal(Png, File.ReadAllBytes(path));
        Assert.Equal(Path.GetFileName(path), Path.GetFileName(copied));
        Assert.Equal(paths, ShareInbox.Pending(inbox));
    }

    [Fact]
    public async Task SharedBitmapBecomesAFile()
    {
        using var inboxFolder = new TempFolder();
        var inbox = inboxFolder.Path;
        var paths = await ShareReceiver.CollectAsync(new FakeSharedData { Bitmap = Png }, inbox);
        var path = Assert.Single(paths);
        Assert.EndsWith(".png", path);
        Assert.Equal(Png, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task NothingUsableStillCompletes()
    {
        using var inboxFolder = new TempFolder();
        var inbox = inboxFolder.Path;
        var data = new FakeSharedData();
        data.Files.Add(("notes.txt", "hello"u8.ToArray()));
        Assert.Empty(await ShareReceiver.CollectAsync(data, inbox));
        Assert.True(data.Completed);
    }

    [Fact]
    public async Task TwoSharesWithTheSameNameDontCollide()
    {
        using var inboxFolder = new TempFolder();
        var inbox = inboxFolder.Path;
        var a = new FakeSharedData(); a.Files.Add(("shot.png", Png));
        var b = new FakeSharedData(); b.Files.Add(("shot.png", [.. Png, 9]));
        var first = await ShareReceiver.CollectAsync(a, inbox);
        var second = await ShareReceiver.CollectAsync(b, inbox);
        Assert.NotEqual(first[0], second[0]);
        Assert.Equal(2, ShareInbox.Pending(inbox).Count);
    }
}

public class ShareHandoffTests
{
    [Fact]
    public void PipeNameIsPerUser()
    {
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        Assert.EndsWith(sid, ShareHandoff.PipeName);
        Assert.StartsWith("com.meezer.capturesampleimages.share", ShareHandoff.PipeName);
    }

    [Fact]
    public async Task ShareHandsFilesToTheRunningCopy()
    {
        using var inboxFolder = new TempFolder();
        var inbox = inboxFolder.Path;
        var pipe = "capture-test-" + Guid.NewGuid().ToString("N");
        var got = new TaskCompletionSource<IReadOnlyList<string>>();
        using var listener = ShareHandoff.Listen(pipe, inbox, paths => got.TrySetResult(paths));
        var file = Path.Combine(inbox, "one", "shot.png");
        Assert.True(await ShareHandoff.TrySendAsync(pipe, [file]));
        Assert.Equal([file], await got.Task.WaitAsync(TimeSpan.FromSeconds(5)));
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
        using var inboxFolder = new TempFolder();
        var inbox = inboxFolder.Path;
        var pipe = "capture-test-" + Guid.NewGuid().ToString("N");
        var got = new TaskCompletionSource<IReadOnlyList<string>>();
        using var listener = ShareHandoff.Listen(pipe, inbox, paths => got.TrySetResult(paths));
        var inside = Path.Combine(inbox, "one", "shot.png");
        Assert.True(await ShareHandoff.TrySendAsync(pipe,
            [@"C:\Windows\secret.png", Path.Combine(inbox, "..", "escape.png"), inbox + "-sibling\\x.png", inside]));
        Assert.Equal([inside], await got.Task.WaitAsync(TimeSpan.FromSeconds(5)));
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

}

public class ShareInboxTests
{
    [Fact]
    public void PendingSharesAreFoundAtStartup()
    {
        using var inboxFolder = new TempFolder();
        var inbox = inboxFolder.Path;
        Directory.CreateDirectory(Path.Combine(inbox, "a"));
        Directory.CreateDirectory(Path.Combine(inbox, "b"));
        File.WriteAllBytes(Path.Combine(inbox, "a", "one.png"), [1]);
        File.WriteAllBytes(Path.Combine(inbox, "b", "two.jpg"), [2]);
        Assert.Equal(2, ShareInbox.Pending(inbox).Count);
        Assert.Empty(ShareInbox.Pending(Path.Combine(inbox, "missing")));
    }

    [Fact]
    public void PendingSkipsSharesStillBeingWrittenAndStrayRootFiles()
    {
        using var inboxFolder = new TempFolder();
        var inbox = inboxFolder.Path;
        Directory.CreateDirectory(Path.Combine(inbox, "abc" + ShareInbox.PartialSuffix));
        File.WriteAllBytes(Path.Combine(inbox, "abc" + ShareInbox.PartialSuffix, "half.png"), [1]);
        File.WriteAllBytes(Path.Combine(inbox, "stray.png"), [2]);
        Assert.Empty(ShareInbox.Pending(inbox));
    }

    [Fact]
    public void RemoveDeletesOnlyShareFoldersInsideTheInbox()
    {
        using var inboxFolder = new TempFolder();
        var inbox = inboxFolder.Path;
        var share = Path.Combine(inbox, "one");
        Directory.CreateDirectory(share);
        File.WriteAllBytes(Path.Combine(share, "a.png"), [1]);
        using var outsideFolder = new TempFolder();
        var outside = outsideFolder.Path;
        File.WriteAllBytes(Path.Combine(outside, "b.png"), [2]);
        ShareInbox.Remove(inbox, [Path.Combine(share, "a.png"), Path.Combine(outside, "b.png")]);
        Assert.False(Directory.Exists(share));
        Assert.True(Directory.Exists(inbox));
        Assert.True(File.Exists(Path.Combine(outside, "b.png")));
    }
}

public class SharePackageTests
{
    static string Repo(params string[] parts) => TestPaths.Repo(parts);

    [Fact]
    public void ManifestIdentityMatchesSharePackage()
    {
        var package = System.Xml.Linq.XDocument.Load(Repo("packaging", "share", "AppxManifest.xml"));
        var identity = package.Descendants().Single(e => e.Name.LocalName == "Identity");
        var app = System.Xml.Linq.XDocument.Load(Repo("src", "Capture.Share", "app.manifest"));
        var msix = app.Descendants().Single(e => e.Name.LocalName == "msix");
        Assert.Equal((string?)identity.Attribute("Name"), (string?)msix.Attribute("packageName"));
        Assert.Equal((string?)identity.Attribute("Publisher"), (string?)msix.Attribute("publisher"));
        Assert.Equal(ShareRegistration.PackageName, (string?)identity.Attribute("Name"));
        var application = package.Descendants().Single(e => e.Name.LocalName == "Application");
        Assert.Equal((string?)application.Attribute("Id"), (string?)msix.Attribute("applicationId"));
        Assert.Equal("Capture.Share.exe", (string?)application.Attribute("Executable"));
    }

    [Fact]
    public void TheAppAndItsHooksHaveNoPackageIdentity()
    {
        // Velopack runs its hooks as Capture.exe. With the package identity they could not re-register the
        // package (it is in use by the hook itself) and the relaunch after an update failed (0x80073CF9).
        var app = System.Xml.Linq.XDocument.Load(Repo("src", "Capture.App", "app.manifest"));
        Assert.DoesNotContain(app.Descendants(), e => e.Name.LocalName == "msix");
    }

    [Fact]
    public void SharePackageTakesEveryImageTypeCaptureReads()
    {
        var package = System.Xml.Linq.XDocument.Load(Repo("packaging", "share", "AppxManifest.xml"));
        var types = package.Descendants().Where(e => e.Name.LocalName == "FileType").Select(e => e.Value).ToHashSet();
        Assert.NotEmpty(ImageFiles.Extensions);
        foreach (var ext in ImageFiles.Extensions) Assert.Contains(ext, types);
    }
}

public class ShareRegistrationOptionsTests
{
    [Fact]
    public void RegistrationIsNeverDeferred()
    {
        // A deferred registration loses its external location: the next launch fails with 0x80073CF9 and the
        // app won't start (seen updating 1.0.0 to 1.0.1). Forcing a shutdown made Windows wait on the hook
        // until Velopack killed it, racing the relaunch. With the identity on Capture.Share.exe only, nothing
        // uses the package during the hooks, so the registration completes at once.
        var options = ShareRegistration.Options(@"C:\Apps\Capture\current");
        Assert.False(options.DeferRegistrationWhenPackagesAreInUse);
        Assert.False(options.ForceAppShutdown);
        Assert.True(options.ForceUpdateFromAnyVersion);
        Assert.Equal(new Uri(@"C:\Apps\Capture\current"), options.ExternalLocationUri);
    }
}

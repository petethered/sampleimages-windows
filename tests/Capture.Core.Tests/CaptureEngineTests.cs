using Capture.Core.Api;
using Capture.Core.Inputs;
using Capture.Core.Settings;
using Capture.Core.Store;
using Microsoft.Extensions.Time.Testing;

namespace Capture.Core.Tests;

/// <summary>An engine wired to fakes: temp store, scripted API, fake clipboard, settable clock.</summary>
public sealed class EngineHarness : IDisposable
{
    public readonly string Root = Fixtures.TempDir();
    public readonly FakeTimeProvider Time = new(DateTimeOffset.FromUnixTimeSeconds(1_797_000_000));
    public readonly FakeApi Api;
    public readonly FakeWriter Writer = new();
    public readonly AppSettings Settings;
    public LocalStore Store = null!;
    public UploadQueue Queue = null!;
    public CaptureEngine Engine = null!;
    public readonly List<string> Hud = [];

    public static readonly FrontApp Terminal = new("WindowsTerminal", "Terminal", null);
    public static readonly byte[] Png = FixtureImages.Image("seed4");

    EngineHarness(FakeApi api)
    {
        Api = api;
        Settings = AppSettings.Load(Path.Combine(Root, "settings.json"));
    }

    public static async Task<EngineHarness> CreateAsync(FakeApi? api = null)
    {
        var h = new EngineHarness(api ?? new FakeApi());
        h.Store = await LocalStore.OpenAsync(Path.Combine(h.Root, "store"));
        h.Queue = new UploadQueue(h.Store, h.Api, h.Time, (_, _) => Task.CompletedTask);
        h.Engine = h.NewEngine(settle: _ => Task.CompletedTask);
        h.Engine.HudRequested += m => { lock (h.Hud) h.Hud.Add(m); };
        return h;
    }

    /// <summary>An engine over this harness's store, queue and fakes.</summary>
    public CaptureEngine NewEngine(Func<TimeSpan, Task>? settle = null) =>
        new(Settings, Store, Queue, Api, new FakeNormalizer(), new FakeAnalyzer(), new FakeContext(), Writer, Time, settle);

    public string? LastHud { get { lock (Hud) return Hud.LastOrDefault(); } }
    public Task UploadAsync() => Queue.DrainAsync(Engine.RecordDidChangeAsync);
    public void Advance(double seconds) => Time.Advance(TimeSpan.FromSeconds(seconds));

    /// <summary>Puts an uploaded record in the store whose links were fetched <paramref name="age"/> ago.</summary>
    public async Task<CaptureRecord> UploadedRecordAsync(TimeSpan age, RemoteCapture remote)
    {
        var r = Fixtures.Record(createdAt: Time.GetUtcNow(), status: CaptureStatus.Uploaded) with
        {
            Remote = remote,
            RemoteFetchedAt = Time.GetUtcNow() - age,
        };
        await Store.AddAsync(r, Png, []);
        return r;
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}

public class CaptureEngineTests
{
    static RemoteCapture WithLink(string link) => new("7fKq2ZxN9mWb4RtY", link, "s", link, false, 1);

    [Fact]
    public async Task ClipboardImageQueued()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Clipboard, EngineHarness.Terminal, null);
        var r = Assert.Single(h.Engine.Records);
        Assert.Equal(CaptureStatus.Queued, r.Status);
        Assert.Equal(CaptureKind.Clipboard, r.Kind);
        Assert.Equal("Terminal", r.Meta.App);
        Assert.Equal("ssh user@host", r.Meta.Window);
        Assert.Equal("Error 502", r.Meta.Ocr);
        Assert.Equal(["terminal"], r.Meta.Tags);
        Assert.Equal(CaptureKind.Clipboard, r.Meta.Kind);
        Assert.Equal(1_797_000_000, r.Meta.CreatedAt);
        Assert.True(File.Exists(h.Store.ThumbPath(r)));
        Assert.EndsWith(".png", r.ImageFile);
        Assert.Equal(r.Id.ToString().ToUpperInvariant() + ".jpg", r.ThumbFile);
    }

    [Fact]
    public async Task ScreenshotMarkedClipboardImageIsScreenshot()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestAsync(FixtureImages.Image("seed5"), CaptureSource.Clipboard, EngineHarness.Terminal, null, markedScreenshot: true);
        Assert.Equal(CaptureKind.Screenshot, h.Engine.Records[0].Kind);
        Assert.Equal(CaptureKind.Screenshot, h.Engine.Records[0].Meta.Kind);
    }

    [Fact]
    public async Task FolderAndHotkeyAreScreenshots()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Folder, null, "Screenshot (1).png");
        await h.Engine.IngestAsync(FixtureImages.Image("seed9"), CaptureSource.Hotkey, null, null);
        Assert.All(h.Engine.Records, r => Assert.Equal(CaptureKind.Screenshot, r.Kind));
        Assert.Contains(h.Engine.Records, r => r.Meta.Filename == "Screenshot (1).png");
    }

    [Fact]
    public async Task DuplicatePixelsNotReingested()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestAsync(FixtureImages.Image("seed6", "png"), CaptureSource.Clipboard, null, null);
        await h.Engine.IngestAsync(FixtureImages.Image("seed6", "tiff"), CaptureSource.Clipboard, null, null);
        Assert.Single(h.Engine.Records);
    }

    [Fact]
    public async Task ClipboardThenFolderCopyOfSamePixelsMakesOneRecord()
    {
        // Snipping Tool copies the snip and also auto-saves it to the Screenshots folder.
        using var h = await EngineHarness.CreateAsync();
        var first = await h.Engine.IngestAsync(FixtureImages.Image("snip", "png"), CaptureSource.Clipboard, null, null, markedScreenshot: true);
        var second = await h.Engine.IngestAsync(FixtureImages.Image("snip", "file"), CaptureSource.Folder, null, "Screenshot 2026-12-14 095700.png");
        Assert.Single(h.Engine.Records);
        Assert.NotNull(first);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task NotAnImageIgnored()
    {
        using var h = await EngineHarness.CreateAsync();
        Assert.Null(await h.Engine.IngestAsync("hello"u8.ToArray(), CaptureSource.Clipboard, null, null));
        Assert.Empty(h.Engine.Records);
    }

    [Fact]
    public async Task HotkeyCopiesURLWhenUploadedInTime()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Hotkey, EngineHarness.Terminal, null);
        h.Advance(10);
        await h.UploadAsync();
        Assert.Equal(Samples.Remote().Url, h.Writer.Text);
        Assert.Equal("✓ Link copied", h.LastHud);
        Assert.Null(h.Engine.Records[0].CopyUrlWhenUploadedBy);
    }

    [Fact]
    public async Task HotkeyCopiesChosenKind()
    {
        using var h = await EngineHarness.CreateAsync();
        h.Settings.ControlShift4Copies = HotkeyCopies.ShareLink;
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Hotkey, EngineHarness.Terminal, null);
        await h.UploadAsync();
        Assert.Equal(Samples.Remote().ShareUrl, h.Writer.Text);
        Assert.True(h.Api.Shared[0].Shared);
    }

    [Fact]
    public async Task HotkeyLateUploadDoesNotTouchClipboard()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Hotkey, EngineHarness.Terminal, null);
        h.Writer.UserCopied("something the user copied since");
        h.Advance(61);
        await h.UploadAsync();
        Assert.Equal("something the user copied since", h.Writer.Text);
        Assert.Equal("Link ready in SampleImages", h.LastHud);
    }

    [Fact]
    public async Task HotkeyFailureLeavesClipboard()
    {
        using var h = await EngineHarness.CreateAsync(new FakeApi(FakeApi.FailUpload(ApiErrorKind.TooLarge, 413)));
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Hotkey, EngineHarness.Terminal, null);
        await h.UploadAsync();
        Assert.Null(h.Writer.Text);
        Assert.Equal("⚠ Upload failed: retry", h.LastHud);
    }

    [Fact]
    public async Task ClipboardUploadDoesNotCopy()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Clipboard, EngineHarness.Terminal, null);
        await h.UploadAsync();
        Assert.Null(h.Writer.Text);
        Assert.Equal(CaptureStatus.Uploaded, h.Engine.Records[0].Status);
    }

    [Fact]
    public async Task CopyURLUsesFreshLinkWithoutFetching()
    {
        using var h = await EngineHarness.CreateAsync();
        var r = await h.UploadedRecordAsync(TimeSpan.FromHours(1), Samples.Remote(token: "fresh"));
        await h.Engine.CopyUrlAsync(r.Id);
        Assert.Equal(Samples.Remote(token: "fresh").Url, h.Writer.Text);
        Assert.Empty(h.Api.Fetched);
        Assert.Equal("✓ Link copied", h.LastHud);
    }

    [Fact]
    public async Task CopyURLRefreshesStaleLink()
    {
        using var h = await EngineHarness.CreateAsync(new FakeApi { Capture = id => Samples.Remote(id, token: "new") });
        var r = await h.UploadedRecordAsync(TimeSpan.FromDays(2), Samples.Remote(token: "old"));
        await h.Engine.CopyUrlAsync(r.Id);
        Assert.Equal(["7fKq2ZxN9mWb4RtY"], h.Api.Fetched);
        Assert.Equal(Samples.Remote(token: "new").Url, h.Writer.Text);
        Assert.EndsWith("t=new", h.Store.Find(r.Id)?.Remote?.PrivateUrl);
        Assert.Equal(h.Time.GetUtcNow(), h.Store.Find(r.Id)?.RemoteFetchedAt);
    }

    [Fact]
    public async Task CopyURLOfflineNearExpiryRefuses()
    {
        using var h = await EngineHarness.CreateAsync(new FakeApi { Capture = _ => throw new ApiException(ApiErrorKind.Network) });
        var link = LinkPolicyTests.PrivateLink(h.Time.GetUtcNow().AddDays(3));
        var r = await h.UploadedRecordAsync(TimeSpan.FromDays(27), WithLink(link));
        await h.Engine.CopyUrlAsync(r.Id);
        Assert.Null(h.Writer.Text);
        Assert.Equal("Couldn't refresh the link: check your connection", h.LastHud);
    }

    [Fact]
    public async Task CopyURLOfflineStillValidCopies()
    {
        using var h = await EngineHarness.CreateAsync(new FakeApi { Capture = _ => throw new ApiException(ApiErrorKind.Network) });
        var link = LinkPolicyTests.PrivateLink(h.Time.GetUtcNow().AddDays(20));
        var r = await h.UploadedRecordAsync(TimeSpan.FromDays(2), WithLink(link));
        await h.Engine.CopyUrlAsync(r.Id);
        Assert.Equal(link, h.Writer.Text);
    }

    [Fact]
    public async Task CopyShareMarksShared()
    {
        using var h = await EngineHarness.CreateAsync();
        var r = await h.UploadedRecordAsync(TimeSpan.FromMinutes(1), Samples.Remote());
        await h.Engine.CopyShareUrlAsync(r.Id);
        Assert.Equal([true], h.Api.Shared.Select(s => s.Shared));
        Assert.Equal(Samples.Remote().ShareUrl, h.Writer.Text);
        Assert.True(h.Store.Find(r.Id)?.Remote?.Shared);
        Assert.Equal("✓ Share URL copied", h.LastHud);
        // Always asks the server: the capture may have been unshared on the web since.
        await h.Engine.CopyShareUrlAsync(r.Id);
        Assert.Equal(2, h.Api.Shared.Count);
    }

    [Fact]
    public async Task CopyAIPasteUsesFormatter()
    {
        using var h = await EngineHarness.CreateAsync();
        var r = await h.UploadedRecordAsync(TimeSpan.FromMinutes(1), Samples.Remote());
        await h.Engine.CopyAiPasteAsync(r.Id);
        Assert.Contains(Samples.Remote().Url, h.Writer.Text);
        Assert.StartsWith("Screenshot (Terminal", h.Writer.Text);
        Assert.Equal("✓ Copied for AI paste", h.LastHud);
    }

    [Fact]
    public async Task CopyBeforeUploadDoesNothing()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Clipboard, null, null);
        await h.Engine.CopyUrlAsync(h.Engine.Records[0].Id);
        Assert.Null(h.Writer.Text);
        Assert.Equal("Still uploading…", h.LastHud);
    }

    [Fact]
    public async Task CopyImagePutsPNG()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Clipboard, null, null);
        await h.Engine.CopyImageAsync(h.Engine.Records[0].Id);
        Assert.Equal(EngineHarness.Png, h.Writer.Png);
        Assert.Equal("✓ Image copied", h.LastHud);
    }

    [Fact]
    public async Task CopyImageReencodesJpegAsPng()
    {
        using var h = await EngineHarness.CreateAsync();
        var jpeg = FixtureImages.Image("photo", "jpeg");
        await h.Engine.IngestAsync(jpeg, CaptureSource.Clipboard, null, null);
        await h.Engine.CopyImageAsync(h.Engine.Records[0].Id);
        Assert.Equal(new FakeNormalizer().ToPng(jpeg), h.Writer.Png);
    }

    [Fact]
    public async Task SearchMatchesAllTerms()
    {
        using var h = await EngineHarness.CreateAsync();
        var a = Fixtures.Record(createdAt: DateTimeOffset.FromUnixTimeSeconds(1), ocr: "Bad Gateway", app: "Edge", status: CaptureStatus.Uploaded);
        var b = Fixtures.Record(createdAt: DateTimeOffset.FromUnixTimeSeconds(2), ocr: "All good", tags: ["error message"], app: "Terminal");
        await h.Store.AddAsync(a, [], []);
        await h.Store.AddAsync(b, [], []);
        await h.Engine.ReloadAsync();
        Assert.Equal([a.Id], h.Engine.Search("gateway EDGE").Select(r => r.Id));
        Assert.Equal([b.Id], h.Engine.Search("error").Select(r => r.Id));
        Assert.Empty(h.Engine.Search("gateway terminal"));
        Assert.Equal([b.Id, a.Id], h.Engine.Search("  ").Select(r => r.Id));
    }

    [Fact]
    public async Task EmptySearchGivesNewest20()
    {
        using var h = await EngineHarness.CreateAsync();
        for (var i = 0; i < 25; i++)
            await h.Store.AddAsync(Fixtures.Record(createdAt: DateTimeOffset.FromUnixTimeSeconds(i), status: CaptureStatus.Uploaded), [], []);
        await h.Engine.ReloadAsync();
        Assert.Equal(20, h.Engine.Search("").Count);
    }

    [Fact]
    public async Task PausedStillAllowsHotkey()
    {
        using var h = await EngineHarness.CreateAsync();
        h.Settings.Paused = true;
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Hotkey, null, null);
        Assert.Single(h.Engine.Records);
    }

    [Fact]
    public async Task DuplicateHotkeyCopiesExistingLink()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Clipboard, null, null);
        await h.UploadAsync();
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Hotkey, null, null);
        Assert.Single(h.Engine.Records);
        Assert.Equal(Samples.Remote().Url, h.Writer.Text);
    }

    [Fact]
    public async Task DuplicateHotkeyBeforeUploadCopiesWhenItLands()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Clipboard, null, null);
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Hotkey, null, null);
        Assert.NotNull(h.Engine.Records[0].CopyUrlWhenUploadedBy);
        await h.UploadAsync();
        Assert.Equal(Samples.Remote().Url, h.Writer.Text);
    }

    [Fact]
    public async Task CopyURLDeletedOnWebRefuses()
    {
        using var h = await EngineHarness.CreateAsync(new FakeApi { Capture = _ => throw new ApiException(ApiErrorKind.Rejected, 404, "No such capture.") });
        var r = await h.UploadedRecordAsync(TimeSpan.FromDays(2), WithLink(LinkPolicyTests.PrivateLink(h.Time.GetUtcNow().AddDays(20))));
        await h.Engine.CopyUrlAsync(r.Id);
        Assert.Null(h.Writer.Text);
        Assert.Equal(HudMessages.DeletedOnWeb, h.LastHud);
    }

    [Fact]
    public async Task CopyURLSignedOutRefuses()
    {
        using var h = await EngineHarness.CreateAsync(new FakeApi { Capture = _ => throw new ApiException(ApiErrorKind.Unauthorized, 401) });
        var r = await h.UploadedRecordAsync(TimeSpan.FromDays(2), WithLink(LinkPolicyTests.PrivateLink(h.Time.GetUtcNow().AddDays(20))));
        await h.Engine.CopyUrlAsync(r.Id);
        Assert.Null(h.Writer.Text);
        Assert.Equal(HudMessages.SignInToCopy, h.LastHud);
    }

    [Fact]
    public async Task ShareFailureSaysSo()
    {
        using var h = await EngineHarness.CreateAsync(new FakeApi { Capture = _ => throw new ApiException(ApiErrorKind.Network) });
        var r = await h.UploadedRecordAsync(TimeSpan.FromMinutes(1), Samples.Remote());
        await h.Engine.CopyShareUrlAsync(r.Id);
        Assert.Null(h.Writer.Text);
        Assert.Equal(HudMessages.ShareFailed, h.LastHud);
    }

    [Fact]
    public async Task ConcurrentDuplicateIngestsMakeOneRecord()
    {
        using var h = await EngineHarness.CreateAsync();
        await Task.WhenAll(
            h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Clipboard, null, null),
            h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Clipboard, null, null),
            h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Clipboard, null, null));
        Assert.Single(h.Engine.Records);
    }

    [Fact]
    public async Task HotkeyWhileSignedOutSaysSo()
    {
        using var h = await EngineHarness.CreateAsync();
        h.Engine.SignedIn = false;
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Hotkey, null, null);
        Assert.Single(h.Engine.Records);
        Assert.Equal(HudMessages.SignInForLink, h.LastHud);
    }

    [Fact]
    public async Task HotkeyHeldForVerificationSaysSo()
    {
        using var h = await EngineHarness.CreateAsync(new FakeApi(FakeApi.FailUpload(ApiErrorKind.EmailNotVerified, 403)));
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Hotkey, null, null);
        await h.UploadAsync();
        Assert.Equal(HudMessages.VerifyForLink, h.LastHud);
    }

    [Fact]
    public async Task HotkeyStillUploadingAtDeadlineSaysSo()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Hotkey, null, null);
        h.Advance(61);   // the engine's own 60 s timer fires
        Assert.Equal(HudMessages.StillUploadingLink, h.LastHud);
        await h.Engine.HotkeyDeadlinePassedAsync(h.Engine.Records[0].Id);
        Assert.Equal(HudMessages.StillUploadingLink, h.LastHud);
    }

    [Fact]
    public async Task HotkeyDeadlineQuietOnceUploaded()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Hotkey, null, null);
        await h.UploadAsync();
        h.Advance(61);
        await h.Engine.HotkeyDeadlinePassedAsync(h.Engine.Records[0].Id);
        Assert.Equal(HudMessages.LinkCopied, h.LastHud);
    }

    [Fact]
    public async Task CopyFailureSaysSo()
    {
        using var h = await EngineHarness.CreateAsync();
        var r = await h.UploadedRecordAsync(TimeSpan.FromMinutes(1), Samples.Remote());
        h.Writer.Fail = true;
        await h.Engine.CopyUrlAsync(r.Id);
        Assert.Equal(HudMessages.CopyFailed, h.LastHud);
        await h.Engine.CopyImageAsync(r.Id);
        Assert.Equal(HudMessages.CopyFailed, h.LastHud);
        Assert.DoesNotContain(HudMessages.LinkCopied, h.Hud);
    }

    [Fact]
    public async Task FolderCopyOfAClipboardCaptureMakesItAScreenshot()
    {
        // Win+PrtScn puts the shot on the clipboard and, a second later, in the Screenshots folder.
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestAsync(FixtureImages.Image("prtscn", "png"), CaptureSource.Clipboard, null, null);
        await h.Engine.IngestAsync(FixtureImages.Image("prtscn", "file"), CaptureSource.Folder, null, "Screenshot (3).png");
        var r = Assert.Single(h.Engine.Records);
        Assert.Equal(CaptureKind.Screenshot, r.Kind);
        Assert.Equal(CaptureKind.Screenshot, r.Meta.Kind);
        Assert.Equal("Screenshot (3).png", r.Meta.Filename);
    }

    [Fact]
    public async Task FolderCopyAfterUploadChangesNothing()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestAsync(FixtureImages.Image("late", "png"), CaptureSource.Clipboard, null, null);
        await h.UploadAsync();
        await h.Engine.IngestAsync(FixtureImages.Image("late", "file"), CaptureSource.Folder, null, "Screenshot (4).png");
        Assert.Equal(CaptureKind.Clipboard, h.Engine.Records[0].Kind);
    }

    [Fact]
    public void HudStringsMatchTheMac()
    {
        Assert.Equal("✓ 3 links copied", HudMessages.LinksCopied(3));
        Assert.Equal("✓ Link copied", HudMessages.LinksCopied(1));
        Assert.Equal("Uploading… the link will be copied when it's done", HudMessages.DropUploading);
        Assert.Equal("Signed out. Sign in again to upload.", HudMessages.SignedOut);
    }

    [Fact]
    public async Task ContextReadStartsBeforeNormalizing()
    {
        // The address must come from the page in front at copy time, not after a slow decode.
        using var h = await EngineHarness.CreateAsync();
        var normalizer = new OrderedNormalizer();
        var context = new OrderedContext(normalizer);
        var engine = new CaptureEngine(h.Settings, h.Store, h.Queue, h.Api, normalizer, new FakeAnalyzer(), context, h.Writer, h.Time);
        await engine.IngestAsync(EngineHarness.Png, CaptureSource.Clipboard, EngineHarness.Terminal, null);
        Assert.False(context.NormalizedFirst);
    }

    sealed class OrderedNormalizer : Capture.Core.Image.IImageNormalizer
    {
        readonly FakeNormalizer inner = new();
        public volatile bool Ran;
        public Capture.Core.Image.NormalizedImage? Normalize(byte[] data) { Ran = true; return inner.Normalize(data); }
        public byte[] Thumbnail(byte[] normalized) => inner.Thumbnail(normalized);
        public byte[] ToPng(byte[] data) => inner.ToPng(data);
    }

    sealed class OrderedContext(OrderedNormalizer normalizer) : IContextReader
    {
        public bool? NormalizedFirst;
        public FrontApp? Frontmost() => null;
        public Task<CaptureContext> ReadAsync(FrontApp? app, CancellationToken ct)
        {
            NormalizedFirst = normalizer.Ran;
            return Task.FromResult(new CaptureContext(null, null, null));
        }
    }

    [Fact]
    public async Task HotkeyAfterFolderCopyOfTheSameSnipStillCopies()
    {
        // Snipping Tool copies and saves: if the Screenshots-folder file is ingested first, the
        // hotkey's link must still be copied once it uploads.
        using var h = await EngineHarness.CreateAsync();
        var context = new HeldContext();
        var engine = new CaptureEngine(h.Settings, h.Store, h.Queue, h.Api, new FakeNormalizer(), new FakeAnalyzer(), context, h.Writer, h.Time);
        var folder = engine.IngestAsync(EngineHarness.Png, CaptureSource.Folder, null, "Screenshot.png");
        await context.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var hotkey = engine.IngestAsync(EngineHarness.Png, CaptureSource.Hotkey, null, null);
        context.Release.SetResult();
        await folder;
        await hotkey;
        var r = Assert.Single(h.Store.Records);
        Assert.NotNull(r.CopyUrlWhenUploadedBy);
    }

    /// <summary>The first context read waits until released, holding that ingest in flight.</summary>
    sealed class HeldContext : IContextReader
    {
        int calls;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public FrontApp? Frontmost() => null;
        public async Task<CaptureContext> ReadAsync(FrontApp? app, CancellationToken ct)
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                Entered.SetResult();
                await Release.Task;
            }
            return new CaptureContext(null, null, null);
        }
    }
}

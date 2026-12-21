using Capture.Core.Api;
using Capture.Core.Inputs;
using Capture.Core.Realtime;
using Capture.Core.Store;

namespace Capture.Core.Tests;

public sealed class DropReaderTests : IDisposable
{
    readonly string dir = Fixtures.TempDir();
    static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];
    static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 9];

    string File(string name, byte[] data)
    {
        var path = Path.Combine(dir, name);
        System.IO.File.WriteAllBytes(path, data);
        return path;
    }

    static List<DroppedImage> Images(IReadOnlyList<DropItem> items) => [.. items.OfType<DropItem.Image>().Select(i => i.Value)];

    public void Dispose() => Directory.Delete(dir, recursive: true);

    [Fact]
    public void ReadsImageFilesInOrderWithNames()
    {
        var (items, skipped) = DropReader.Items([new DropEntry.File(File("b.png", Png)), new DropEntry.File(File("a.jpg", Jpeg))]);
        Assert.Equal(0, skipped);
        Assert.Equal(["b.png", "a.jpg"], Images(items).Select(i => i.Filename));
        Assert.Equal(Png, Images(items)[0].Data);
        Assert.All(Images(items), i => Assert.Null(i.SourceUrl));
    }

    [Fact]
    public void ReadsRawImageDataWithSourceURL()
    {
        var (items, _) = DropReader.Items([new DropEntry.ImageData(Png, "https://img.example.com/cat.png"), new DropEntry.ImageData(Jpeg, null)]);
        Assert.Equal([Png, Jpeg], Images(items).Select(i => i.Data));
        Assert.Equal(["https://img.example.com/cat.png", null], Images(items).Select(i => i.SourceUrl));
    }

    [Fact]
    public void VirtualImageWithoutAnExtensionIsKept()
    {
        // Edge and Chrome hand over a dragged image as a virtual file, often with no extension: judged by its bytes.
        var (items, skipped) = DropReader.Items([new DropEntry.VirtualFile("image", Png, "https://img.example.com/x"),
            new DropEntry.VirtualFile("page.html", "<html>"u8.ToArray(), null)]);
        Assert.Equal(1, skipped);
        var image = Assert.Single(Images(items));
        Assert.Equal("image", image.Filename);
        Assert.Equal("https://img.example.com/x", image.SourceUrl);
    }

    [Fact]
    public void DataURLIsDecoded()
    {
        var (items, _) = DropReader.Items([new DropEntry.Address("data:image/png;base64," + Convert.ToBase64String(Png))]);
        var image = Assert.Single(Images(items));
        Assert.Equal(Png, image.Data);
        Assert.Null(image.SourceUrl);
    }

    [Fact]
    public void HttpURLBecomesRemote()
    {
        var (items, _) = DropReader.Items([new DropEntry.Address("https://img.example.com/dog.jpg")]);
        Assert.Equal(new Uri("https://img.example.com/dog.jpg"), Assert.IsType<DropItem.Remote>(Assert.Single(items)).Url);
    }

    [Fact]
    public void SkipsPDFsFoldersTextAndOtherSchemes()
    {
        var folder = Directory.CreateDirectory(Path.Combine(dir, "folder.png")).FullName;
        var (items, skipped) = DropReader.Items([new DropEntry.File(File("doc.pdf", "%PDF-1.4"u8.ToArray())), new DropEntry.File(folder),
            new DropEntry.Address("hello"), new DropEntry.Address("ftp://x.example/a.png"), new DropEntry.Address("javascript:alert(1)"),
            new DropEntry.Address("data:text/html;base64,PGI+")]);
        Assert.Empty(items);
        Assert.Equal(6, skipped);
    }

    [Fact]
    public void MixedDropKeepsOrder()
    {
        var (items, skipped) = DropReader.Items([new DropEntry.File(File("1.png", Png)), new DropEntry.File(File("x.pdf", "%PDF"u8.ToArray())),
            new DropEntry.Address("https://img.example.com/2.png")]);
        Assert.Equal(1, skipped);
        Assert.Equal("1.png", Assert.IsType<DropItem.Image>(items[0]).Value.Filename);
        Assert.IsType<DropItem.Remote>(items[1]);
    }

    [Fact]
    public void OversizedFileIsSkipped()
    {
        var (items, skipped) = DropReader.Items([new DropEntry.File(File("big.png", new byte[64])), new DropEntry.File(File("ok.png", Png))], maxFileBytes: 32);
        Assert.Equal(1, skipped);
        Assert.Equal("ok.png", Assert.IsType<DropItem.Image>(Assert.Single(items)).Value.Filename);
    }

    [Fact]
    public void HugeDataURLIsSkipped()
    {
        var huge = "data:image/png;base64," + new string('A', DropReader.MaxDataUrlLength + 4);
        var (items, skipped) = DropReader.Items([new DropEntry.Address(huge)]);
        Assert.Empty(items);
        Assert.Equal(1, skipped);
    }

    [Fact]
    public void NeverModifiesTheSourceFile()
    {
        var path = File("keep.png", Png);
        var before = System.IO.File.GetLastWriteTimeUtc(path);
        using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) // another app has it open
            DropReader.Items([new DropEntry.File(path)]);
        Assert.Equal(before, System.IO.File.GetLastWriteTimeUtc(path));
        Assert.Equal(Png, System.IO.File.ReadAllBytes(path));
    }
}

public class DropLoaderTests
{
    sealed class FakeFetcher(Dictionary<string, byte[]> images, RemoteImageFailure? failure = null) : IRemoteImageFetcher
    {
        public Task<byte[]> FetchAsync(Uri url, CancellationToken ct = default) =>
            images.TryGetValue(url.AbsoluteUri, out var data) ? Task.FromResult(data)
                : throw new RemoteImageFetchException(failure ?? RemoteImageFailure.Unreachable);
    }

    static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 7];

    [Fact]
    public async Task DownloadsRemoteItemsKeepingTheirAddressAndOrder()
    {
        var local = new DroppedImage(Png, "a.png", null);
        var fetcher = new FakeFetcher(new() { ["https://img.example.com/b.png"] = Png, ["https://img.example.com/"] = Png });
        var (images, skipped, failed) = await DropLoader.LoadAsync([new DropItem.Image(local), new DropItem.Remote(new Uri("https://img.example.com/b.png")),
            new DropItem.Remote(new Uri("https://img.example.com/"))], fetcher);
        Assert.Equal((0, 0), (skipped, failed));
        Assert.Equal(["a.png", "b.png", null], images.Select(i => i.Filename));
        Assert.Equal([null, "https://img.example.com/b.png", "https://img.example.com/"], images.Select(i => i.SourceUrl));
    }

    [Fact]
    public async Task FailedDownloadsAreCounted()
    {
        var (images, skipped, failed) = await DropLoader.LoadAsync([new DropItem.Remote(new Uri("https://img.example.com/gone.png"))], new FakeFetcher([]));
        Assert.Empty(images);
        Assert.Equal((0, 1), (skipped, failed));
    }

    [Fact]
    public async Task OneBrokenItemDoesNotLoseTheDrop()
    {
        // A fetcher failing in an unexpected way counts as a failed download; the rest still upload.
        var local = new DroppedImage(Png, "a.png", null);
        var (images, skipped, failed) = await DropLoader.LoadAsync([new DropItem.Remote(new Uri("https://img.example.com/x.png")), new DropItem.Image(local)],
            new ThrowingFetcher());
        Assert.Equal("a.png", Assert.Single(images).Filename);
        Assert.Equal((0, 1), (skipped, failed));
    }

    sealed class ThrowingFetcher : IRemoteImageFetcher
    {
        public Task<byte[]> FetchAsync(Uri url, CancellationToken ct = default) => throw new UriFormatException("bad redirect");
    }

    [Fact]
    public async Task NonImageDownloadIsSkipped()
    {
        var (_, skipped, failed) = await DropLoader.LoadAsync([new DropItem.Remote(new Uri("https://img.example.com/page"))],
            new FakeFetcher([], RemoteImageFailure.NotImage));
        Assert.Equal((1, 0), (skipped, failed));
    }
}

public class DropIngestTests
{
    static DroppedImage Image(int seed, string? name = null, string? source = null) => new(FixtureImages.Image($"drop{seed}"), name, source);

    static string? Url(EngineHarness h, string name) => h.Engine.Records.FirstOrDefault(r => r.Meta.Filename == name)?.Remote?.Url;

    [Fact]
    public async Task OneDroppedImageCopiesItsLinkWhenUploaded()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestDroppedAsync([Image(1, "a.png")], 0, 0, null);
        Assert.Equal(HudMessages.DropUploading, h.LastHud);
        Assert.Null(h.Writer.Text);
        h.Advance(5);
        await h.UploadAsync();
        Assert.Equal(Samples.Remote().Url, h.Writer.Text);
        Assert.Equal("✓ Link copied", h.LastHud);
    }

    [Fact]
    public async Task SeveralImagesSayLinksWhileUploading()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestDroppedAsync([Image(1), Image(2)], 0, 0, null);
        Assert.Equal(HudMessages.DropUploadingSeveral, h.LastHud);
    }

    [Fact]
    public async Task SeveralDroppedImagesCopyAllLinksInDropOrderOnce()
    {
        using var h = await EngineHarness.CreateAsync(new FakeApi([.. new[] { "A", "B", "C" }.Select(x => FakeApi.OkUpload(Samples.Remote($"id{x}AAAAAAAAAAAA")))]));
        await h.Engine.IngestDroppedAsync([Image(1, "1.png"), Image(2, "2.png"), Image(3, "3.png")], 0, 0, null);
        var before = h.Writer.Writes;
        await h.UploadAsync();
        var expected = new[] { "1.png", "2.png", "3.png" }.Select(n => Url(h, n)).OfType<string>().ToList();
        Assert.Equal(3, expected.Distinct().Count());
        Assert.Equal(string.Join("\n", expected), h.Writer.Text);
        Assert.Equal(before + 1, h.Writer.Writes);
        Assert.Equal("✓ 3 links copied", h.LastHud);
    }

    [Fact]
    public async Task BatchCopiesWhileRemoteSyncRuns()
    {
        // The drop batch, the copy and the realtime work share the engine's records: a capture from
        // elsewhere arriving mid-batch neither joins the batch nor stops its links being copied.
        using var h = await EngineHarness.CreateAsync(new FakeApi([.. new[] { "A", "B" }.Select(x => FakeApi.OkUpload(Samples.Remote($"id{x}AAAAAAAAAAAA")))]));
        await h.Engine.IngestDroppedAsync([Image(1, "1.png"), Image(2, "2.png")], 0, 0, null);
        var elsewhere = Samples.Remote("ELSEWHEREAAAAAAA");
        h.Api.ById[elsewhere.PublicId] = elsewhere;
        h.Api.Downloads[elsewhere.PrivateUrl] = FixtureImages.Image("elsewhere");
        await h.Engine.ApplyAsync(new RealtimeEvent(RealtimeEventKind.Created, elsewhere.PublicId));
        await h.UploadAsync();
        await h.Engine.WaitForRemoteWorkAsync();
        var expected = new[] { "1.png", "2.png" }.Select(n => Url(h, n)).OfType<string>().ToList();
        Assert.Equal(2, expected.Distinct().Count());
        Assert.Equal(string.Join("\n", expected), h.Writer.Text);
        Assert.Equal(3, h.Engine.Records.Count);
    }

    [Fact]
    public async Task AlreadyCapturedImageCountsAsUploaded()
    {
        using var h = await EngineHarness.CreateAsync();
        var first = Image(1, "a.png");
        await h.Engine.IngestAsync(first.Data, CaptureSource.Clipboard, null, null);
        await h.UploadAsync();
        await h.Engine.IngestDroppedAsync([first], 0, 0, null);
        Assert.Equal(Samples.Remote().Url, h.Writer.Text);
        Assert.Equal("✓ Link copied", h.LastHud);
        Assert.Single(h.Engine.Records);
    }

    [Fact]
    public async Task UploadAfterSixtySecondsCopiesNothingAndSaysLinksReady()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestDroppedAsync([Image(1)], 0, 0, null);
        h.Writer.UserCopied("copied since");
        h.Advance(61);
        await h.UploadAsync();
        Assert.Equal("copied since", h.Writer.Text);
        Assert.Equal(HudMessages.LinksReady, h.LastHud);
    }

    [Fact]
    public async Task OneFailureStillCopiesTheOthers()
    {
        using var h = await EngineHarness.CreateAsync(new FakeApi(FakeApi.FailUpload(ApiErrorKind.TooLarge), FakeApi.OkUpload(Samples.Remote("goodAAAAAAAAAAAA"))));
        await h.Engine.IngestDroppedAsync([Image(1, "1.png"), Image(2, "2.png")], 0, 0, null);
        await h.UploadAsync();
        var uploaded = Assert.Single(h.Engine.Records, r => r.Status == CaptureStatus.Uploaded);
        Assert.Equal(uploaded.Remote!.Url, h.Writer.Text);
        Assert.Equal("✓ Link copied", h.LastHud);
    }

    [Fact]
    public async Task AllFailingCopiesNothing()
    {
        using var h = await EngineHarness.CreateAsync(new FakeApi(FakeApi.FailUpload(ApiErrorKind.TooLarge)));
        await h.Engine.IngestDroppedAsync([Image(1)], 0, 0, null);
        await h.UploadAsync();
        Assert.Null(h.Writer.Text);
        Assert.Equal(HudMessages.UploadFailed, h.LastHud);
    }

    [Fact]
    public async Task NoImagesSaysOnlyImages()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestDroppedAsync([new DroppedImage("%PDF-1.4"u8.ToArray(), "a.pdf", null)], 2, 0, null);
        Assert.Empty(h.Engine.Records);
        Assert.Equal(HudMessages.OnlyImages, h.LastHud);
    }

    [Fact]
    public async Task FailedDownloadWithNoImagesSaysCouldntDownload()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestDroppedAsync([], 0, 1, null);
        Assert.Equal(HudMessages.DownloadFailed, h.LastHud);
    }

    [Fact]
    public async Task DroppedWhileSignedOutSaysSignInAndNeverCopies()
    {
        using var h = await EngineHarness.CreateAsync();
        h.Engine.SignedIn = false;
        await h.Engine.IngestDroppedAsync([Image(1)], 0, 0, null);
        Assert.Equal(HudMessages.SignInForLink, h.LastHud);
        Assert.Single(h.Engine.Records);
        h.Engine.SignedIn = true;
        await h.UploadAsync();
        Assert.Null(h.Writer.Text);
    }

    [Fact]
    public async Task HeldForVerificationSaysVerifyAndNeverCopies()
    {
        using var h = await EngineHarness.CreateAsync(new FakeApi(FakeApi.FailUpload(ApiErrorKind.EmailNotVerified, 403)));
        await h.Engine.IngestDroppedAsync([Image(1)], 0, 0, null);
        await h.UploadAsync();
        Assert.Equal(HudMessages.VerifyForLink, h.LastHud);
        Assert.Null(h.Writer.Text);
    }

    [Fact]
    public async Task SourceURLBecomesTheContextURL()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestDroppedAsync([Image(1, "cat.png", "https://img.example.com/cat.png")], 0, 0, EngineHarness.Terminal);
        var r = h.Engine.Records[0];
        Assert.Equal("https://img.example.com/cat.png", r.Meta.Url);
        Assert.Equal("Terminal", r.Meta.App);
    }

    [Fact]
    public async Task DroppedRecordsKeepFilenameAndSourceDropped()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestDroppedAsync([Image(1, "diagram.png")], 0, 0, null);
        var r = h.Engine.Records[0];
        Assert.Equal(CaptureSource.Dropped, r.Source);
        Assert.Equal("diagram.png", r.Meta.Filename);
        Assert.Equal(CaptureKind.Clipboard, r.Kind);
    }

    [Fact]
    public void ScreenshotExifMakesKindScreenshot() => Assert.Skip("mac only: Windows has no screenshot marker; screenshots are known by their source");

    [Fact]
    public async Task DropDeadlinePassingWhileUploadingSaysLinksReady()
    {
        using var h = await EngineHarness.CreateAsync();
        await h.Engine.IngestDroppedAsync([Image(1)], 0, 0, null);
        h.Advance(61);
        Assert.Equal(HudMessages.LinksReady, h.LastHud);
        await h.UploadAsync();
        Assert.Null(h.Writer.Text);
    }
}

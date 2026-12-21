using Capture.Core.Api;
using Capture.Core.Realtime;
using Capture.Core.Store;

namespace Capture.Core.Tests;

/// <summary>Captures made elsewhere (another PC or Mac, the web) arriving over the realtime channel (BEHAVIOR.md §13).</summary>
public sealed class RemoteSyncTests : IAsyncLifetime
{
    EngineHarness h = null!;

    public async ValueTask InitializeAsync() => h = await EngineHarness.CreateAsync();
    public ValueTask DisposeAsync() { h.Dispose(); return ValueTask.CompletedTask; }

    /// <summary>A capture as the API returns it, with context, whose private link serves <paramref name="image"/>.</summary>
    RemoteCapture Remote(string id, byte[] image, string app = "Figma", long createdAt = 1_797_000_100)
    {
        var c = Samples.Remote(id) with
        {
            CreatedAt = createdAt,
            Kind = CaptureKind.Screenshot,
            Context = new RemoteContext(app, "Board", null, "Sprint plan", ["diagram"]),
        };
        h.Api.ById[id] = c;
        h.Api.Downloads[c.PrivateUrl] = image;
        return c;
    }

    static byte[] OtherImage(int seed) => FixtureImages.Image($"other{seed}");
    static RealtimeEvent Created(string id) => new(RealtimeEventKind.Created, id);
    IReadOnlyList<CaptureRecord> Records => h.Store.Records;

    async Task ApplyAndWait(RealtimeEvent e)
    {
        await h.Engine.ApplyAsync(e);
        await h.Engine.WaitForRemoteWorkAsync();
    }

    [Fact]
    public async Task CreatedFromAnotherMacAddsRecordWithImageAndThumb()
    {
        var c = Remote("AAAAAAAAAAAAAAAA", OtherImage(7));
        await ApplyAndWait(Created(c.PublicId));
        var r = Assert.Single(Records);
        Assert.Equal(CaptureSource.Remote, r.Source);
        Assert.Equal(CaptureStatus.Uploaded, r.Status);
        Assert.Equal(c.PublicId, r.Remote?.PublicId);
        Assert.Equal("Figma", r.Meta.App);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(c.CreatedAt), r.CreatedAt);
        Assert.True(File.Exists(h.Store.ImagePath(r)));
        Assert.True(File.Exists(h.Store.ThumbPath(r)));
        Assert.Single(h.Engine.Records);
    }

    [Fact]
    public async Task CreatedForKnownPublicIdDoesNothing()
    {
        await h.UploadedRecordAsync(TimeSpan.Zero, Samples.Remote("BBBBBBBBBBBBBBBB"));
        await ApplyAndWait(Created("BBBBBBBBBBBBBBBB"));
        Assert.Single(Records);
        Assert.Empty(h.Api.Downloaded);
    }

    [Fact]
    public async Task OwnUploadEchoBeforeResponseMakesOneRecord()
    {
        // This PC is still uploading these pixels when the server's event arrives.
        var api = new FakeApi(FakeApi.OkUpload(Samples.Remote("CCCCCCCCCCCCCCCC")));
        h.Dispose();
        h = await EngineHarness.CreateAsync(api);
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Clipboard, EngineHarness.Terminal, null);
        Remote("CCCCCCCCCCCCCCCC", EngineHarness.Png);
        await ApplyAndWait(Created("CCCCCCCCCCCCCCCC"));
        await h.UploadAsync();
        var r = Assert.Single(Records);
        Assert.Equal(CaptureSource.Clipboard, r.Source);
        Assert.Equal("CCCCCCCCCCCCCCCC", r.Remote?.PublicId);
    }

    [Fact]
    public async Task UploadSuccessRemovesDuplicateRemoteRecord()
    {
        // The remote copy landed first (different bytes on the wire, same capture on the server).
        var api = new FakeApi(new FakeApi.Upload.Ok(new UploadResult(Samples.Remote("DDDDDDDDDDDDDDDD"), true)));
        h.Dispose();
        h = await EngineHarness.CreateAsync(api);
        var c = Remote("DDDDDDDDDDDDDDDD", OtherImage(9));
        await ApplyAndWait(Created(c.PublicId));
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Clipboard, EngineHarness.Terminal, null);
        await h.UploadAsync();
        var r = Assert.Single(Records);
        Assert.Equal(CaptureSource.Clipboard, r.Source);
    }

    [Fact]
    public async Task UpdatedRefreshesLinksAndShared()
    {
        var r = await h.UploadedRecordAsync(TimeSpan.FromHours(1), Samples.Remote("EEEEEEEEEEEEEEEE"));
        h.Api.ById["EEEEEEEEEEEEEEEE"] = Samples.Remote("EEEEEEEEEEEEEEEE", token: "fresh", shared: true);
        await ApplyAndWait(new RealtimeEvent(RealtimeEventKind.Updated, "EEEEEEEEEEEEEEEE"));
        var updated = h.Store.Find(r.Id)!;
        Assert.True(updated.Remote!.Shared);
        Assert.EndsWith("?t=fresh", updated.Remote.PrivateUrl);
        Assert.Equal(h.Time.GetUtcNow(), updated.RemoteFetchedAt);
    }

    [Fact]
    public async Task DeletedRemovesRecordAndFiles()
    {
        var r = await h.UploadedRecordAsync(TimeSpan.Zero, Samples.Remote("FFFFFFFFFFFFFFFF"));
        var image = h.Store.ImagePath(r);
        Assert.True(File.Exists(image));
        await ApplyAndWait(new RealtimeEvent(RealtimeEventKind.Deleted, "FFFFFFFFFFFFFFFF"));
        Assert.Empty(Records);
        Assert.False(File.Exists(image));
        Assert.Empty(h.Engine.Records);
        Assert.StartsWith(h.Root, image);
    }

    [Fact]
    public async Task DeletedUnknownIsIgnored()
    {
        await h.UploadedRecordAsync(TimeSpan.Zero, Samples.Remote("GGGGGGGGGGGGGGGG"));
        await ApplyAndWait(new RealtimeEvent(RealtimeEventKind.Deleted, "HHHHHHHHHHHHHHHH"));
        Assert.Single(Records);
    }

    [Fact]
    public async Task NotFoundWhileFetchingIsIgnored()
    {
        h.Api.Capture = _ => throw new ApiException(ApiErrorKind.Rejected, 404, "gone");
        await ApplyAndWait(Created("IIIIIIIIIIIIIIII"));
        Assert.Empty(Records);
    }

    [Fact]
    public async Task CatchUpAddsOnlyMissingNewerCaptures()
    {
        var known = await h.UploadedRecordAsync(TimeSpan.Zero, Samples.Remote("JJJJJJJJJJJJJJJJ"));
        var oldest = known.CreatedAt.ToUnixTimeSeconds();
        var newer = Remote("KKKKKKKKKKKKKKKK", OtherImage(11), createdAt: oldest + 60);
        var older = Remote("LLLLLLLLLLLLLLLL", OtherImage(12), createdAt: oldest - 60);
        h.Api.Recent = [newer, Samples.Remote("JJJJJJJJJJJJJJJJ") with { CreatedAt = oldest }, older];
        await h.Engine.CatchUpAsync();
        await h.Engine.WaitForRemoteWorkAsync();
        Assert.Equal(["JJJJJJJJJJJJJJJJ", "KKKKKKKKKKKKKKKK"], Records.Select(r => r.Remote!.PublicId).Order());
    }

    [Fact]
    public async Task CatchUpOnAnEmptyStoreTakesTheNewest()
    {
        h.Api.Recent = [Remote("MMMMMMMMMMMMMMMM", OtherImage(13))];
        await h.Engine.CatchUpAsync();
        await h.Engine.WaitForRemoteWorkAsync();
        Assert.Single(Records);
    }

    [Fact]
    public async Task AtMostTwoDownloadsAtOnce()
    {
        h.Api.DownloadDelay = TimeSpan.FromMilliseconds(40);
        string[] ids = ["NNNNNNNNNNNNNNN1", "NNNNNNNNNNNNNNN2", "NNNNNNNNNNNNNNN3", "NNNNNNNNNNNNNNN4", "NNNNNNNNNNNNNNN5"];
        for (var i = 0; i < ids.Length; i++) Remote(ids[i], OtherImage(20 + i));
        foreach (var id in ids) await h.Engine.ApplyAsync(Created(id));
        await h.Engine.WaitForRemoteWorkAsync();
        Assert.InRange(h.Api.PeakDownloads, 1, 2);
        Assert.Equal(5, Records.Count);
    }

    [Fact]
    public async Task RemoteContextFeedsAIPasteAndSearch()
    {
        var c = Remote("OOOOOOOOOOOOOOOO", OtherImage(30));
        await ApplyAndWait(Created(c.PublicId));
        Assert.Single(h.Engine.Search("sprint"));
        await h.Engine.CopyAiPasteAsync(Records[0].Id);
        Assert.StartsWith("Screenshot (Figma — \"Board\", ", h.Writer.Text);
        Assert.Contains("Text in image: \"Sprint plan\"", h.Writer.Text);
    }

    [Fact]
    public async Task RemoteRecordsSayWhereTheyCameFrom()
    {
        var c = Remote("PPPPPPPPPPPPPPPP", OtherImage(31));
        await ApplyAndWait(Created(c.PublicId));
        Assert.Equal(CaptureSource.Remote, Records[0].Source);
    }

    [Fact]
    public async Task DeleteDuringDownloadDoesNotBringItBack()
    {
        // The download is held open until the delete has landed.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Api.DuringDownload = () => { started.TrySetResult(); return release.Task; };
        var c = Remote("QQQQQQQQQQQQQQQQ", OtherImage(40));
        await h.Engine.ApplyAsync(Created(c.PublicId));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await h.Engine.ApplyAsync(new RealtimeEvent(RealtimeEventKind.Deleted, c.PublicId));
        release.SetResult();
        await h.Engine.WaitForRemoteWorkAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(Records);
    }

    [Fact]
    public async Task CatchUpRemovesCapturesDeletedElsewhereAndRefreshesTheRest()
    {
        // Three uploaded records; the server's newest-20 window covers the two newer ones.
        await h.UploadedRecordAsync(TimeSpan.Zero, Samples.Remote("RRRRRRRRRRRRRRR1"));
        h.Advance(60);
        var kept = await h.UploadedRecordAsync(TimeSpan.Zero, Samples.Remote("RRRRRRRRRRRRRRR2", shared: false));
        h.Advance(60);
        await h.UploadedRecordAsync(TimeSpan.Zero, Samples.Remote("RRRRRRRRRRRRRRR3"));
        var keptNow = Samples.Remote("RRRRRRRRRRRRRRR2", shared: true) with { CreatedAt = kept.CreatedAt.ToUnixTimeSeconds() };
        var older = Samples.Remote("RRRRRRRRRRRRRRR0") with { CreatedAt = kept.CreatedAt.ToUnixTimeSeconds() - 1 };
        h.Api.Recent = [keptNow, .. Enumerable.Repeat(older, 19)];
        await h.Engine.CatchUpAsync();
        await h.Engine.WaitForRemoteWorkAsync();
        var ids = Records.Select(r => r.Remote?.PublicId).ToList();
        Assert.DoesNotContain("RRRRRRRRRRRRRRR3", ids);
        Assert.Contains("RRRRRRRRRRRRRRR1", ids); // older than the window: can't tell, keep
        Assert.True(h.Store.Find(kept.Id)!.Remote!.Shared);
    }

    [Fact]
    public async Task CatchUpWithAShortListRemovesAnythingMissing()
    {
        await h.UploadedRecordAsync(TimeSpan.Zero, Samples.Remote("SSSSSSSSSSSSSSS1"));
        h.Api.Recent = []; // the account has no captures left at all
        await h.Engine.CatchUpAsync();
        await h.Engine.WaitForRemoteWorkAsync();
        Assert.Empty(Records);
    }

    [Fact]
    public async Task CatchUpLeavesUnuploadedCapturesAlone()
    {
        await h.Engine.IngestAsync(EngineHarness.Png, CaptureSource.Clipboard, EngineHarness.Terminal, null);
        h.Api.Recent = [];
        await h.Engine.CatchUpAsync();
        await h.Engine.WaitForRemoteWorkAsync();
        Assert.Single(Records);
    }

    [Fact]
    public async Task FinishedRemoteWorkIsForgotten()
    {
        var c = Remote("TTTTTTTTTTTTTTTT", OtherImage(41));
        await h.Engine.ApplyAsync(Created(c.PublicId));
        // Polled, not awaited: a job left in the list would make WaitForRemoteWorkAsync spin rather than fail.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (h.Engine.PendingRemoteWork > 0 && clock.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(10);
        Assert.Equal(0, h.Engine.PendingRemoteWork);
        Assert.Single(Records);
    }

    [Fact]
    public async Task CreatedWaitsForTheEchoSettle()
    {
        // Without a settle, an own upload whose response is late would be downloaded as a copy.
        var settled = new List<TimeSpan>();
        var engine = h.NewEngine(settle: d => { settled.Add(d); return Task.CompletedTask; });
        Remote("UUUUUUUUUUUUUUUU", OtherImage(42));
        await engine.ApplyAsync(Created("UUUUUUUUUUUUUUUU"));
        await engine.WaitForRemoteWorkAsync();
        Assert.Equal([CaptureEngine.EchoSettle], settled);
        Assert.Equal(TimeSpan.FromSeconds(3), CaptureEngine.EchoSettle);
    }

    [Fact]
    public async Task CatchUpKeepsAnUploadThatFinishedMeanwhile()
    {
        // The list was asked for before this PC's own upload finished, so it can't know about it.
        h.Api.Recent = [];
        CaptureRecord? fresh = null;
        h.Api.DuringRecent = async () => fresh = await h.UploadedRecordAsync(TimeSpan.Zero, Samples.Remote("VVVVVVVVVVVVVVVV"));
        await h.Engine.CatchUpAsync();
        await h.Engine.WaitForRemoteWorkAsync();
        Assert.NotNull(h.Store.Find(fresh!.Id));
    }

    [Fact]
    public async Task CatchUpWithABadDateDoesNotThrow()
    {
        h.Api.Recent = [Samples.Remote("WWWWWWWWWWWWWWWW") with { CreatedAt = long.MaxValue }];
        await h.Engine.CatchUpAsync();
        await h.Engine.WaitForRemoteWorkAsync();
    }

    [Fact]
    public async Task DeleteJustAfterTheChecksStillRemoves()
    {
        // capture.deleted lands while the record is being written: it must not come back.
        var c = Remote("DeletedMidSave01", OtherImage(43));
        h.Engine.BeforeRemoteSave = () => h.Engine.ApplyAsync(new RealtimeEvent(RealtimeEventKind.Deleted, c.PublicId));
        await ApplyAndWait(Created(c.PublicId));
        Assert.Empty(Records);
    }
}

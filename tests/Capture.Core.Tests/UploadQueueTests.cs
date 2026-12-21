using System.Diagnostics;
using Capture.Core.Api;
using Capture.Core.Store;
using Microsoft.Extensions.Time.Testing;

namespace Capture.Core.Tests;

public sealed class UploadQueueTests : IDisposable
{
    readonly string root = Fixtures.TempDir();
    public void Dispose() => Directory.Delete(root, recursive: true);

    static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(5_000);

    /// <summary>A store with <paramref name="count"/> queued records, oldest first in the returned list.</summary>
    async Task<(LocalStore, List<CaptureRecord>)> StoreWithQueued(int count)
    {
        var store = await LocalStore.OpenAsync(root);
        var records = new List<CaptureRecord>();
        for (var i = 0; i < count; i++)
        {
            var r = Fixtures.Record(createdAt: DateTimeOffset.FromUnixTimeSeconds(100 + i));
            await store.AddAsync(r, System.Text.Encoding.UTF8.GetBytes($"img{i}"), []);
            records.Add(r);
        }
        return (store, records);
    }

    /// <summary>A queue whose waits return at once and are recorded.</summary>
    static UploadQueue Queue(LocalStore store, ICaptureApi api, List<TimeSpan>? sleeps = null) =>
        new(store, api, new FakeTimeProvider(Now), (d, _) => { lock (sleeps ?? []) sleeps?.Add(d); return Task.CompletedTask; });

    static Task NoChange(CaptureRecord _) => Task.CompletedTask;

    [Fact]
    public async Task UploadsInOrder()
    {
        var (store, records) = await StoreWithQueued(3);
        var api = new FakeApi();
        await Queue(store, api).DrainAsync(NoChange);
        Assert.Equal(records.Select(r => r.ImageFile), api.UploadedFilenames);
        Assert.All(store.Records, r => Assert.Equal(CaptureStatus.Uploaded, r.Status));
        Assert.Equal(Samples.Remote(), store.Records[0].Remote);
        Assert.Equal(Now, store.Records[0].RemoteFetchedAt);
    }

    [Fact]
    public async Task BacksOffThenSucceeds()
    {
        var (store, _) = await StoreWithQueued(1);
        var api = new FakeApi(FakeApi.FailUpload(ApiErrorKind.Network), FakeApi.FailUpload(ApiErrorKind.Server, 502), FakeApi.OkUpload());
        var sleeps = new List<TimeSpan>();
        await Queue(store, api, sleeps).DrainAsync(NoChange);
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], sleeps);
        Assert.Equal(CaptureStatus.Uploaded, store.Records[0].Status);
    }

    [Fact]
    public void BackoffCapsAtFiveMinutesAndHonoursRetryAfter()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), UploadQueue.Backoff(1, null));
        Assert.Equal(TimeSpan.FromSeconds(300), UploadQueue.Backoff(10, null));
        Assert.Equal(TimeSpan.FromSeconds(30), UploadQueue.Backoff(1, 30));
        Assert.Equal(TimeSpan.FromSeconds(300), UploadQueue.Backoff(1, 9_999));
        Assert.Equal(TimeSpan.FromSeconds(1), UploadQueue.Backoff(1, 0));
        Assert.Equal(TimeSpan.FromSeconds(300), UploadQueue.Backoff(100, null));
    }

    [Fact]
    public async Task EmailNotVerifiedHolds()
    {
        var (store, _) = await StoreWithQueued(2);
        var api = new FakeApi(FakeApi.FailUpload(ApiErrorKind.EmailNotVerified, 403));
        await Queue(store, api).DrainAsync(NoChange);
        Assert.Equal(1, api.UploadCount);
        var statuses = store.Records.Select(r => r.Status).ToList();
        Assert.Contains(new CaptureStatus.Held("Verify your email to upload"), statuses);
        Assert.Contains(CaptureStatus.Queued, statuses);
    }

    [Fact]
    public async Task HeldGoesBackToQueuedOnWake()
    {
        var (store, _) = await StoreWithQueued(1);
        var api = new FakeApi(FakeApi.FailUpload(ApiErrorKind.EmailNotVerified, 403), FakeApi.OkUpload());
        var q = Queue(store, api);
        await q.DrainAsync(NoChange);
        await q.RequeueHeldAsync();
        await q.DrainAsync(NoChange);
        Assert.Equal(CaptureStatus.Uploaded, store.Records[0].Status);
    }

    [Fact]
    public async Task UnauthorizedStopsAndKeepsQueued()
    {
        var (store, _) = await StoreWithQueued(2);
        var api = new FakeApi(FakeApi.FailUpload(ApiErrorKind.Unauthorized, 401));
        var q = Queue(store, api);
        await q.DrainAsync(NoChange);
        Assert.Equal(1, api.UploadCount);
        Assert.True(q.SignedOut);
        Assert.All(store.Records, r => Assert.Equal(CaptureStatus.Queued, r.Status));
        await q.DrainAsync(NoChange);
        Assert.Equal(1, api.UploadCount);
        q.ResumeAfterSignIn();
        Assert.False(q.SignedOut);
    }

    [Fact]
    public async Task TooLargeFailsWithoutRetry()
    {
        var (store, _) = await StoreWithQueued(1);
        var api = new FakeApi(FakeApi.FailUpload(ApiErrorKind.TooLarge, 413));
        await Queue(store, api).DrainAsync(NoChange);
        Assert.Equal(1, api.UploadCount);
        Assert.Equal(new CaptureStatus.Failed("Too large to upload (25 MB limit)."), store.Records[0].Status);
    }

    [Fact]
    public async Task RetryRequeuesFailed()
    {
        var (store, records) = await StoreWithQueued(1);
        var api = new FakeApi(FakeApi.FailUpload(ApiErrorKind.UnsupportedType, 415), FakeApi.OkUpload());
        var q = Queue(store, api);
        await q.DrainAsync(NoChange);
        Assert.Equal(new CaptureStatus.Failed("This kind of image can't be uploaded."), store.Records[0].Status);
        await q.RetryAsync(records[0].Id);
        await q.DrainAsync(NoChange);
        Assert.Equal(CaptureStatus.Uploaded, store.Records[0].Status);
    }

    [Fact]
    public async Task ReportsEachChange()
    {
        var (store, _) = await StoreWithQueued(1);
        var seen = new List<CaptureStatus>();
        await Queue(store, new FakeApi()).DrainAsync(r => { seen.Add(r.Status); return Task.CompletedTask; });
        Assert.Equal([CaptureStatus.Uploading, CaptureStatus.Uploaded], seen);
    }

    [Fact]
    public async Task KickCutsBackoffShort()
    {
        var store = await LocalStore.OpenAsync(root);
        await store.AddAsync(Fixtures.Record(), "x"u8.ToArray(), []);
        var api = new FakeApi(FakeApi.FailUpload(ApiErrorKind.Network), FakeApi.OkUpload());
        // A wait that only a kick can end; it says when it has started, so the kick lands inside it.
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var q = new UploadQueue(store, api, new FakeTimeProvider(), (d, ct) => { waiting.TrySetResult(); return Task.Delay(Timeout.Infinite, ct); });
        var drained = q.DrainAsync(NoChange);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10));
        q.Kick();
        await drained.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(CaptureStatus.Uploaded, store.Records[0].Status);
    }

    [Fact]
    public async Task KickDuringAnUploadCutsTheBackoffThatFollows()
    {
        var store = await LocalStore.OpenAsync(root);
        await store.AddAsync(Fixtures.Record(), "x"u8.ToArray(), []);
        var api = new FakeApi(FakeApi.FailUpload(ApiErrorKind.Network), FakeApi.OkUpload());
        UploadQueue? q = null;
        var kicked = false;
        // A new capture arrives while the first attempt is still in flight, before any backoff starts.
        api.DuringUpload = () => { if (!kicked) { kicked = true; q!.Kick(); } return Task.CompletedTask; };
        q = new UploadQueue(store, api, new FakeTimeProvider(), (d, ct) => Task.Delay(Timeout.Infinite, ct));
        await q.DrainAsync(NoChange).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(CaptureStatus.Uploaded, store.Records[0].Status);
    }

    [Fact]
    public async Task UnexpectedErrorStopsThePassNotTheQueue()
    {
        var (store, _) = await StoreWithQueued(1);
        var q = Queue(store, new FakeApi());
        // Whatever goes wrong in a pass, DrainAsync returns, so the loop around it lives on.
        await q.DrainAsync(_ => throw new InvalidOperationException("listener broke"));
        await q.DrainAsync(NoChange);
        Assert.Equal(CaptureStatus.Uploaded, store.Records[0].Status);
    }

    [Fact]
    public async Task PersistentServerErrorFailsAndQueueMovesOn()
    {
        var store = await LocalStore.OpenAsync(root);
        var stuck = Fixtures.Record(createdAt: DateTimeOffset.FromUnixTimeSeconds(1));
        var next = Fixtures.Record(createdAt: DateTimeOffset.FromUnixTimeSeconds(2));
        await store.AddAsync(stuck, "a"u8.ToArray(), []);
        await store.AddAsync(next, "b"u8.ToArray(), []);
        var failures = Enumerable.Repeat(FakeApi.FailUpload(ApiErrorKind.Server, 500), UploadQueue.ServerErrorCap);
        var api = new FakeApi([.. failures, FakeApi.OkUpload()]);
        await Queue(store, api).DrainAsync(NoChange);
        Assert.Equal(new CaptureStatus.Failed("The server kept failing on this one."), store.Find(stuck.Id)?.Status);
        Assert.Equal(CaptureStatus.Uploaded, store.Find(next.Id)?.Status);
    }

    [Fact]
    public async Task NetworkErrorsDontCountTowardTheCap()
    {
        var store = await LocalStore.OpenAsync(root);
        await store.AddAsync(Fixtures.Record(), "a"u8.ToArray(), []);
        var offline = Enumerable.Repeat(FakeApi.FailUpload(ApiErrorKind.Network), UploadQueue.ServerErrorCap + 5);
        var api = new FakeApi([.. offline, FakeApi.OkUpload()]);
        await Queue(store, api).DrainAsync(NoChange);
        Assert.Equal(CaptureStatus.Uploaded, store.Records[0].Status);
    }

    [Fact]
    public async Task RequeueHeldPutsHeldBack()
    {
        var store = await LocalStore.OpenAsync(root);
        await store.AddAsync(Fixtures.Record(status: new CaptureStatus.Held("x")), [], []);
        await Queue(store, new FakeApi()).RequeueHeldAsync();
        Assert.Equal(CaptureStatus.Queued, store.Records[0].Status);
    }

    [Fact]
    public async Task StoreWriteFailureDoesNotStopTheQueue()
    {
        var (store, _) = await StoreWithQueued(1);
        var records = Path.Combine(root, "records.json");
        File.SetAttributes(records, FileAttributes.ReadOnly);   // as when antivirus holds it
        try { await Queue(store, new FakeApi()).DrainAsync(NoChange); }
        finally { File.SetAttributes(records, FileAttributes.Normal); }
        await Queue(store, new FakeApi()).DrainAsync(NoChange);
        Assert.Equal(CaptureStatus.Uploaded, store.Records[0].Status);
    }

    [Fact]
    public async Task MissingImageFileFails()
    {
        var store = await LocalStore.OpenAsync(root);
        var r = Fixtures.Record();
        await store.AddAsync(r, [], []);
        File.Delete(store.ImagePath(r));
        await Queue(store, new FakeApi()).DrainAsync(NoChange);
        Assert.Equal(new CaptureStatus.Failed("The image file is missing."), store.Records[0].Status);
    }

    [Fact]
    public async Task RejectedShowsTheServersMessage()
    {
        var (store, _) = await StoreWithQueued(1);
        await Queue(store, new FakeApi(FakeApi.FailUpload(ApiErrorKind.Rejected, 400, "Attach the image as the \"file\" field."))).DrainAsync(NoChange);
        Assert.Equal(new CaptureStatus.Failed("Attach the image as the \"file\" field."), store.Records[0].Status);
    }

    [Fact]
    public async Task RunDrainsAtStartAndOnKick()
    {
        var store = await LocalStore.OpenAsync(root);
        await store.AddAsync(Fixtures.Record(), "a"u8.ToArray(), []);
        var q = new UploadQueue(store, new FakeApi(), new FakeTimeProvider());
        using var cts = new CancellationTokenSource();
        var uploaded = new TaskCompletionSource();
        var run = q.RunAsync(r => { if (r.Status == CaptureStatus.Uploaded) uploaded.TrySetResult(); return Task.CompletedTask; }, cts.Token);
        await uploaded.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var later = Fixtures.Record();
        await store.AddAsync(later, "b"u8.ToArray(), []);
        q.Kick();
        await WaitUntil(() => store.Find(later.Id)?.Status == CaptureStatus.Uploaded);
        await cts.CancelAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    static async Task WaitUntil(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(10)) Assert.Fail("timed out waiting");
            await Task.Delay(10);
        }
    }
}

using Capture.Core.Api;

namespace Capture.Core.Tests;

/// <summary>A scripted <see cref="ICaptureApi"/>. Each upload takes the next scripted result (the last one repeats).</summary>
public sealed class FakeApi : ICaptureApi
{
    public abstract record Upload
    {
        public sealed record Ok(UploadResult Result) : Upload;
        public sealed record Fail(ApiException Error) : Upload;
    }

    public static Upload OkUpload(RemoteCapture? capture = null) => new Upload.Ok(new UploadResult(capture ?? Samples.Remote(), false));
    public static Upload FailUpload(ApiErrorKind kind, int? status = null, string? message = null) =>
        new Upload.Fail(new ApiException(kind, status, message));

    readonly Queue<Upload> uploads;
    readonly List<string> uploadedFilenames = [];
    readonly List<CaptureMeta> uploadedMetas = [];
    readonly List<string> fetched = [];
    readonly List<(string, bool)> shared = [];
    readonly Lock gate = new();

    public FakeApi(params Upload[] uploads)
    {
        this.uploads = new(uploads.Length > 0 ? uploads : [OkUpload()]);
        Capture = id => ById.TryGetValue(id, out var c) ? c : Samples.Remote(id);
    }

    /// <summary>What <see cref="GetCaptureAsync"/> and <see cref="SetSharedAsync"/> start from, or throw.</summary>
    public Func<string, RemoteCapture> Capture { get; set; }
    /// <summary>Captures by publicId that the default <see cref="Capture"/> serves.</summary>
    public Dictionary<string, RemoteCapture> ById { get; } = [];
    public Func<Account> Me { get; set; } = () => new Account("test@example.com", true);
    public Func<SignInResult> SignIn { get; set; } = () => new SignInResult("token", true);
    /// <summary>Called inside each upload before it answers (tests use it to hold an upload open).</summary>
    public Func<Task>? DuringUpload { get; set; }

    public IReadOnlyList<string> UploadedFilenames { get { lock (gate) return [.. uploadedFilenames]; } }
    public IReadOnlyList<CaptureMeta> UploadedMetas { get { lock (gate) return [.. uploadedMetas]; } }
    public IReadOnlyList<string> Fetched { get { lock (gate) return [.. fetched]; } }
    public IReadOnlyList<(string Id, bool Shared)> Shared { get { lock (gate) return [.. shared]; } }
    public int UploadCount => UploadedFilenames.Count;

    public Task<SignInResult> SignInAsync(string email, string password, string deviceName, CancellationToken ct = default) =>
        Task.FromResult(SignIn());

    public async Task<UploadResult> UploadAsync(byte[] file, string mime, string filename, CaptureMeta meta, CancellationToken ct = default)
    {
        Upload next;
        lock (gate)
        {
            uploadedFilenames.Add(filename);
            uploadedMetas.Add(meta);
            next = uploads.Count > 1 ? uploads.Dequeue() : uploads.Peek();
        }
        if (DuringUpload is { } during) await during();
        return next switch
        {
            Upload.Ok ok => ok.Result,
            Upload.Fail fail => throw fail.Error,
            _ => throw new InvalidOperationException(),
        };
    }

    public Task<RemoteCapture> GetCaptureAsync(string publicId, CancellationToken ct = default)
    {
        lock (gate) fetched.Add(publicId);
        return Task.FromResult(Capture(publicId));
    }

    public Task<RemoteCapture> SetSharedAsync(string publicId, bool isShared, CancellationToken ct = default)
    {
        lock (gate) shared.Add((publicId, isShared));
        var c = Capture(publicId);
        return Task.FromResult(c with { Shared = isShared, Url = isShared ? c.ShareUrl : c.PrivateUrl });
    }

    public Task<Account> MeAsync(CancellationToken ct = default) => Task.FromResult(Me());

    // --- Realtime ---

    /// <summary>The realtime token; signed out (401) unless a test sets it.</summary>
    public Func<Capture.Core.Realtime.RealtimeToken> Token { get; set; } = () => throw new ApiException(ApiErrorKind.Unauthorized, 401);
    /// <summary>What <see cref="RecentCapturesAsync"/> returns.</summary>
    public List<RemoteCapture> Recent { get; set; } = [];
    /// <summary>Image bytes by private link; a missing link is a 404.</summary>
    public Dictionary<string, byte[]> Downloads { get; } = [];
    public TimeSpan DownloadDelay { get; set; }
    /// <summary>Awaited inside each download, before it answers: a test holds a download open with it.</summary>
    public Func<Task>? DuringDownload { get; set; }
    int activeDownloads, peakDownloads;
    readonly List<string> downloaded = [];
    public int PeakDownloads => Volatile.Read(ref peakDownloads);
    public IReadOnlyList<string> Downloaded { get { lock (gate) return [.. downloaded]; } }

    public Task<Capture.Core.Realtime.RealtimeToken> RealtimeTokenAsync(CancellationToken ct = default) => Task.FromResult(Token());

    /// <summary>Runs while the list request is "in flight" (tests use it to finish an upload meanwhile).</summary>
    public Func<Task>? DuringRecent { get; set; }

    public async Task<IReadOnlyList<RemoteCapture>> RecentCapturesAsync(int limit, CancellationToken ct = default)
    {
        if (DuringRecent is { } during) await during();
        lock (gate) return [.. Recent.Take(limit)];
    }

    public async Task<byte[]> DownloadAsync(string url, CancellationToken ct = default)
    {
        var now = Interlocked.Increment(ref activeDownloads);
        int peak;
        while ((peak = Volatile.Read(ref peakDownloads)) < now && Interlocked.CompareExchange(ref peakDownloads, now, peak) != peak) { }
        try
        {
            if (DownloadDelay > TimeSpan.Zero) await Task.Delay(DownloadDelay, ct);
            if (DuringDownload is { } during) await during();
            lock (gate)
            {
                downloaded.Add(url);
                return Downloads.TryGetValue(url, out var bytes) ? bytes : throw new ApiException(ApiErrorKind.Rejected, 404);
            }
        }
        finally { Interlocked.Decrement(ref activeDownloads); }
    }
}

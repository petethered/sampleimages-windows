using System.Net;
using System.Text;
using System.Text.Json;
using Capture.Core.Api;

namespace Capture.Core.Tests;

/// <summary>One canned HTTP answer, or a transport failure.</summary>
public abstract record StubReply
{
    public sealed record Http(int Status, string Body, Dictionary<string, string>? Headers = null) : StubReply;
    public sealed record Failure(Exception Error) : StubReply;
}

/// <summary>A request as the stub saw it, with its body read.</summary>
public sealed record RecordedRequest(string Method, string Path, string Query, Dictionary<string, string> Headers, byte[] Body)
{
    public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;
    public JsonElement Json => JsonDocument.Parse(Body).RootElement;
    public string BodyText => Encoding.UTF8.GetString(Body);
}

/// <summary>Answers requests with scripted replies in order (the last one repeats).</summary>
public sealed class StubHandler(params StubReply[] replies) : HttpMessageHandler
{
    readonly Queue<StubReply> queue = new(replies);
    readonly List<RecordedRequest> requests = [];

    public IReadOnlyList<RecordedRequest> Requests { get { lock (requests) return [.. requests]; } }
    public RecordedRequest? Last => Requests.LastOrDefault();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in request.Headers) headers[h.Key] = string.Join(",", h.Value);
        // User-Agent's parts go on the wire separated by spaces, not commas.
        if (request.Headers.UserAgent.Count > 0) headers["User-Agent"] = request.Headers.UserAgent.ToString();
        if (request.Content is not null)
            foreach (var h in request.Content.Headers) headers[h.Key] = string.Join(",", h.Value);
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(ct);
        lock (requests)
            requests.Add(new(request.Method.Method, request.RequestUri!.AbsolutePath, request.RequestUri.Query, headers, body));

        StubReply reply;
        lock (queue) reply = queue.Count > 1 ? queue.Dequeue() : queue.Peek();
        switch (reply)
        {
            case StubReply.Failure f: throw f.Error;
            case StubReply.Http h:
                var response = new HttpResponseMessage((HttpStatusCode)h.Status) { Content = new StringContent(h.Body, Encoding.UTF8, "application/json") };
                foreach (var (k, v) in h.Headers ?? [])
                    if (!response.Headers.TryAddWithoutValidation(k, v)) response.Content.Headers.TryAddWithoutValidation(k, v);
                return response;
            default: throw new InvalidOperationException();
        }
    }
}

public static class Json
{
    public static string Envelope(string data, int code = 200) =>
        $$"""{"meta":{"code":{{code}},"timestamp":1797273334},"data":{{data}}}""";

    public static string ErrorEnvelope(string type, string message = "message", int code = 400) =>
        $$"""{"meta":{"code":{{code}},"timestamp":1797273334,"errorType":"{{type}}","errorMessage":"{{message}}"},"data":null,"error":"{{message}}"}""";

    public const string Capture = """
        {"publicId":"7fKq2ZxN9mWb4RtY","kind":"screenshot","createdAt":1797273334,"uploadedAt":1797273335,
         "width":800,"height":600,"sizeBytes":1234,"mime":"image/png","shared":false,
         "url":"https://capture.sampleimages.com/i/7fKq2ZxN9mWb4RtY.png?t=abc",
         "shareUrl":"https://capture.sampleimages.com/i/7fKq2ZxN9mWb4RtY.png",
         "privateUrl":"https://capture.sampleimages.com/i/7fKq2ZxN9mWb4RtY.png?t=abc",
         "thumbUrl":"https://capture.sampleimages.com/i/7fKq2ZxN9mWb4RtY.thumb.webp?t=abc",
         "originalUrl":"https://capture.sampleimages.com/i/7fKq2ZxN9mWb4RtY.png?t=abc",
         "context":{"app":"Terminal","window":null,"url":null,"ocr":"","tags":[],"userTags":[],"notes":"","filename":null}}
        """;
}

public static class Samples
{
    public static RemoteCapture Remote(string id = "7fKq2ZxN9mWb4RtY", string token = "abc", bool shared = false)
    {
        var share = $"https://capture.sampleimages.com/i/{id}.png";
        var priv = $"{share}?t={token}";
        return new RemoteCapture(id, shared ? share : priv, share, priv, shared, 1_797_273_334);
    }
}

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
            lock (gate)
            {
                downloaded.Add(url);
                return Downloads.TryGetValue(url, out var bytes) ? bytes : throw new ApiException(ApiErrorKind.Rejected, 404);
            }
        }
        finally { Interlocked.Decrement(ref activeDownloads); }
    }
}

/// <summary>
/// Decodes fixture "images": UTF-8 text <c>"&lt;hash&gt;|&lt;w&gt;x&lt;h&gt;[|variant]"</c>. The same hash with a
/// different variant is the same pixels in different bytes. Anything else isn't an image.
/// </summary>
public sealed class FakeNormalizer : Capture.Core.Image.IImageNormalizer
{
    public Capture.Core.Image.NormalizedImage? Normalize(byte[] data)
    {
        var parts = System.Text.Encoding.UTF8.GetString(data).Split('|');
        if (parts.Length < 2 || parts[1].Split('x') is not [var w, var h]) return null;
        var jpeg = parts.Length > 2 && parts[2] == "jpeg";
        return new(data, jpeg ? "image/jpeg" : "image/png", jpeg ? "jpg" : "png", int.Parse(w), int.Parse(h), parts[0], false);
    }

    public byte[] Thumbnail(byte[] normalized) => "thumb"u8.ToArray();
    public byte[] ToPng(byte[] data) => [.. "PNG:"u8.ToArray(), .. data];
}

public sealed class FakeAnalyzer : Capture.Core.Image.IImageAnalyzer
{
    public Task<Capture.Core.Image.ImageAnalysis> AnalyzeAsync(byte[] image, CancellationToken ct) =>
        Task.FromResult(new Capture.Core.Image.ImageAnalysis("Error 502", ["terminal"]));
}

public sealed class FakeWriter : Capture.Core.Clipboard.IClipboardWriter
{
    public string? Text { get; private set; }
    public byte[]? Png { get; private set; }
    /// <summary>Another app holds the clipboard: writes fail.</summary>
    public bool Fail { get; set; }
    /// <summary>Successful clipboard writes so far.</summary>
    public int Writes { get; private set; }
    public bool WriteText(string text) { if (Fail) return false; Text = text; Png = null; Writes++; return true; }
    public bool WritePng(byte[] png) { if (Fail) return false; Png = png; Text = null; return true; }
    /// <summary>Something the user copied in another app.</summary>
    public void UserCopied(string text) => Text = text;
}

public sealed class FakeContext : Capture.Core.Inputs.IContextReader
{
    public Capture.Core.Inputs.FrontApp? Frontmost() => null;
    public Task<Capture.Core.Inputs.CaptureContext> ReadAsync(Capture.Core.Inputs.FrontApp? app, CancellationToken ct) =>
        Task.FromResult(app is null
            ? new Capture.Core.Inputs.CaptureContext(null, null, null)
            : new Capture.Core.Inputs.CaptureContext(app.DisplayName ?? app.ProcessName, "ssh user@host", null));
}

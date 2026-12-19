using System.Net.Http;
using System.Text.Json;
using Capture.Core.Api;

namespace Capture.Core.Tests;

public class APIClientTests
{
    static readonly Uri Base = new("https://api.example.test");

    static ApiClient Client(StubHandler stub, string? token = "t") => new(stub, Base, () => token);

    static CaptureMeta Meta() =>
        new(CaptureKind.Screenshot, 1_797_273_334, "Terminal", "ssh user@host", null, "Error 502", ["terminal"], null);

    const string SignedIn = """{"token":"dev-token","user":{"email":"a@b.c","emailVerified":true,"shareByDefault":false}}""";

    [Fact]
    public async Task SignInSendsJSON()
    {
        var stub = new StubHandler(new StubReply.Http(201, Json.Envelope(SignedIn, 201)));
        var result = await Client(stub, token: null).SignInAsync("a@b.c", "pw", "Windows · PC");
        Assert.Equal("dev-token", result.Token);
        Assert.True(result.EmailVerified);
        var req = stub.Last!;
        Assert.Equal("POST", req.Method);
        Assert.Equal("/api/device", req.Path);
        Assert.StartsWith("application/json", req.Header("Content-Type"));
        Assert.Equal("application/json", req.Header("Accept"));
        Assert.Null(req.Header("Authorization"));
        Assert.Equal(["email", "name", "password", "platform"], req.Json.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("windows", req.Json.GetProperty("platform").GetString());
        Assert.Equal("Windows · PC", req.Json.GetProperty("name").GetString());
    }

    [Fact]
    public async Task SignInSendsWindowsDeviceNameWhenBlank()
    {
        var stub = new StubHandler(new StubReply.Http(201, Json.Envelope(SignedIn, 201)));
        await Client(stub, token: null).SignInAsync("a@b.c", "pw", "   ");
        Assert.Equal($"Windows · {Environment.MachineName}", stub.Last!.Json.GetProperty("name").GetString());
    }

    [Fact]
    public async Task SignInMaps401ToInvalidLogin()
    {
        var stub = new StubHandler(new StubReply.Http(401, Json.ErrorEnvelope("invalidLogin", code: 401)));
        var e = await Assert.ThrowsAsync<ApiException>(() => Client(stub, null).SignInAsync("a@b.c", "x", "PC"));
        Assert.Equal(ApiErrorKind.InvalidLogin, e.Kind);
    }

    [Fact]
    public async Task SignInMaps429ToRateLimited()
    {
        var stub = new StubHandler(new StubReply.Http(429, Json.ErrorEnvelope("rateLimited", code: 429)));
        var e = await Assert.ThrowsAsync<ApiException>(() => Client(stub, null).SignInAsync("a@b.c", "x", "PC"));
        Assert.Equal(ApiErrorKind.RateLimited, e.Kind);
        Assert.Null(e.RetryAfter);
    }

    [Fact]
    public async Task UploadSendsBearerAndMultipart()
    {
        var stub = new StubHandler(new StubReply.Http(201, Json.Envelope(Json.Capture, 201)));
        await Client(stub).UploadAsync([0x89, 0x50, 0x4E, 0x47], "image/png", "x.png", Meta());
        var req = stub.Last!;
        Assert.Equal("POST", req.Method);
        Assert.Equal("/api/capture", req.Path);
        Assert.Equal("Bearer t", req.Header("Authorization"));
        Assert.StartsWith("multipart/form-data; boundary=", req.Header("Content-Type"));
        var body = req.BodyText;
        Assert.Contains("Content-Disposition: form-data; name=\"file\"; filename=\"x.png\"", body);
        Assert.Contains("Content-Type: image/png", body);
        Assert.Contains("Content-Disposition: form-data; name=\"meta\"", body);
        var metaJson = body.Split("name=\"meta\"\r\n\r\n")[1].Split("\r\n--")[0];
        Assert.Equal(Meta(), JsonSerializer.Deserialize(metaJson, ApiJson.Default.CaptureMeta));
        Assert.DoesNotContain("\"url\"", metaJson);      // nulls are left out, as on the Mac
        Assert.Contains("\"kind\":\"screenshot\"", metaJson);
    }

    [Fact]
    public async Task Upload201()
    {
        var stub = new StubHandler(new StubReply.Http(201, Json.Envelope(Json.Capture, 201)));
        var result = await Client(stub).UploadAsync([1], "image/png", "x.png", Meta());
        Assert.False(result.Existing);
        Assert.Equal("7fKq2ZxN9mWb4RtY", result.Capture.PublicId);
        Assert.EndsWith("?t=abc", result.Capture.Url);
        Assert.Equal("https://capture.sampleimages.com/i/7fKq2ZxN9mWb4RtY.png", result.Capture.ShareUrl);
        Assert.False(result.Capture.Shared);
        Assert.Equal(CaptureKind.Screenshot, result.Capture.Kind);
        Assert.Equal("Terminal", result.Capture.Context?.App);
    }

    [Fact]
    public async Task Upload200Existing()
    {
        var existing = Json.Capture.Replace("\"shared\":false", "\"shared\":false,\"existing\":true");
        var stub = new StubHandler(new StubReply.Http(200, Json.Envelope(existing)));
        Assert.True((await Client(stub).UploadAsync([1], "image/png", "x.png", Meta())).Existing);
    }

    public static TheoryData<StubReply, ApiErrorKind, int?, string?, int?> ErrorCases => new()
    {
        { new StubReply.Http(401, Json.ErrorEnvelope("unauthorized", code: 401)), ApiErrorKind.Unauthorized, 401, null, null },
        { new StubReply.Http(403, Json.ErrorEnvelope("emailNotVerified", code: 403)), ApiErrorKind.EmailNotVerified, 403, null, null },
        { new StubReply.Http(413, Json.ErrorEnvelope("tooLarge", code: 413)), ApiErrorKind.TooLarge, 413, null, null },
        { new StubReply.Http(415, Json.ErrorEnvelope("unsupportedType", code: 415)), ApiErrorKind.UnsupportedType, 415, null, null },
        { new StubReply.Http(400, Json.ErrorEnvelope("invalidField", "shared must be true or false.", 400)), ApiErrorKind.InvalidField, 400, "shared must be true or false.", null },
        { new StubReply.Http(413, Json.ErrorEnvelope("invalidField", "meta is too large.", 413)), ApiErrorKind.InvalidField, 413, "meta is too large.", null },
        { new StubReply.Http(429, Json.ErrorEnvelope("rateLimited", code: 429), new() { ["Retry-After"] = "30" }), ApiErrorKind.RateLimited, 429, null, 30 },
        { new StubReply.Http(502, "<html>Bad Gateway</html>"), ApiErrorKind.Server, 502, null, null },
        { new StubReply.Http(500, Json.ErrorEnvelope("serverError", code: 500)), ApiErrorKind.Server, 500, null, null },
        { new StubReply.Http(404, Json.ErrorEnvelope("notFound", "No such capture.", 404)), ApiErrorKind.Rejected, 404, "No such capture.", null },
        { new StubReply.Http(409, "not json"), ApiErrorKind.Rejected, 409, "Conflict", null },
        { new StubReply.Failure(new HttpRequestException(HttpRequestError.ConnectionError, "offline")), ApiErrorKind.Network, null, null, null },
    };

    [Theory]
    [MemberData(nameof(ErrorCases))]
    public async Task UploadErrorMapping(StubReply reply, ApiErrorKind kind, int? status, string? message, int? retryAfter)
    {
        var e = await Assert.ThrowsAsync<ApiException>(() => Client(new StubHandler(reply)).UploadAsync([1], "image/png", "x.png", Meta()));
        Assert.Equal(kind, e.Kind);
        Assert.Equal(status, e.Status);
        if (message is not null) Assert.Equal(message, e.ServerMessage);
        Assert.Equal(retryAfter, e.RetryAfter);
    }

    [Fact]
    public void Permanence()
    {
        Assert.True(new ApiException(ApiErrorKind.TooLarge).IsPermanent);
        Assert.True(new ApiException(ApiErrorKind.UnsupportedType).IsPermanent);
        Assert.True(new ApiException(ApiErrorKind.InvalidField, 400, "x").IsPermanent);
        Assert.True(new ApiException(ApiErrorKind.Rejected, 404, "x").IsPermanent);
        Assert.False(new ApiException(ApiErrorKind.Server, 502).IsPermanent);
        Assert.False(new ApiException(ApiErrorKind.Network).IsPermanent);
        Assert.False(new ApiException(ApiErrorKind.EmailNotVerified).IsPermanent);
        Assert.True(new ApiException(ApiErrorKind.Server, 502).IsTransient);
        Assert.True(new ApiException(ApiErrorKind.RateLimited).IsTransient);
        Assert.True(new ApiException(ApiErrorKind.Network).IsTransient);
        Assert.False(new ApiException(ApiErrorKind.Unauthorized).IsTransient);
    }

    [Fact]
    public async Task SetSharedSendsPatchJSON()
    {
        var shared = Json.Capture.Replace("\"shared\":false", "\"shared\":true");
        var stub = new StubHandler(new StubReply.Http(200, Json.Envelope(shared)));
        var capture = await Client(stub).SetSharedAsync("abc", true);
        Assert.True(capture.Shared);
        var req = stub.Last!;
        Assert.Equal("PATCH", req.Method);
        Assert.Equal("/api/capture/abc", req.Path);
        Assert.StartsWith("application/json", req.Header("Content-Type"));
        Assert.Equal("Bearer t", req.Header("Authorization"));
        Assert.Equal("""{"shared":true}""", req.BodyText);
    }

    [Fact]
    public async Task CaptureFetchesOne()
    {
        var stub = new StubHandler(new StubReply.Http(200, Json.Envelope(Json.Capture)));
        var capture = await Client(stub).GetCaptureAsync("7fKq2ZxN9mWb4RtY");
        Assert.EndsWith("?t=abc", capture.PrivateUrl);
        Assert.Equal("GET", stub.Last!.Method);
        Assert.Equal("/api/capture/7fKq2ZxN9mWb4RtY", stub.Last.Path);
    }

    [Fact]
    public async Task PathIdsAreEscaped()
    {
        var stub = new StubHandler(new StubReply.Http(200, Json.Envelope(Json.Capture)));
        await Client(stub).GetCaptureAsync("a/../b");
        // Uri un-escapes the unreserved %2E; the slashes stay encoded, so the id stays one segment.
        Assert.Equal("/api/capture/a%2F..%2Fb", stub.Last!.Path);
    }

    [Fact]
    public async Task MeReadsVerification()
    {
        var stub = new StubHandler(new StubReply.Http(200, Json.Envelope("""{"email":"a@b.c","emailVerified":false,"shareByDefault":false}""")));
        var me = await Client(stub).MeAsync();
        Assert.Equal("a@b.c", me.Email);
        Assert.False(me.EmailVerified);
    }

    [Fact]
    public void MetaTruncation()
    {
        var longMeta = new CaptureMeta(CaptureKind.Clipboard, 1, new string('a', 300), new string('w', 2000), new string('u', 5000),
            new string('o', 120_000), [.. Enumerable.Range(0, 60).Select(i => $"tag{i}")], new string('f', 600));
        var withLongTag = new CaptureMeta(CaptureKind.Clipboard, 1, null, null, null, "", [new string('t', 150)], null);
        var t = longMeta.Truncated();
        Assert.Equal(200, t.App?.Length);
        Assert.Equal(1000, t.Window?.Length);
        Assert.Equal(4000, t.Url?.Length);
        Assert.Equal(100_000, t.Ocr.Length);
        Assert.Equal(50, t.Tags.Count);
        Assert.Equal(500, t.Filename?.Length);
        Assert.Equal([new string('t', 100)], withLongTag.Truncated().Tags);
    }

    [Fact]
    public void TruncationNeverSplitsASurrogatePair()
    {
        var meta = new CaptureMeta(CaptureKind.Clipboard, 1, new string('a', 199) + "😀", null, null, "", [], null);
        Assert.Equal(new string('a', 199), meta.Truncated().App);
    }

    [Fact]
    public async Task Unreadable2xxIsPermanent()
    {
        var stub = new StubHandler(new StubReply.Http(201, """{"meta":{"code":201},"data":{"oops":1}}"""));
        var e = await Assert.ThrowsAsync<ApiException>(() => Client(stub).UploadAsync([1], "image/png", "x.png", Meta()));
        Assert.Equal(ApiErrorKind.Rejected, e.Kind);
        Assert.Equal(201, e.Status);
        Assert.Equal("The server's answer couldn't be read.", e.ServerMessage);
        Assert.True(e.IsPermanent);
    }

    [Fact]
    public async Task LongDeviceNameCutTo100Bytes()
    {
        var stub = new StubHandler(new StubReply.Http(201, Json.Envelope(SignedIn, 201)));
        await Client(stub, null).SignInAsync("a@b.c", "p", string.Concat(Enumerable.Repeat("é", 80)));
        var name = stub.Last!.Json.GetProperty("name").GetString()!;
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(name) <= 100);
        Assert.Equal(string.Concat(Enumerable.Repeat("é", 50)), name);
    }

    // --- Realtime (API.md §5.4–5.6) --------------------------------------------------

    const string Token = """{"token":"ably-tok","expires":1797276934000,"ttl":3600000,"channel":"capture:3f1c","host":"main.realtime.ably.net"}""";

    [Fact]
    public async Task RealtimeTokenAsksForWindows()
    {
        var stub = new StubHandler(new StubReply.Http(200, Json.Envelope(Token)));
        var token = await Client(stub).RealtimeTokenAsync();
        Assert.Equal(new Capture.Core.Realtime.RealtimeToken("ably-tok", 1797276934000, 3600000, "capture:3f1c", "main.realtime.ably.net"), token);
        Assert.Equal("/api/realtime/token", stub.Last!.Path);
        Assert.Equal("?client=windows", stub.Last.Query);
        Assert.Equal("Bearer t", stub.Last.Header("Authorization"));
    }

    [Fact]
    public async Task RealtimeTokenMaps401ToUnauthorized()
    {
        var stub = new StubHandler(new StubReply.Http(401, Json.ErrorEnvelope("unauthorized", code: 401)));
        var e = await Assert.ThrowsAsync<ApiException>(() => Client(stub).RealtimeTokenAsync());
        Assert.Equal(ApiErrorKind.Unauthorized, e.Kind);
    }

    [Fact]
    public async Task RecentCapturesAsksForTwenty()
    {
        var stub = new StubHandler(new StubReply.Http(200, Json.Envelope($"[{Json.Capture}]")));
        var list = await Client(stub).RecentCapturesAsync(20);
        Assert.Equal("7fKq2ZxN9mWb4RtY", Assert.Single(list).PublicId);
        Assert.Equal("/api/captures", stub.Last!.Path);
        Assert.Equal("?limit=20", stub.Last.Query);
    }

    [Fact]
    public async Task DownloadSendsNoAuthorization()
    {
        var stub = new StubHandler(new StubReply.Http(200, "PNGBYTES"));
        var bytes = await Client(stub).DownloadAsync("https://capture.example.test/i/7fKq2ZxN9mWb4RtY.png?t=abc");
        Assert.Equal("PNGBYTES"u8.ToArray(), bytes);
        Assert.Null(stub.Last!.Header("Authorization"));
        Assert.Equal("/i/7fKq2ZxN9mWb4RtY.png", stub.Last.Path);
    }

    [Fact]
    public async Task DownloadNon2xxThrows()
    {
        var stub = new StubHandler(new StubReply.Http(404, "Not found\n"));
        var e = await Assert.ThrowsAsync<ApiException>(() => Client(stub).DownloadAsync("https://capture.example.test/i/x.png?t=abc"));
        Assert.Equal(404, e.Status);
    }

    [Fact]
    public async Task DownloadRefusesNonHttpsAddresses() =>
        await Assert.ThrowsAsync<ApiException>(() => Client(new StubHandler()).DownloadAsync("file:///C:/secret.png"));

    [Fact]
    public async Task DownloadOver25MBRefused()
    {
        var big = new string('x', ApiClient.DownloadLimit + 1);
        var e = await Assert.ThrowsAsync<ApiException>(() =>
            Client(new StubHandler(new StubReply.Http(200, big))).DownloadAsync("https://capture.example.test/i/x.png?t=abc"));
        Assert.Equal(ApiErrorKind.TooLarge, e.Kind);
        Assert.Equal(25 * 1024 * 1024, ApiClient.DownloadLimit);
    }

    [Fact]
    public async Task DownloadStopsReadingAtTheCap()
    {
        // A body with no length that never ends: the client must stop near the cap, not buffer it all.
        var body = new EndlessStream();
        var client = new ApiClient(new BodyHandler(body), Base, () => "t");
        var e = await Assert.ThrowsAsync<ApiException>(() => client.DownloadAsync("https://capture.example.test/i/x.png?t=abc"));
        Assert.Equal(ApiErrorKind.TooLarge, e.Kind);
        Assert.True(body.BytesRead < ApiClient.DownloadLimit + 1024 * 1024, $"read {body.BytesRead} bytes");
    }

    [Theory]
    [InlineData("https://elsewhere.test/i/x.png")]
    [InlineData("https://example.test.evil.test/i/x.png")]
    [InlineData("https://notexample.test/i/x.png")]
    public async Task DownloadRefusesHostsOutsideTheAPIsDomain(string address)
    {
        var stub = new StubHandler(new StubReply.Http(200, "png"));
        var e = await Assert.ThrowsAsync<ApiException>(() => Client(stub).DownloadAsync(address));
        Assert.Equal(ApiErrorKind.Rejected, e.Kind);
        Assert.Empty(stub.Requests);
    }

    sealed class BodyHandler(Stream body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StreamContent(body) });
    }

    sealed class EndlessStream : Stream
    {
        public long BytesRead;
        public override int Read(byte[] buffer, int offset, int count) { BytesRead += count; return count; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

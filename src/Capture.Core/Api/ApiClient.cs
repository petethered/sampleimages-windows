using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Capture.Core.Api;

/// <summary>The API calls the app makes. Faked in tests.</summary>
public interface ICaptureApi
{
    Task<SignInResult> SignInAsync(string email, string password, string deviceName, CancellationToken ct = default);
    Task<UploadResult> UploadAsync(byte[] file, string mime, string filename, CaptureMeta meta, CancellationToken ct = default);
    Task<RemoteCapture> GetCaptureAsync(string publicId, CancellationToken ct = default);
    Task<RemoteCapture> SetSharedAsync(string publicId, bool shared, CancellationToken ct = default);
    Task<Account> MeAsync(CancellationToken ct = default);
    Task<Realtime.RealtimeToken> RealtimeTokenAsync(CancellationToken ct = default);
    /// <summary>The account's newest captures, newest first (catch-up after a realtime connect).</summary>
    Task<IReadOnlyList<RemoteCapture>> RecentCapturesAsync(int limit, CancellationToken ct = default);
    /// <summary>A capture's image by its signed link, without the token (the link carries its own).</summary>
    Task<byte[]> DownloadAsync(string url, CancellationToken ct = default);
}

/// <summary>
/// Talks to api.sampleimages.com (API.md). Every non-2xx answer or transport failure becomes an
/// <see cref="ApiException"/>. The token goes only into the Authorization header of API calls.
/// </summary>
public sealed class ApiClient(HttpMessageHandler handler, Uri apiBase, Func<string?> token) : ICaptureApi
{
    /// <summary>The API's device-name limit in bytes; longer or blank names are stored as "Mac".</summary>
    public const int DeviceNameBytes = 100;
    static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);
    static readonly TimeSpan UploadTimeout = TimeSpan.FromSeconds(60);
    static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(60);
    /// <summary>The API's upload limit: no capture's image is larger.</summary>
    public const int DownloadLimit = 25 * 1024 * 1024;
    const string Unreadable = "The server's answer couldn't be read.";

    readonly HttpClient http = new(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Platform tells the web's Devices list this is a Windows PC (API live since 6b73a69).</summary>
    internal sealed record SignInBody(string Email, string Password, string Name, string Platform = "windows");
    internal sealed record SignedIn([property: JsonRequired] string Token, [property: JsonRequired] SignedInUser User);
    internal sealed record SignedInUser([property: JsonRequired] bool EmailVerified);
    internal sealed record SharedBody(bool Shared);

    /// <summary>The name a device gets when the user leaves it blank.</summary>
    public static string DefaultDeviceName => $"Windows · {Environment.MachineName}";

    public async Task<SignInResult> SignInAsync(string email, string password, string deviceName, CancellationToken ct = default)
    {
        var name = Prefix(string.IsNullOrWhiteSpace(deviceName) ? DefaultDeviceName : deviceName.Trim(), DeviceNameBytes);
        using var request = Json(HttpMethod.Post, "/api/device", new SignInBody(email, password, name), ApiJson.Default.SignInBody, auth: false);
        var signed = await SendAsync(request, ApiJson.Default.SignedIn, RequestTimeout, ct);
        return new SignInResult(signed.Token, signed.User.EmailVerified);
    }

    public async Task<UploadResult> UploadAsync(byte[] file, string mime, string filename, CaptureMeta meta, CancellationToken ct = default)
    {
        var form = new Multipart();
        form.AddField("meta", JsonSerializer.Serialize(meta.Truncated(), ApiJson.Default.CaptureMeta));
        form.AddFile("file", filename, mime, file);
        using var request = Request(HttpMethod.Post, "/api/capture", auth: true);
        request.Content = new ByteArrayContent(form.Body());
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(form.ContentType);
        var (status, data) = await PerformAsync(request, UploadTimeout, ct);
        var capture = Decode(data, status, ApiJson.Default.RemoteCapture);
        var existing = data.TryGetProperty("existing", out var e) && e.ValueKind == JsonValueKind.True;
        return new UploadResult(capture, existing);
    }

    public async Task<RemoteCapture> GetCaptureAsync(string publicId, CancellationToken ct = default)
    {
        using var request = Request(HttpMethod.Get, $"/api/capture/{PathSafe(publicId)}", auth: true);
        return await SendAsync(request, ApiJson.Default.RemoteCapture, RequestTimeout, ct);
    }

    public async Task<RemoteCapture> SetSharedAsync(string publicId, bool shared, CancellationToken ct = default)
    {
        using var request = Json(HttpMethod.Patch, $"/api/capture/{PathSafe(publicId)}", new SharedBody(shared), ApiJson.Default.SharedBody, auth: true);
        return await SendAsync(request, ApiJson.Default.RemoteCapture, RequestTimeout, ct);
    }

    public async Task<Account> MeAsync(CancellationToken ct = default)
    {
        using var request = Request(HttpMethod.Get, "/api/me", auth: true);
        return await SendAsync(request, ApiJson.Default.Account, RequestTimeout, ct);
    }

    public async Task<Realtime.RealtimeToken> RealtimeTokenAsync(CancellationToken ct = default)
    {
        using var request = Request(HttpMethod.Get, "/api/realtime/token?client=windows", auth: true);
        return await SendAsync(request, ApiJson.Default.RealtimeToken, RequestTimeout, ct);
    }

    public async Task<IReadOnlyList<RemoteCapture>> RecentCapturesAsync(int limit, CancellationToken ct = default)
    {
        using var request = Request(HttpMethod.Get, $"/api/captures?limit={limit}", auth: true);
        return await SendAsync(request, ApiJson.Default.ListRemoteCapture, RequestTimeout, ct);
    }

    /// <summary>Image links come from the API's answers: the API's host, its parent domain or a subdomain of it.</summary>
    bool IsOwnImageHost(string host)
    {
        var api = apiBase.Host.ToLowerInvariant();
        var labels = api.Split('.');
        var domain = labels.Length > 2 ? string.Join('.', labels[1..]) : api;
        host = host.ToLowerInvariant();
        return host == api || host == domain || host.EndsWith("." + domain, StringComparison.Ordinal);
    }

    public async Task<byte[]> DownloadAsync(string url, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new ApiException(ApiErrorKind.Rejected, serverMessage: "not an https link");
        if (!IsOwnImageHost(uri.Host))
            throw new ApiException(ApiErrorKind.Rejected, serverMessage: "not a SampleImages link");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(DownloadTimeout);
        try
        {
            // Headers first, so the cap below applies while reading instead of after buffering it all.
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            var status = (int)response.StatusCode;
            if (status is < 200 or >= 300) throw new ApiException(status >= 500 ? ApiErrorKind.Server : ApiErrorKind.Rejected, status);
            if (response.Content.Headers.ContentLength > DownloadLimit) throw new ApiException(ApiErrorKind.TooLarge, status);
            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int n;
            while ((n = await stream.ReadAsync(chunk, cts.Token)) > 0)
            {
                if (buffer.Length + n > DownloadLimit) throw new ApiException(ApiErrorKind.TooLarge, status);
                buffer.Write(chunk, 0, n);
            }
            return buffer.ToArray();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ApiException(ApiErrorKind.Network, serverMessage: "timedOut");
        }
        catch (HttpRequestException e)
        {
            throw new ApiException(ApiErrorKind.Network, serverMessage: e.HttpRequestError.ToString());
        }
    }

    // --- Plumbing --------------------------------------------------------------------

    HttpRequestMessage Request(HttpMethod method, string path, bool auth)
    {
        var request = new HttpRequestMessage(method, new Uri(apiBase, path));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (auth && token() is { } t) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", t);
        return request;
    }

    HttpRequestMessage Json<T>(HttpMethod method, string path, T body, JsonTypeInfo<T> info, bool auth)
    {
        var request = Request(method, path, auth);
        request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body, info));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return request;
    }

    async Task<T> SendAsync<T>(HttpRequestMessage request, JsonTypeInfo<T> info, TimeSpan timeout, CancellationToken ct)
    {
        var (status, data) = await PerformAsync(request, timeout, ct);
        return Decode(data, status, info);
    }

    /// <summary>Runs the request and returns the envelope's <c>data</c>, or throws an <see cref="ApiException"/>.</summary>
    async Task<(int Status, JsonElement Data)> PerformAsync(HttpRequestMessage request, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        HttpResponseMessage response;
        byte[] body;
        try
        {
            response = await http.SendAsync(request, cts.Token);
            body = await response.Content.ReadAsByteArrayAsync(cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ApiException(ApiErrorKind.Network, serverMessage: "timedOut");
        }
        catch (HttpRequestException e)
        {
            throw new ApiException(ApiErrorKind.Network, serverMessage: e.HttpRequestError.ToString());
        }
        using (response)
        {
            var status = (int)response.StatusCode;
            if (status is < 200 or >= 300) throw Error(status, body, response);
            try
            {
                using var doc = JsonDocument.Parse(body);
                return (status, doc.RootElement.GetProperty("data").Clone());
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                throw new ApiException(ApiErrorKind.Rejected, status, Unreadable);
            }
        }
    }

    static T Decode<T>(JsonElement data, int status, JsonTypeInfo<T> info)
    {
        try { return data.Deserialize(info) ?? throw new JsonException("null data"); }
        // A 2xx we can't read won't read any better next time: don't retry it.
        catch (Exception e) when (e is JsonException or InvalidOperationException) { throw new ApiException(ApiErrorKind.Rejected, status, Unreadable); }
    }

    /// <summary>Maps by <c>errorType</c> first (a 401 from sign-in is invalidLogin, a 413 can be invalidField), then by status.</summary>
    static ApiException Error(int status, byte[] body, HttpResponseMessage response)
    {
        string? type = null, message = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.Object)
            {
                if (meta.TryGetProperty("errorType", out var t) && t.ValueKind == JsonValueKind.String) type = t.GetString();
                if (meta.TryGetProperty("errorMessage", out var m) && m.ValueKind == JsonValueKind.String) message = m.GetString();
            }
        }
        catch (JsonException) { /* a proxy's HTML page: fall back to the status */ }
        message ??= response.ReasonPhrase ?? ((HttpStatusCode)status).ToString();
        var retryAfter = response.Headers.RetryAfter?.Delta is { } d ? (int)d.TotalSeconds : (int?)null;

        var kind = type switch
        {
            "invalidLogin" => ApiErrorKind.InvalidLogin,
            "unauthorized" => ApiErrorKind.Unauthorized,
            "emailNotVerified" => ApiErrorKind.EmailNotVerified,
            "tooLarge" => ApiErrorKind.TooLarge,
            "unsupportedType" => ApiErrorKind.UnsupportedType,
            "invalidField" => ApiErrorKind.InvalidField,
            "rateLimited" => ApiErrorKind.RateLimited,
            _ => status switch
            {
                401 => ApiErrorKind.Unauthorized,
                413 => ApiErrorKind.TooLarge,
                415 => ApiErrorKind.UnsupportedType,
                429 => ApiErrorKind.RateLimited,
                >= 400 and < 500 => ApiErrorKind.Rejected,
                _ => ApiErrorKind.Server,
            },
        };
        return kind switch
        {
            ApiErrorKind.InvalidField or ApiErrorKind.Rejected => new ApiException(kind, status, message),
            ApiErrorKind.RateLimited => new ApiException(kind, status, retryAfter: retryAfter),
            _ => new ApiException(kind, status),
        };
    }

    /// <summary>The longest prefix of whole text elements that fits in <paramref name="maxUtf8Bytes"/>.</summary>
    public static string Prefix(string s, int maxUtf8Bytes)
    {
        var sb = new StringBuilder();
        var used = 0;
        var e = System.Globalization.StringInfo.GetTextElementEnumerator(s);
        while (e.MoveNext())
        {
            var element = e.GetTextElement();
            var n = Encoding.UTF8.GetByteCount(element);
            if (used + n > maxUtf8Bytes) break;
            sb.Append(element);
            used += n;
        }
        return sb.ToString();
    }

    /// <summary>Percent-encodes everything but ASCII letters and digits (a real publicId is 16 of those).</summary>
    static string PathSafe(string id)
    {
        var sb = new StringBuilder(id.Length);
        foreach (var b in Encoding.UTF8.GetBytes(id))
            sb.Append(char.IsAsciiLetterOrDigit((char)b) ? (char)b : $"%{b:X2}");
        return sb.ToString();
    }
}

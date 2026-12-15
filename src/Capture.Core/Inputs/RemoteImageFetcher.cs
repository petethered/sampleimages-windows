using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Capture.Core.Inputs;

public enum RemoteImageFailure { Refused, Unreachable, Status, TooLarge, NotImage }

public sealed class RemoteImageFetchException(RemoteImageFailure failure) : Exception($"remote image: {failure}")
{
    public RemoteImageFailure Failure { get; } = failure;
}

/// <summary>Downloads an image by its address. Tests use a fake.</summary>
public interface IRemoteImageFetcher
{
    Task<byte[]> FetchAsync(Uri url, CancellationToken ct = default);
}

/// <summary>
/// Downloads an image dragged out of a browser when only its address came with it, under the
/// API's RemoteImage rules (BEHAVIOR.md §14.4), so a web page can't use a drop to reach the local
/// network: http(s) on the default port, no credentials, at most 4000 characters; every IP the host
/// resolves to must be public; at most 3 redirects, each checked the same way; 10 s, 25 MB, 2xx only,
/// image bytes only; no cookies. Unlike the Mac, the connection is pinned to the checked addresses.
/// </summary>
public sealed partial class RemoteImageFetcher : IRemoteImageFetcher
{
    public const int DefaultMaxBytes = 25 * 1024 * 1024;
    const int MaxUrlLength = 4000;
    const int MaxRedirects = 3;
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    readonly Func<string, CancellationToken, Task<IPAddress[]>> resolver;
    readonly int maxBytes;
    readonly HttpMessageHandler? handler;

    /// <param name="resolver">Host → addresses (DNS by default).</param>
    /// <param name="handler">For tests only: replaces the pinned connection.</param>
    public RemoteImageFetcher(Func<string, CancellationToken, Task<IPAddress[]>>? resolver = null, int maxBytes = DefaultMaxBytes,
        HttpMessageHandler? handler = null)
    {
        this.resolver = resolver ?? ResolveAsync;
        this.maxBytes = maxBytes;
        this.handler = handler;
    }

    public async Task<byte[]> FetchAsync(Uri url, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Timeout);
        // Each checked host's addresses: the connection may only go to these.
        var pinned = new ConcurrentDictionary<string, IPAddress[]>(StringComparer.OrdinalIgnoreCase);
        using var http = new HttpClient(handler ?? PinnedHandler(pinned), disposeHandler: handler is null) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        try
        {
            var current = url;
            for (var hop = 0; ; hop++)
            {
                pinned[current.IdnHost] = await CheckAsync(current, cts.Token);
                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                request.Headers.TryAddWithoutValidation("User-Agent", "Capture/1.0 (+https://capture.sampleimages.com)");
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/*"));
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                var status = (int)response.StatusCode;
                if (status is >= 300 and < 400 && response.Headers.Location is { } location)
                {
                    if (hop == MaxRedirects) throw new RemoteImageFetchException(RemoteImageFailure.Refused);
                    current = location.IsAbsoluteUri ? location : new Uri(current, location);
                    continue;
                }
                if (status is < 200 or >= 300) throw new RemoteImageFetchException(RemoteImageFailure.Status);
                if (response.Content.Headers.ContentLength > maxBytes) throw new RemoteImageFetchException(RemoteImageFailure.TooLarge);
                var data = await ReadCappedAsync(response, cts.Token);
                return LooksLikeImage(data) ? data : throw new RemoteImageFetchException(RemoteImageFailure.NotImage);
            }
        }
        catch (RemoteImageFetchException) { throw; }
        // A connection refused by the pin check arrives wrapped by HttpClient.
        catch (HttpRequestException e) when (e.InnerException is RemoteImageFetchException refused) { throw refused; }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or SocketException)
        {
            if (ct.IsCancellationRequested) throw;
            throw new RemoteImageFetchException(RemoteImageFailure.Unreachable);
        }
    }

    async Task<byte[]> ReadCappedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int n;
        while ((n = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + n > maxBytes) throw new RemoteImageFetchException(RemoteImageFailure.TooLarge);
            buffer.Write(chunk, 0, n);
        }
        return buffer.ToArray();
    }

    /// <summary>The host's addresses, all public; refused or unreachable otherwise.</summary>
    async Task<IPAddress[]> CheckAsync(Uri url, CancellationToken ct)
    {
        if (url.OriginalString.Length > MaxUrlLength || url.AbsoluteUri.Length > MaxUrlLength
            || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps)
            || url.UserInfo.Length > 0 || !url.IsDefaultPort || url.IdnHost.Length == 0)
            throw new RemoteImageFetchException(RemoteImageFailure.Refused);
        var host = url.IdnHost.Trim('[', ']');
        var ips = IPAddress.TryParse(host, out var literal) && url.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6
            ? [literal] : await resolver(host, ct);
        if (ips.Length == 0) throw new RemoteImageFetchException(RemoteImageFailure.Unreachable);
        if (!ips.All(ip => IsPublicIp(ip.ToString()))) throw new RemoteImageFetchException(RemoteImageFailure.Refused);
        return ips;
    }

    static async Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct)
    {
        try { return await Dns.GetHostAddressesAsync(host, ct); }
        catch (SocketException) { return []; }
    }

    /// <summary>Connects only to the addresses checked for the host, so DNS can't change between check and fetch.</summary>
    static SocketsHttpHandler PinnedHandler(ConcurrentDictionary<string, IPAddress[]> pinned) => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectCallback = async (context, ct) =>
        {
            if (!pinned.TryGetValue(context.DnsEndPoint.Host, out var ips)) throw new RemoteImageFetchException(RemoteImageFailure.Refused);
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(ips, context.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };

    // --- Addresses ---------------------------------------------------------------------------

    [GeneratedRegex(@"^\d{1,3}(\.\d{1,3}){3}$")]
    private static partial Regex DottedQuad();

    /// <summary>
    /// Only globally routable unicast addresses: the same list as the API's RemoteImage::isPublicIp
    /// (keep the two in step; both test files share their vectors). Strict parsing: "127.1" isn't an address.
    /// </summary>
    public static bool IsPublicIp(string address)
    {
        if (!address.Contains(':'))
            return DottedQuad().IsMatch(address) && IPAddress.TryParse(address, out var v4) && IsPublicV4(v4.GetAddressBytes());
        if (!IPAddress.TryParse(address, out var ip) || ip.AddressFamily != AddressFamily.InterNetworkV6) return false;
        var b = ip.GetAddressBytes();
        if (b[..10].All(x => x == 0) && b[10] == 0xFF && b[11] == 0xFF) return IsPublicV4(b[12..]);
        var first32 = (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
        if (b[..8].All(x => x == 0)) return false;                       // ::/64: ::, ::1, SIIT, compatible
        if ((b[0] & 0xFE) == 0xFC) return false;                          // fc00::/7 unique-local
        if (b[0] == 0xFE && (b[1] & 0x80) == 0x80) return false;          // fe80::/10, fec0::/10
        if (b[0] == 0xFF) return false;                                   // multicast
        if (first32 >> 16 == 0x2002) return false;                        // 6to4
        if (first32 == 0x2001_0000) return false;                         // Teredo
        if (first32 == 0x2001_0DB8) return false;                         // documentation
        if ((first32 & 0xFFFF_FFF0) == 0x2001_0010) return false;         // ORCHID
        if (first32 == 0x0064_FF9B) return false;                         // NAT64 /96 and /48
        if (first32 == 0x0100_0000 && b[4..8].All(x => x == 0)) return false; // discard 100::/64
        return true;
    }

    static readonly (uint Base, int Bits)[] BlockedV4 =
    [
        (0x0000_0000, 8), (0x0A00_0000, 8), (0x6440_0000, 10), (0x7F00_0000, 8), (0xA9FE_0000, 16),
        (0xAC10_0000, 12), (0xC000_0000, 24), (0xC000_0200, 24), (0xC058_6300, 24), (0xC0A8_0000, 16), (0xC612_0000, 15),
        (0xC633_6400, 24), (0xCB00_7100, 24), (0xE000_0000, 4), (0xF000_0000, 4),
    ];

    static bool IsPublicV4(byte[] b)
    {
        var n = (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
        return !BlockedV4.Any(r => n >> (32 - r.Bits) == r.Base >> (32 - r.Bits));
    }

    /// <summary>Image bytes by magic number: PNG, JPEG, GIF, TIFF, BMP, WebP, HEIC/HEIF/AVIF.</summary>
    public static bool LooksLikeImage(ReadOnlySpan<byte> d)
    {
        if (d.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47])) return true;
        if (d.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return true;
        if (d.StartsWith("GIF8"u8) || d.StartsWith("BM"u8)) return true;
        if (d.StartsWith((ReadOnlySpan<byte>)[0x49, 0x49, 0x2A, 0x00]) || d.StartsWith((ReadOnlySpan<byte>)[0x4D, 0x4D, 0x00, 0x2A])) return true;
        if (d.Length >= 12 && d.StartsWith("RIFF"u8) && d[8..12].SequenceEqual("WEBP"u8)) return true;
        if (d.Length >= 12 && d[4..8].SequenceEqual("ftyp"u8))
        {
            var brand = d[8..12];
            foreach (var b in new[] { "heic"u8.ToArray(), "heix"u8.ToArray(), "mif1"u8.ToArray(), "msf1"u8.ToArray(),
                         "heif"u8.ToArray(), "hevc"u8.ToArray(), "avif"u8.ToArray(), "avis"u8.ToArray() })
                if (brand.SequenceEqual(b)) return true;
        }
        return false;
    }
}

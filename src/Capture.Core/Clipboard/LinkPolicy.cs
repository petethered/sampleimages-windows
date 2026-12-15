using System.Buffers.Binary;

namespace Capture.Core.Clipboard;

/// <summary>
/// When a stored link is fresh enough to hand out (API.md §4). Private links die at the UTC
/// midnight after 30 days, so an old one is refreshed before it's copied.
/// </summary>
public static class LinkPolicy
{
    public static TimeSpan RefreshAfter { get; } = TimeSpan.FromHours(24);
    public static TimeSpan MinimumLife { get; } = TimeSpan.FromDays(7);

    public static bool NeedsRefresh(DateTimeOffset? fetchedAt, DateTimeOffset now) =>
        fetchedAt is not { } at || now - at > RefreshAfter;

    /// <summary>
    /// The expiry a private link's <c>t</c> token claims: base64url of an 8-byte big-endian unix
    /// time, then a 16-byte MAC (api/src/LinkToken.php). Null if it isn't shaped like that.
    /// </summary>
    public static DateTimeOffset? Expiry(string privateUrl)
    {
        if (!Uri.TryCreate(privateUrl, UriKind.Absolute, out var uri)) return null;
        var token = uri.Query.TrimStart('?').Split('&')
            .Select(p => p.Split('=', 2))
            .FirstOrDefault(p => p.Length == 2 && p[0] == "t")?[1];
        if (token is null) return null;
        var b64 = Uri.UnescapeDataString(token).Replace('-', '+').Replace('_', '/');
        b64 += new string('=', (4 - b64.Length % 4) % 4);
        var raw = new byte[b64.Length];
        if (!Convert.TryFromBase64String(b64, raw, out var n) || n != 24) return null;
        var seconds = BinaryPrimitives.ReadUInt64BigEndian(raw);
        return seconds > (ulong)DateTimeOffset.MaxValue.ToUnixTimeSeconds() ? null : DateTimeOffset.FromUnixTimeSeconds((long)seconds);
    }

    /// <summary>Shared links never expire. A private link needs at least 7 days left.</summary>
    public static bool SafeToCopy(string url, bool shared, DateTimeOffset now) =>
        shared || (Expiry(url) is { } expiry && expiry - now >= MinimumLife);
}

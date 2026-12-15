using Capture.Core.Clipboard;

namespace Capture.Core.Tests;

public class LinkPolicyTests
{
    static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_797_000_000);

    /// <summary>A private link whose token claims <paramref name="expiry"/>, laid out like api/src/LinkToken.php.</summary>
    internal static string PrivateLink(DateTimeOffset expiry, string id = "7fKq2ZxN9mWb4RtY")
    {
        var raw = new byte[24];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(raw, (ulong)expiry.ToUnixTimeSeconds());
        var token = Convert.ToBase64String(raw).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        return $"https://capture.sampleimages.com/i/{id}.png?t={token}";
    }

    [Fact]
    public void RefreshAfter24h()
    {
        Assert.True(LinkPolicy.NeedsRefresh(null, Now));
        Assert.False(LinkPolicy.NeedsRefresh(Now.AddHours(-23), Now));
        Assert.True(LinkPolicy.NeedsRefresh(Now.AddHours(-25), Now));
    }

    [Fact]
    public void ExpiryParsedFromToken() =>
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000),
            LinkPolicy.Expiry(PrivateLink(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000))));

    [Fact]
    public void GarbageTokenNil()
    {
        Assert.Null(LinkPolicy.Expiry("https://capture.sampleimages.com/i/x.png?t=abc"));
        Assert.Null(LinkPolicy.Expiry("https://capture.sampleimages.com/i/x.png"));
        Assert.Null(LinkPolicy.Expiry("not a url"));
    }

    [Fact]
    public void SharedAlwaysSafe() =>
        Assert.True(LinkPolicy.SafeToCopy("https://capture.sampleimages.com/i/x.png", shared: true, Now));

    [Fact]
    public void PrivateUnder7DaysUnsafe()
    {
        Assert.False(LinkPolicy.SafeToCopy(PrivateLink(Now.AddDays(6)), shared: false, Now));
        Assert.True(LinkPolicy.SafeToCopy(PrivateLink(Now.AddDays(8)), shared: false, Now));
        Assert.False(LinkPolicy.SafeToCopy("https://capture.sampleimages.com/i/x.png?t=junk", shared: false, Now));
    }
}

using System.Net;
using Capture.Core.Inputs;

namespace Capture.Core.Tests;

public class RemoteImageFetcherTests
{
    static Func<string, CancellationToken, Task<IPAddress[]>> Resolve(Dictionary<string, string[]> hosts) =>
        (host, _) => Task.FromResult(hosts.TryGetValue(host, out var ips) ? ips.Select(IPAddress.Parse).ToArray() : []);

    static readonly Func<string, CancellationToken, Task<IPAddress[]>> Public = (_, _) => Task.FromResult(new[] { IPAddress.Parse("93.184.216.34") });

    static async Task<RemoteImageFailure> Fails(RemoteImageFetcher fetcher, string address) =>
        (await Assert.ThrowsAsync<RemoteImageFetchException>(() => fetcher.FetchAsync(new Uri(address)))).Failure;

    [Fact]
    public void OnlyPublicAddressesCount()
    {
        foreach (var ip in new[] { "127.0.0.1", "10.1.2.3", "172.16.0.1", "192.168.1.1", "169.254.169.254", "100.64.0.1", "0.0.0.0",
                     "224.0.0.1", "::1", "::", "fc00::1", "fe80::1", "::ffff:127.0.0.1", "::ffff:10.0.0.1", "not-an-ip",
                     // the same vectors as api/tests/Unit/RemoteImageTest.php
                     "192.0.0.1", "192.0.2.1", "198.18.0.1", "198.51.100.1", "203.0.113.1", "192.88.99.1", "239.1.1.1",
                     "255.255.255.255", "ff02::1", "fec0::1", "2001:db8::1", "100::1", "2001:10::1",
                     "64:ff9b::a9fe:a9fe", "64:ff9b::7f00:1", "64:ff9b:1::1", "::ffff:0:7f00:1", "2002:7f00:1::", "2001::1",
                     "1", "127.1" })
            Assert.False(RemoteImageFetcher.IsPublicIp(ip), ip);
        Assert.True(RemoteImageFetcher.IsPublicIp("93.184.216.34"));
        Assert.True(RemoteImageFetcher.IsPublicIp("2606:2800:220:1::"));
    }

    [Fact]
    public async Task RefusesSchemesPortsCredentialsAndLongURLs()
    {
        var fetcher = new RemoteImageFetcher(Public, handler: new StubHandler(new StubReply.Http(200, "GIF89a")));
        foreach (var address in new[] { "ftp://x.example/a.png", "file:///etc/passwd", "https://u:p@x.example/a.png",
                     "https://x.example:8443/a.png", "https://x.example/" + new string('a', 4000) })
            Assert.Equal(RemoteImageFailure.Refused, await Fails(fetcher, address));
    }

    [Fact]
    public async Task RefusesHostsResolvingToPrivateAddresses()
    {
        var fetcher = new RemoteImageFetcher(Resolve(new() { ["sneaky.example"] = ["93.184.216.34", "10.0.0.5"] }),
            handler: new StubHandler(new StubReply.Http(200, "GIF89a")));
        Assert.Equal(RemoteImageFailure.Refused, await Fails(fetcher, "https://sneaky.example/a.png"));
        Assert.Equal(RemoteImageFailure.Refused, await Fails(fetcher, "http://127.0.0.1/a.png"));
        Assert.Equal(RemoteImageFailure.Refused, await Fails(fetcher, "http://[::1]/a.png"));
        Assert.Equal(RemoteImageFailure.Unreachable, await Fails(fetcher, "https://nowhere.example/a.png"));
    }

    [Fact]
    public void RecognisesImageBytes()
    {
        Assert.True(RemoteImageFetcher.LooksLikeImage([0x89, 0x50, 0x4E, 0x47, 0x0D]));
        Assert.True(RemoteImageFetcher.LooksLikeImage([0xFF, 0xD8, 0xFF, 0xE0]));
        Assert.True(RemoteImageFetcher.LooksLikeImage("RIFF\0\0\0\0WEBPVP8 "u8));
        Assert.True(RemoteImageFetcher.LooksLikeImage("\0\0\0\u0018ftypheic"u8));
        Assert.True(RemoteImageFetcher.LooksLikeImage("BM\0\0"u8));
        Assert.False(RemoteImageFetcher.LooksLikeImage("<!doctype html>"u8));
        Assert.False(RemoteImageFetcher.LooksLikeImage("\0\0\0\u0018ftypmp42"u8));
    }

    [Fact]
    public async Task DownloadsAnImageWithTheMacHeaders()
    {
        var stub = new StubHandler(new StubReply.Http(200, "GIF89a-pixels"));
        var bytes = await new RemoteImageFetcher(Public, handler: stub).FetchAsync(new Uri("https://cdn.example/a.gif"));
        Assert.Equal("GIF89a-pixels"u8.ToArray(), bytes);
        Assert.Equal("Capture/1.0 (+https://capture.sampleimages.com)", stub.Last!.Header("User-Agent"));
        Assert.Equal("image/*", stub.Last.Header("Accept"));
        Assert.Null(stub.Last.Header("Cookie"));
    }

    [Fact]
    public async Task RedirectToAPrivateAddressIsRefused()
    {
        var stub = new StubHandler(new StubReply.Http(302, "", new() { ["Location"] = "https://internal.example/a.png" }));
        var fetcher = new RemoteImageFetcher(Resolve(new() { ["cdn.example"] = ["93.184.216.34"], ["internal.example"] = ["10.0.0.5"] }), handler: stub);
        Assert.Equal(RemoteImageFailure.Refused, await Fails(fetcher, "https://cdn.example/a.png"));
        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task FollowsThreeRedirectsButNotFour()
    {
        StubReply Hop(int n) => new StubReply.Http(301, "", new() { ["Location"] = $"/hop{n}" });
        var three = new StubHandler(Hop(1), Hop(2), Hop(3), new StubReply.Http(200, "GIF89a"));
        Assert.Equal("GIF89a"u8.ToArray(), await new RemoteImageFetcher(Public, handler: three).FetchAsync(new Uri("https://cdn.example/a")));
        var four = new StubHandler(Hop(1), Hop(2), Hop(3), Hop(4), new StubReply.Http(200, "GIF89a"));
        Assert.Equal(RemoteImageFailure.Refused, await Fails(new RemoteImageFetcher(Public, handler: four), "https://cdn.example/a"));
    }

    [Fact]
    public async Task Non2xxIsStatus() =>
        Assert.Equal(RemoteImageFailure.Status, await Fails(new RemoteImageFetcher(Public, handler: new StubHandler(new StubReply.Http(404, "no"))), "https://cdn.example/a.png"));

    [Fact]
    public async Task OverSizeIsTooLarge() =>
        Assert.Equal(RemoteImageFailure.TooLarge, await Fails(
            new RemoteImageFetcher(Public, maxBytes: 10, handler: new StubHandler(new StubReply.Http(200, "GIF89a" + new string('x', 20)))), "https://cdn.example/a.gif"));

    [Fact]
    public async Task HtmlIsNotImage() =>
        Assert.Equal(RemoteImageFailure.NotImage, await Fails(
            new RemoteImageFetcher(Public, handler: new StubHandler(new StubReply.Http(200, "<!doctype html>"))), "https://cdn.example/a.png"));

    [Fact]
    public async Task NetworkErrorIsUnreachable() =>
        Assert.Equal(RemoteImageFailure.Unreachable, await Fails(
            new RemoteImageFetcher(Public, handler: new StubHandler(new StubReply.Failure(new HttpRequestException("down")))), "https://cdn.example/a.png"));

    [Fact]
    public void DefaultLimitIs25MB() => Assert.Equal(26_214_400, RemoteImageFetcher.DefaultMaxBytes);

    /// <summary>The real pinned connection, against a public image: set CAPTURE_LIVE_FETCH to its address.</summary>
    [Fact]
    public async Task LiveFetchThroughThePinnedConnection()
    {
        if (Environment.GetEnvironmentVariable("CAPTURE_LIVE_FETCH") is not { Length: > 0 } address)
        {
            Assert.Skip("live only: set CAPTURE_LIVE_FETCH");
            return;
        }
        var bytes = await new RemoteImageFetcher().FetchAsync(new Uri(address));
        Assert.True(RemoteImageFetcher.LooksLikeImage(bytes));
    }
}

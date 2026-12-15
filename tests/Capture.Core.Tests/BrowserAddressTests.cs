using Capture.Core.Inputs;

namespace Capture.Core.Tests;

/// <summary>The address rules, here so they also run on a Mac or Linux (the Mac-named ports are in App.Tests).</summary>
public class BrowserAddressTests
{
    [Theory]
    [InlineData("https://example.com/a?b=c", "https://example.com/a?b=c")]
    [InlineData("http://example.com", "http://example.com")]
    [InlineData("example.com/page", "https://example.com/page")]
    [InlineData("localhost:3000/app", "http://localhost:3000/app")]
    [InlineData("127.0.0.1:8080", "http://127.0.0.1:8080")]
    [InlineData("192.168.1.20/admin", "http://192.168.1.20/admin")]
    public void Accepted(string shown, string expected) => Assert.Equal(expected, BrowserAddress.WebUrl(shown));

    [Theory]
    [InlineData("")]
    [InlineData("search words")]
    [InlineData("word")]
    [InlineData("file:///C:/x.txt")]
    [InlineData("javascript:alert(1)")]
    [InlineData("edge://settings")]
    [InlineData(".com")]
    [InlineData("bob@example.com")]
    [InlineData("https://user:pw@example.com/")]
    public void Dropped(string shown) => Assert.Null(BrowserAddress.WebUrl(shown));
}

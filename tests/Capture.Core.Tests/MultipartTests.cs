using System.Text;
using Capture.Core.Api;

namespace Capture.Core.Tests;

public class MultipartTests
{
    [Fact]
    public void MultipartLayout()
    {
        var m = new Multipart("BOUND");
        m.AddField("meta", """{"a":1}""");
        m.AddFile("file", "x.png", "image/png", "PNG"u8.ToArray());
        var expected = "--BOUND\r\n"
            + "Content-Disposition: form-data; name=\"meta\"\r\n\r\n"
            + "{\"a\":1}\r\n"
            + "--BOUND\r\n"
            + "Content-Disposition: form-data; name=\"file\"; filename=\"x.png\"\r\n"
            + "Content-Type: image/png\r\n\r\n"
            + "PNG\r\n"
            + "--BOUND--\r\n";
        Assert.Equal(expected, Encoding.UTF8.GetString(m.Body()));
        Assert.Equal("multipart/form-data; boundary=BOUND", m.ContentType);
    }

    [Fact]
    public void QuotesInFilenameAreEscaped()
    {
        var m = new Multipart("B");
        m.AddFile("file", "a\"b\r\n.png", "image/png", []);
        Assert.Contains("filename=\"a%22b%0D%0A.png\"", Encoding.UTF8.GetString(m.Body()));
    }
}

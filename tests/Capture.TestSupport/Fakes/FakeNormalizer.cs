using System.Text;

namespace Capture.Core.Tests;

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

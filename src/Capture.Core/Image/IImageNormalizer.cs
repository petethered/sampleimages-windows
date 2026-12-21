namespace Capture.Core.Image;

public interface IImageNormalizer
{
    /// <summary>The normalised image, or null when the bytes aren't a usable image.</summary>
    NormalizedImage? Normalize(byte[] data);
    /// <summary>A JPEG thumbnail, 240 px on the long edge.</summary>
    byte[] Thumbnail(byte[] normalized);
    /// <summary>The image as PNG, for "copy image".</summary>
    byte[] ToPng(byte[] data);
}

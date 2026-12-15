namespace Capture.Core.Inputs;

public static class ImageFiles
{
    static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".heic", ".webp" };

    /// <summary>Whether a path names an image by its extension (PDFs never count).</summary>
    public static bool IsImageExtension(string path) => Extensions.Contains(Path.GetExtension(path));
}

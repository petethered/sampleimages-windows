namespace Capture.Core.Inputs;

public static class ImageFiles
{
    /// <summary>The image extensions Capture reads (the share package lists the same ones).</summary>
    public static IReadOnlySet<string> Extensions { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".heic", ".webp" };

    /// <summary>Whether a path names an image by its extension (PDFs never count).</summary>
    public static bool IsImageExtension(string path) => Extensions.Contains(Path.GetExtension(path));
}

namespace Capture.Core.Inputs;

/// <summary>What a Windows drag carried, read during the drop (the App reads the data object into these).</summary>
public abstract record DropEntry
{
    /// <summary>A file or folder from Explorer.</summary>
    public sealed record File(string Path) : DropEntry;
    /// <summary>Image bytes on the drag itself (PNG, or a bitmap converted to PNG).</summary>
    public sealed record ImageData(byte[] Data, string? SourceUrl) : DropEntry;
    /// <summary>A browser's dragged image as a virtual file (FileGroupDescriptorW + FileContents).</summary>
    public sealed record VirtualFile(string Name, byte[] Data, string? SourceUrl) : DropEntry;
    /// <summary>An address only (UniformResourceLocator, or text).</summary>
    public sealed record Address(string Text) : DropEntry;
    /// <summary>A bitmap (CF_DIB) as dragged: the App converts it to PNG after the drop, off the UI thread.</summary>
    public sealed record Bitmap(byte[] Dib, string? SourceUrl) : DropEntry;
}

namespace Capture.Core.Inputs;

/// <summary>One usable thing in a drop, before anything slow happens.</summary>
public abstract record DropItem
{
    /// <summary>Bytes in hand: an image file, image data, a browser's virtual file, or an inline data: image.</summary>
    public sealed record Image(DroppedImage Value) : DropItem;
    /// <summary>Only an address: <see cref="DropLoader"/> downloads it.</summary>
    public sealed record Remote(Uri Url) : DropItem;
}

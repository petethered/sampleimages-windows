namespace Capture.Core.Inputs;

public interface IClipboardSource
{
    event Action<CopiedImage>? ImageCopied;
    /// <summary>While paused, changes are seen but ignored, and never captured later.</summary>
    bool Paused { get; set; }
}

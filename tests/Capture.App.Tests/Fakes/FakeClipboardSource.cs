using Capture.Core.Inputs;

namespace Capture.App.Tests;

public sealed class FakeClipboardSource : IClipboardSource
{
    public event Action<CopiedImage>? ImageCopied;
    public bool Paused { get; set; }
    public void Copy(CopiedImage image) { if (!Paused) ImageCopied?.Invoke(image); }
}

using Capture.Core.Inputs;
using Capture.Core.Settings;

namespace Capture.App.Tests;

public sealed class FakeFolder : IScreenshotFolder
{
    public event Action<string>? FileAppeared;
    public string? Path => @"C:\Users\test\Pictures\Screenshots";
    public bool Watching { get; private set; }
    public FolderWatchMode? Mode { get; private set; }
    public void Apply(FolderWatchMode mode) { Mode = mode; Watching = mode != FolderWatchMode.Off; }
    public void Appear(string path) => FileAppeared?.Invoke(path);
}

namespace Capture.Core.Inputs;

public interface IScreenshotFolder
{
    /// <summary>A new image file in the folder has stopped growing. Read it; never change it.</summary>
    event Action<string>? FileAppeared;
    string? Path { get; }
    bool Watching { get; }
    void Apply(Settings.FolderWatchMode mode);
}

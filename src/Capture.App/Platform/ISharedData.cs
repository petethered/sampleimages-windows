namespace Capture.App.Platform;

/// <summary>One file handed over by the Share window.</summary>
public sealed record SharedFile(string Name, Func<Task<Stream>> OpenAsync);

/// <summary>What another app shared with Capture (a ShareOperation in the real app, see <see cref="ShareActivation"/>).</summary>
public interface ISharedData
{
    Task<IReadOnlyList<SharedFile>> FilesAsync();
    /// <summary>A bitmap, for apps that share pixels rather than a file; null when there's none.</summary>
    Task<Stream?> BitmapAsync();
    /// <summary>Tells the sharing app we're done: its temporary file may go away after this.</summary>
    void ReportCompleted();
}

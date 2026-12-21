namespace Capture.Core.Tests;

/// <summary>
/// A scratch folder for one test, removed when disposed (<c>using var temp = new TempFolder();</c>), so it goes
/// even when an assert fails. Removal never fails a test: a file a watcher still holds stays behind in %TEMP%.
/// </summary>
public sealed class TempFolder : IDisposable
{
    public string Path { get; } = Fixtures.TempDir();

    public void Dispose() => Remove(Path);

    /// <summary>Deletes a scratch folder, ignoring a file that's still held open.</summary>
    public static void Remove(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

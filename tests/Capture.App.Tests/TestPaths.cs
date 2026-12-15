namespace Capture.App.Tests;

/// <summary>Paths in the repo's windows\ folder, from the test output folder.</summary>
public static class TestPaths
{
    public static string Repo(params string[] parts) =>
        Path.GetFullPath(Path.Combine([AppContext.BaseDirectory, "..", "..", "..", "..", "..", .. parts]));
}

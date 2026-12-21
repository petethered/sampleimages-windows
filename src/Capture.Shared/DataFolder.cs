using Capture.Core.Store;

namespace Capture.App.Platform;

/// <summary>Where the app keeps its data. Shared with Capture.Share.exe, which writes shares into its inbox.</summary>
public static class DataFolder
{
    /// <summary>%LOCALAPPDATA%\Capture, or CAPTURE_DATA_DIR (development only, to run against a scratch folder).</summary>
    public static string Root() =>
        Environment.GetEnvironmentVariable("CAPTURE_DATA_DIR") is { Length: > 0 } dev ? dev : LocalStore.DefaultRoot;
}

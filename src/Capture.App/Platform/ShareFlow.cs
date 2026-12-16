namespace Capture.App.Platform;

/// <summary>What became of a share (<see cref="ShareFlow.RunAsync"/>).</summary>
public enum ShareOutcome { NoShare, NothingCollected, HandedOff, Started, StartFailed }

/// <summary>
/// What Capture.Share.exe does when the Share window starts it (compiled into it; tested here): copy the
/// images into the inbox, hand them to the running app over its pipe, or start the app, which takes what's
/// waiting in the inbox.
/// </summary>
public static class ShareFlow
{
    /// <summary>Starts the app as a share's fallback: it ingests the inbox but doesn't open the flyout.</summary>
    public const string AppArgument = "--share";
    public const string StartFailedMessage = "Couldn't open SampleImages. What you shared will upload the next time you open it.";
    public const string FailedMessage = "Couldn't receive what you shared. Try sharing it again.";

    public static async Task<ShareOutcome> RunAsync(ISharedData? shared, string inbox, Func<IReadOnlyList<string>, Task<bool>> send, Func<bool> start)
    {
        if (shared is null) return ShareOutcome.NoShare;
        var paths = await ShareReceiver.CollectAsync(shared, inbox);
        if (paths.Count == 0) return ShareOutcome.NothingCollected;
        if (await send(paths)) return ShareOutcome.HandedOff;
        return start() ? ShareOutcome.Started : ShareOutcome.StartFailed;
    }
}

namespace Capture.Core.Updates;

/// <summary>Where updates come from: Velopack in the installed app (Capture.App), a fake in tests.</summary>
public interface IUpdateSource
{
    /// <summary>False in a development build, which has nothing to update.</summary>
    bool Installed { get; }
    string CurrentVersion { get; }
    /// <summary>The newer version on the feed, or null when this one is the latest.</summary>
    Task<string?> NewerVersionAsync(CancellationToken ct);
    /// <summary>Downloads the newer version, then quits and restarts into it.</summary>
    Task DownloadAndRestartAsync(CancellationToken ct);
}

/// <summary>Automatic checks run once a day, like the Mac's Sparkle schedule.</summary>
public static class UpdateSchedule
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    /// <summary>True when there's been no check yet, the last was a day ago or more, or the clock went back.</summary>
    public static bool Due(DateTimeOffset? lastCheck, DateTimeOffset now) =>
        lastCheck is not { } last || now - last >= Interval || last > now;
}

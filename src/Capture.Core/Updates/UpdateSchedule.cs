namespace Capture.Core.Updates;

/// <summary>Automatic checks run once a day, like the Mac's Sparkle schedule.</summary>
public static class UpdateSchedule
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    /// <summary>True when there's been no check yet, the last was a day ago or more, or the clock went back.</summary>
    public static bool Due(DateTimeOffset? lastCheck, DateTimeOffset now) =>
        lastCheck is not { } last || now - last >= Interval || last > now;
}

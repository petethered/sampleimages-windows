namespace Capture.Core.Updates;

/// <summary>Where updates come from: Velopack in the installed app (Capture.App), a fake in tests.</summary>
public interface IUpdateSource
{
    /// <summary>False in a development build, which has nothing to update.</summary>
    bool Installed { get; }
    string CurrentVersion { get; }
    /// <summary>The newer version on the feed, or null when this one is the latest.</summary>
    Task<string?> NewerVersionAsync(CancellationToken ct);
    /// <summary>Downloads the newer version, then has the app quit cleanly and restart into it.</summary>
    Task DownloadAndRestartAsync(CancellationToken ct);
}

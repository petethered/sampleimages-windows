using System.Runtime.InteropServices;
using Capture.Core.Updates;
using Velopack;
using SimpleWebSource = Velopack.Sources.SimpleWebSource;

namespace Capture.App.Platform;

/// <summary>
/// Updates from capture.sampleimages.com/download/windows/ through Velopack. Each architecture has its
/// own channel (<c>win-x64</c>, <c>win-arm64</c>), so a copy only ever sees builds for its own CPU.
/// </summary>
/// <param name="quit">Quits the app cleanly (on the UI thread); Velopack applies the update once it has exited.</param>
public sealed class VelopackUpdates(Action quit) : IUpdateSource
{
    public const string FeedUrl = "https://capture.sampleimages.com/download/windows/";

    readonly UpdateManager manager = new(new SimpleWebSource(FeedUrl), new UpdateOptions { ExplicitChannel = Channel });
    UpdateInfo? found;

    /// <summary>The channel for this process's architecture.</summary>
    public static string Channel => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "win-arm64" : "win-x64";

    public bool Installed => manager.IsInstalled;

    public string CurrentVersion =>
        manager.CurrentVersion?.ToString() ?? typeof(VelopackUpdates).Assembly.GetName().Version?.ToString(3) ?? "";

    public async Task<string?> NewerVersionAsync(CancellationToken ct)
    {
        found = await manager.CheckForUpdatesAsync().WaitAsync(ct);
        return found?.TargetFullRelease.Version.ToString();
    }

    public async Task DownloadAndRestartAsync(CancellationToken ct)
    {
        var update = found ?? await manager.CheckForUpdatesAsync().WaitAsync(ct)
            ?? throw new InvalidOperationException("no update to install");
        await manager.DownloadUpdatesAsync(update, cancelToken: ct);
        // Not ApplyUpdatesAndRestart: it exits the process at once, skipping the app's clean shutdown
        // (uploads stopped, the store saved, the tray icon removed). Velopack waits for us to quit instead.
        manager.WaitExitThenApplyUpdates(update.TargetFullRelease, silent: false, restart: true);
        quit();
    }
}

/// <summary>A development build: nothing to update.</summary>
public sealed class DevBuildUpdates : IUpdateSource
{
    public bool Installed => false;
    public string CurrentVersion => typeof(DevBuildUpdates).Assembly.GetName().Version?.ToString(3) ?? "";
    public Task<string?> NewerVersionAsync(CancellationToken ct) => Task.FromResult<string?>(null);
    public Task DownloadAndRestartAsync(CancellationToken ct) => Task.CompletedTask;
}

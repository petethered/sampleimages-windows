using CommunityToolkit.Mvvm.ComponentModel;
using Capture.Core;
using Capture.Core.Settings;
using Capture.Core.Updates;

namespace Capture.App;

/// <summary>
/// Updates, as on the Mac: a check once a day while "Check for updates automatically" is on, a flyout
/// notice when one is found ("Capture x is available." → Install…), and "Check now…" in Settings, which
/// says "Capture is up to date." when there's nothing newer. Scheduled checks fail quietly.
/// </summary>
public sealed partial class UpdateChecker : ObservableObject, IDisposable
{
    /// <summary>The first look waits a little after launch, so it never slows start-up.</summary>
    public static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(30);
    static readonly TimeSpan Tick = TimeSpan.FromHours(1);

    readonly IUpdateSource source;
    readonly AppSettings settings;
    readonly Action<string> announce;
    readonly TimeProvider time;
    readonly Action<Action> post;
    ITimer? timer;
    int checking;

    public UpdateChecker(IUpdateSource source, AppSettings settings, Action<string> announce, TimeProvider time, Action<Action> post)
    {
        this.source = source; this.settings = settings; this.announce = announce; this.time = time; this.post = post;
    }

    /// <summary>The newer version found on the feed; null when there's none (or none checked yet).</summary>
    [ObservableProperty] public partial string? AvailableVersion { get; private set; }

    public bool Installed => source.Installed;
    public string CurrentVersion => source.CurrentVersion;

    public bool AutomaticallyChecks
    {
        get => settings.CheckUpdates;
        set { settings.CheckUpdates = value; OnPropertyChanged(); }
    }

    public void Start() => timer ??= time.CreateTimer(_ => OnTick(), null, FirstCheckDelay, Tick);

    public void Stop()
    {
        timer?.Dispose();
        timer = null;
    }

    public void Dispose() => Stop();

    void OnTick()
    {
        if (AutomaticallyChecks && source.Installed && UpdateSchedule.Due(settings.LastUpdateCheck, time.GetUtcNow()))
            _ = CheckAsync(userAsked: false);
    }

    /// <summary>"Check now…": always looks, and says so in the HUD unless it finds one.</summary>
    public Task CheckNowAsync() => CheckAsync(userAsked: true);

    async Task CheckAsync(bool userAsked)
    {
        if (!source.Installed || Interlocked.Exchange(ref checking, 1) == 1) return;
        try
        {
            var newer = await source.NewerVersionAsync(CancellationToken.None);
            settings.LastUpdateCheck = time.GetUtcNow();
            post(() => AvailableVersion = newer);
            if (newer is null && userAsked) announce(HudMessages.UpToDate);
        }
        catch (Exception e)
        {
            Log.Warn("update check failed: {E}", e.GetType().Name);
            if (userAsked) announce(HudMessages.UpdateCheckFailed);
        }
        finally { Volatile.Write(ref checking, 0); }
    }

    /// <summary>"Install…": downloads the update, then Velopack quits and restarts into it.</summary>
    public async Task InstallAsync()
    {
        try { await source.DownloadAndRestartAsync(CancellationToken.None); }
        catch (Exception e)
        {
            Log.Warn("update install failed: {E}", e.GetType().Name);
            announce(HudMessages.UpdateInstallFailed);
        }
    }
}

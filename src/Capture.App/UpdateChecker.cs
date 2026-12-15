using CommunityToolkit.Mvvm.ComponentModel;
using Capture.Core;
using Capture.Core.Settings;
using Capture.Core.Updates;

namespace Capture.App;

/// <summary>
/// Updates, as on the Mac: a check once a day while "Check for updates automatically" is on, a flyout
/// notice when one is found ("SampleImages x is available." → Install…), and "Check now…" in Settings, which
/// always answers in the HUD. Scheduled checks fail quietly. It's an app-side view model rather than a
/// Core type because it's observable (Core has no MVVM toolkit).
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
    readonly Lock gate = new();
    ITimer? timer;
    /// <summary>The check under way, which "Check now…" joins rather than starting another.</summary>
    Task<(CheckResult Result, string? Version)>? checking;
    int installing;

    enum CheckResult { Newer, Latest, Failed }

    public UpdateChecker(IUpdateSource source, AppSettings settings, Action<string> announce, TimeProvider time, Action<Action> post)
    {
        this.source = source; this.settings = settings; this.announce = announce; this.time = time; this.post = post;
    }

    /// <summary>The newer version found on the feed; null when there's none (or none checked yet).</summary>
    [ObservableProperty] public partial string? AvailableVersion { get; private set; }

    public bool Installed => source.Installed;
    public string CurrentVersion => source.CurrentVersion;

    /// <summary>The setting; always off in a development build, which never checks.</summary>
    public bool AutomaticallyChecks
    {
        get => source.Installed && settings.CheckUpdates;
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
        if (AutomaticallyChecks && UpdateSchedule.Due(settings.LastUpdateCheck, time.GetUtcNow())) _ = CheckAsync();
    }

    /// <summary>"Check now…": joins a check already under way, and always says what it found.</summary>
    public async Task CheckNowAsync()
    {
        if (!source.Installed) return;
        switch (await CheckAsync())
        {
            case (CheckResult.Newer, { } version): announce(HudMessages.UpdateAvailable(version)); break;
            case (CheckResult.Latest, _): announce(HudMessages.UpToDate); break;
            case (CheckResult.Failed, _): announce(HudMessages.UpdateCheckFailed); break;
        }
    }

    Task<(CheckResult Result, string? Version)> CheckAsync()
    {
        lock (gate)
        {
            if (checking is { IsCompleted: false } running) return running;
            return checking = RunCheckAsync();
        }
    }

    async Task<(CheckResult Result, string? Version)> RunCheckAsync()
    {
        if (!source.Installed) return (CheckResult.Latest, null);
        try
        {
            var newer = await source.NewerVersionAsync(CancellationToken.None);
            var now = time.GetUtcNow();
            // Settings and observable state change on the UI thread, like every other settings write.
            post(() =>
            {
                settings.LastUpdateCheck = now;
                AvailableVersion = newer;
            });
            return (newer is null ? CheckResult.Latest : CheckResult.Newer, newer);
        }
        catch (Exception e)
        {
            Log.Warn("update check failed: {E}", e);
            return (CheckResult.Failed, null);
        }
    }

    /// <summary>"Install…": says it's downloading, then the app quits cleanly and Velopack restarts it. Runs once at a time.</summary>
    public async Task InstallAsync()
    {
        if (Interlocked.Exchange(ref installing, 1) == 1) return;
        announce(HudMessages.Downloading);
        try { await source.DownloadAndRestartAsync(CancellationToken.None); }
        catch (Exception e)
        {
            Log.Warn("update install failed: {E}", e);
            announce(HudMessages.UpdateInstallFailed);
        }
        finally { Volatile.Write(ref installing, 0); }
    }
}

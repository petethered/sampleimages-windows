using Capture.Core;
using Capture.Core.Startup;

namespace Capture.App.Platform;

/// <summary>
/// What Velopack's install, update and uninstall hooks do, and the share package check at start-up. A
/// failure is logged, never thrown: a broken share registration mustn't fail an install or block an
/// uninstall. Uninstall leaves the data folder (%LOCALAPPDATA%\Capture) alone.
/// </summary>
/// <param name="retryDelay">How long uninstall waits before trying the removal again (2 s if not given).</param>
public sealed class InstallHooks(IShareRegistration share, ILoginItem login, TimeSpan? retryDelay = null)
{
    public Task AfterInstallAsync(string installDir)
    {
        Log.Info("installed");
        return RegisterAsync(installDir);
    }

    public Task AfterUpdateAsync(string installDir)
    {
        Log.Info("updated");
        return RegisterAsync(installDir);
    }

    /// <summary>
    /// At start-up in an installed copy: re-registers the share package if it's missing or older than the
    /// app. A failed update-hook registration otherwise leaves the old package, whose shares go nowhere.
    /// Safe because Capture.exe has no package identity, so the package isn't in use.
    /// </summary>
    public async Task RefreshAsync(string installDir, Version appVersion)
    {
        try
        {
            var registered = share.RegisteredVersion();
            if (registered is not null && registered >= appVersion) return;
            Log.Warn("share package is {Registered}, the app is {App}: registering it again",
                Log.Public(registered?.ToString() ?? "missing"), Log.Public(appVersion));
            await share.RegisterAsync(installDir);
        }
        catch (Exception e) { Log.Error("share target not checked: {E}", e); }
    }

    public async Task BeforeUninstallAsync()
    {
        Log.Info("uninstalling: launch at login off, share target removed; captures kept");
        login.SetEnabled(false);
        try { await share.RemoveAsync(); }
        catch (Exception first)
        {
            // A share in progress holds the package: try once more after it's had time to finish.
            Log.Warn("share target not removed, trying again: {E}", first);
            await Task.Delay(retryDelay ?? TimeSpan.FromSeconds(2));
            try { await share.RemoveAsync(); }
            catch (Exception e) { Log.Error("share target not removed: {E}", e); }
        }
    }

    async Task RegisterAsync(string installDir)
    {
        try { await share.RegisterAsync(installDir); }
        catch (Exception e) { Log.Error("share target not registered: {E}", e); }
    }
}

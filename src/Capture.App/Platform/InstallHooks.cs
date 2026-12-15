using Capture.Core;
using Capture.Core.Startup;

namespace Capture.App.Platform;

/// <summary>Registers Capture with the Share window, from an installed copy (Task 4 implements it).</summary>
public interface IShareRegistration
{
    /// <summary>Adds (or refreshes) the share package, with <paramref name="installDir"/> as its external location.</summary>
    Task RegisterAsync(string installDir);
    /// <summary>Removes the share package, if it's there.</summary>
    Task RemoveAsync();
}

/// <summary>
/// What Velopack's install, update and uninstall hooks do. A failure is logged, never thrown: a broken
/// share registration mustn't fail an install or block an uninstall. Uninstall leaves the data folder
/// (%LOCALAPPDATA%\Capture) alone.
/// </summary>
public sealed class InstallHooks(IShareRegistration share, ILoginItem login)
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

    public async Task BeforeUninstallAsync()
    {
        Log.Info("uninstalling: launch at login off, share target removed; captures kept");
        login.SetEnabled(false);
        try { await share.RemoveAsync(); }
        catch (Exception e) { Log.Error("share target not removed: {E}", e); }
    }

    async Task RegisterAsync(string installDir)
    {
        try { await share.RegisterAsync(installDir); }
        catch (Exception e) { Log.Error("share target not registered: {E}", e); }
    }
}

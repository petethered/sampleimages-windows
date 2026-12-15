using Capture.Core;
using Windows.Management.Deployment;

namespace Capture.App.Platform;

/// <summary>
/// The share package (windows/packaging/share): a signed package with no code whose external location
/// is the install folder. It gives Capture.exe a package identity and its <c>windows.shareTarget</c>, so
/// Capture appears in the Share window. Registered by the install and update hooks, removed on uninstall.
/// </summary>
public sealed class ShareRegistration : IShareRegistration
{
    /// <summary>The package identity name (Decision G); app.manifest's <c>msix</c> element names it too.</summary>
    public const string PackageName = "com.meezer.capturesampleimages";
    /// <summary>The package file, next to Capture.exe in the install folder.</summary>
    public const string PackageFile = "Capture.Share.msix";

    public async Task RegisterAsync(string installDir)
    {
        var package = Path.Combine(installDir, PackageFile);
        if (!File.Exists(package))
        {
            Log.Info("share target: no package in this build");
            return;
        }
        var options = new AddPackageOptions
        {
            ExternalLocationUri = new Uri(installDir),
            ForceUpdateFromAnyVersion = true,
            // The update hook runs as Capture.exe, which carries this package's identity: without this the
            // re-registration fails with "in use" (0x80073D02). Windows finishes it once that process exits.
            DeferRegistrationWhenPackagesAreInUse = true,
        };
        Windows.Management.Deployment.DeploymentResult result;
        try { result = await new PackageManager().AddPackageByUriAsync(new Uri(package), options); }
        catch (Exception e)
        {
            // The HRESULT says why (0x80073CFB: this version is already registered with other contents).
            Log.Error("share package not registered: 0x{Code}", Log.Public(e.HResult.ToString("X8")));
            throw;
        }
        if (result.ExtendedErrorCode is { } error)
        {
            Log.Error("share package not registered: 0x{Code}", Log.Public(error.HResult.ToString("X8")));
            throw error;
        }
        Log.Info(result.IsRegistered ? "share target registered" : "share target registered once Capture quits");
    }

    public async Task RemoveAsync()
    {
        var manager = new PackageManager();
        foreach (var installed in manager.FindPackagesForUser(string.Empty).Where(p => p.Id.Name == PackageName).ToList())
            await manager.RemovePackageAsync(installed.Id.FullName);
    }
}

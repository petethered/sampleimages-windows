using Capture.Core;
using Windows.Management.Deployment;

namespace Capture.App.Platform;

/// <summary>
/// The share package (windows/packaging/share): a signed package with no code whose external location
/// is the install folder. It gives Capture.Share.exe a package identity and its <c>windows.shareTarget</c>, so
/// Capture appears in the Share window. Registered by the install and update hooks, removed on uninstall.
/// </summary>
public sealed class ShareRegistration : IShareRegistration
{
    /// <summary>The package identity name (Decision G); app.manifest's <c>msix</c> element names it too.</summary>
    public const string PackageName = "com.meezer.capturesampleimages";
    /// <summary>The package file, next to Capture.exe in the install folder.</summary>
    public const string PackageFile = "Capture.Share.msix";
    /// <summary>The certificate's subject, as in the package manifest and Capture.Share's app.manifest.</summary>
    public const string Publisher = "CN=MEEZER LLC, O=MEEZER LLC, L=Las Vegas, S=Nevada, C=US";

    /// <summary>
    /// Never deferred: a deferred registration loses its external location, so the next launch fails with
    /// 0x80073CF9 and the app won't start. Only Capture.Share.exe carries the package identity, and Velopack
    /// closes it before the hooks, so nothing is using the package and the registration completes at once.
    /// </summary>
    internal static AddPackageOptions Options(string installDir) => new()
    {
        ExternalLocationUri = new Uri(installDir),
        ForceUpdateFromAnyVersion = true,
    };

    public async Task RegisterAsync(string installDir)
    {
        var package = Path.Combine(installDir, PackageFile);
        if (!File.Exists(package))
        {
            Log.Info("share target: no package in this build");
            return;
        }
        Windows.Management.Deployment.DeploymentResult result;
        try { result = await new PackageManager().AddPackageByUriAsync(new Uri(package), Options(installDir)); }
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
        Log.Info("share target registered");
    }

    public Version? RegisteredVersion()
    {
        var package = new PackageManager().FindPackagesForUser(string.Empty, PackageName, Publisher)
            .Select(p => p.Id.Version).OrderByDescending(v => (v.Major, v.Minor, v.Build, v.Revision)).FirstOrDefault();
        return package.Major == 0 && package.Minor == 0 && package.Build == 0 && package.Revision == 0
            ? null : new Version(package.Major, package.Minor, package.Build, package.Revision);
    }

    public async Task RemoveAsync()
    {
        var manager = new PackageManager();
        foreach (var installed in manager.FindPackagesForUser(string.Empty, PackageName, Publisher).ToList())
            await manager.RemovePackageAsync(installed.Id.FullName);
    }
}

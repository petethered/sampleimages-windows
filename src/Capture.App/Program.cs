using Capture.App.Platform;
using Velopack;

namespace Capture.App;

/// <summary>
/// The entry point. Velopack's install, update and uninstall hooks run first (each in a short-lived
/// process that exits inside <c>Run</c>); then the WPF app starts.
/// </summary>
public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        VelopackApp.Build()
            .OnAfterInstallFastCallback(_ => Hooks().AfterInstallAsync(AppContext.BaseDirectory).GetAwaiter().GetResult())
            .OnAfterUpdateFastCallback(_ => Hooks().AfterUpdateAsync(AppContext.BaseDirectory).GetAwaiter().GetResult())
            .OnBeforeUninstallFastCallback(_ => Hooks().BeforeUninstallAsync().GetAwaiter().GetResult())
            .Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }

    /// <summary>The hooks run without the WPF app, so they start the log themselves.</summary>
    static void StartLog()
    {
        var root = DataFolder.Root();
        Directory.CreateDirectory(root);
        Capture.Core.Log.Sink = new FileLogSink(Path.Combine(root, "logs"), TimeProvider.System);
    }

    static InstallHooks Hooks()
    {
        StartLog();
        PackageIdentity.WarnIfPackaged(PackageIdentity.Current(), "a Velopack hook");
        return new(new ShareRegistration(), LoginItem.ForCurrentUser());
    }
}

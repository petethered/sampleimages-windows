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

        // The Share window started us: copy what was shared, then hand it to the running copy if there is
        // one. Otherwise carry on as the app, which picks the files up from the share inbox at start-up.
        if (ShareActivation.Current() is { } shared)
        {
            var inbox = ShareInbox.For(App.DataRoot());
            var paths = Task.Run(() => ShareReceiver.CollectAsync(shared, inbox)).GetAwaiter().GetResult();
            if (paths.Count == 0 || Task.Run(() => ShareHandoff.TrySendAsync(ShareHandoff.PipeName, paths)).GetAwaiter().GetResult()) return;
        }

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }

    static InstallHooks Hooks() => new(new ShareRegistration(), LoginItem.ForCurrentUser());
}

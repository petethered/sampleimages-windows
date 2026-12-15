using System.Windows;

namespace Capture.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Phase 0 skeleton: the tray app arrives in Phase 1.
        Shutdown();
    }
}

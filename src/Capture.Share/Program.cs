using System.Diagnostics;
using Capture.App.Platform;
using Capture.Core;

namespace Capture.Share;

/// <summary>
/// Started by the Share window. Copies what was shared into the app's inbox, then hands the paths to the
/// running app over its pipe. If the app isn't running, it starts it; the app takes what's waiting in the
/// inbox at start-up.
/// </summary>
public static class Program
{
    /// <summary>The app, beside this exe in the install folder.</summary>
    const string AppExe = "Capture.exe";

    [STAThread]
    public static void Main()
    {
        var root = DataFolder.Root();
        Directory.CreateDirectory(root);
        Log.Sink = new FileLogSink(Path.Combine(root, "logs"), TimeProvider.System);

        if (ShareActivation.Current() is not { } shared)
        {
            Log.Info("share: started without a share; nothing to do");
            return;
        }
        var inbox = ShareInbox.For(root);
        var paths = Task.Run(() => ShareReceiver.CollectAsync(shared, inbox)).GetAwaiter().GetResult();
        if (paths.Count == 0) return;
        if (Task.Run(() => ShareHandoff.TrySendAsync(ShareHandoff.PipeName, paths)).GetAwaiter().GetResult()) return;
        StartApp();
    }

    /// <summary>
    /// Through Explorer, so the app isn't a child of this process: a child would run inside the package
    /// (with its identity), and the Velopack hooks it starts would too.
    /// </summary>
    static void StartApp()
    {
        var app = Path.Combine(AppContext.BaseDirectory, AppExe);
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { app }, UseShellExecute = false });
            Log.Info("share: started the app to upload it");
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            // The images wait in the inbox; the app uploads them the next time it starts.
            Log.Error("share: couldn't start the app: {E}", e);
        }
    }
}

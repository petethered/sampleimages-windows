using System.Runtime.InteropServices;
using Capture.App.Platform;
using Capture.Core;

namespace Capture.Share;

/// <summary>
/// Started by the Share window: <see cref="ShareFlow.RunAsync"/> copies what was shared into the app's inbox
/// and hands it to the running app, or starts the app outside this package (<see cref="BreakawayProcess"/>).
/// Says so when what was shared couldn't reach the app.
/// </summary>
public static partial class Program
{
    /// <summary>The app, beside this exe in the install folder.</summary>
    const string AppExe = "Capture.exe";

    [STAThread]
    public static void Main()
    {
        try
        {
            var root = DataFolder.Root();
            Directory.CreateDirectory(root);
            Log.Sink = new FileLogSink(Path.Combine(root, "logs"), TimeProvider.System);
            var shared = ShareActivation.Current();
            if (shared is null) Log.Info("share: started without a share; nothing to do");
            var outcome = Task.Run(() => ShareFlow.RunAsync(shared, ShareInbox.For(root),
                paths => ShareHandoff.TrySendAsync(ShareHandoff.PipeName, paths),
                () => BreakawayProcess.Start(Path.Combine(AppContext.BaseDirectory, AppExe), ShareFlow.AppArgument))).GetAwaiter().GetResult();
            if (outcome == ShareOutcome.Started) Log.Info("share: started the app to upload it");
            if (outcome == ShareOutcome.StartFailed) Tell(ShareFlow.StartFailedMessage);
        }
        catch (Exception e)
        {
            Log.Error("share failed: {E}", e);
            Tell(ShareFlow.FailedMessage);
        }
    }

    const uint MbOk = 0x0, MbIconWarning = 0x30, MbSetForeground = 0x10000;

    static void Tell(string message) => MessageBoxW(0, message, "SampleImages", MbOk | MbIconWarning | MbSetForeground);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint owner, string text, string caption, uint type);
}

using System.Windows.Interop;

namespace Capture.App.Platform;

/// <summary>
/// A message-only window on the UI thread. The clipboard listener (and the hotkey, later) receive
/// their messages here, and it owns the app's clipboard writes.
/// </summary>
public sealed class HiddenWindow : IDisposable
{
    readonly HwndSource source;

    public HiddenWindow()
    {
        source = new HwndSource(new HwndSourceParameters("Capture") { ParentWindow = new nint(-3), WindowStyle = 0 });
        source.AddHook(Hook);
    }

    public nint Handle => source.Handle;

    /// <summary>Every message the window gets: (msg, wParam, lParam).</summary>
    public event Action<int, nint, nint>? Message;

    nint Hook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        Message?.Invoke(msg, wParam, lParam);
        return 0;
    }

    public void Dispose()
    {
        source.RemoveHook(Hook);
        source.Dispose();
    }
}

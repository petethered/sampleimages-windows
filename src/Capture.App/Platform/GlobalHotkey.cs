using Capture.Core;
using Capture.Core.Hotkey;

namespace Capture.App.Platform;

/// <summary>
/// The capture shortcut, through RegisterHotKey on the app's message-only window: WM_HOTKEY
/// arrives on the UI thread. MOD_NOREPEAT stops a held key from firing again and again.
/// </summary>
public sealed class GlobalHotkey : IGlobalHotkey, IDisposable
{
    const int WmHotkey = 0x0312;
    const uint ModNoRepeat = 0x4000;
    const int Id = 0xC4;

    readonly HiddenWindow window;
    bool registered;

    public GlobalHotkey(HiddenWindow window)
    {
        this.window = window;
        window.Message += OnMessage;
    }

    public event Action? Pressed;

    public bool Register(KeyCombo combo)
    {
        Unregister();
        registered = Native.RegisterHotKey(window.Handle, Id, (uint)combo.Modifiers | ModNoRepeat, (uint)combo.VirtualKey);
        if (!registered) Log.Warn("shortcut {C} is taken", Log.Public(combo.Display));
        return registered;
    }

    public void Unregister()
    {
        if (registered) Native.UnregisterHotKey(window.Handle, Id);
        registered = false;
    }

    /// <summary>For tests: as if the shortcut were pressed.</summary>
    internal void Simulate() => OnMessage(WmHotkey, Id, 0);

    void OnMessage(int msg, nint wParam, nint lParam)
    {
        if (msg == WmHotkey && wParam == Id) Pressed?.Invoke();
    }

    public void Dispose()
    {
        Unregister();
        window.Message -= OnMessage;
    }
}

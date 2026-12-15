namespace Capture.Core.Hotkey;

/// <summary>A system-wide shortcut (RegisterHotKey on Windows).</summary>
public interface IGlobalHotkey
{
    /// <summary>Raised on the UI thread each time the shortcut is pressed.</summary>
    event Action? Pressed;

    /// <summary>Registers <paramref name="combo"/> in place of any earlier one; false when another app holds it.</summary>
    bool Register(KeyCombo combo);

    void Unregister();
}

namespace Capture.App.Tests;

public sealed class FakeHotkey : Capture.Core.Hotkey.IGlobalHotkey
{
    public event Action? Pressed;
    /// <summary>Combos another app holds.</summary>
    public HashSet<Capture.Core.Hotkey.KeyCombo> Taken { get; } = [];
    public Capture.Core.Hotkey.KeyCombo? Current { get; private set; }
    public bool Register(Capture.Core.Hotkey.KeyCombo combo)
    {
        Current = null;
        if (Taken.Contains(combo)) return false;
        Current = combo;
        return true;
    }
    public void Unregister() => Current = null;
    public void Press() => Pressed?.Invoke();
}

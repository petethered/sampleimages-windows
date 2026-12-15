using Capture.App.Platform;
using Capture.Core.Hotkey;

namespace Capture.App.Tests;

/// <summary>The real RegisterHotKey, with a combo no one uses (Ctrl+Alt+Shift+F24).</summary>
public class GlobalHotkeyTests
{
    static readonly KeyCombo Rare = new(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift, 0x87);

    [Fact]
    public void RegistersAndReportsATakenShortcut() => Sta.Run(() =>
    {
        using var w1 = new HiddenWindow();
        using var w2 = new HiddenWindow();
        using var first = new GlobalHotkey(w1);
        using var second = new GlobalHotkey(w2);
        Assert.True(first.Register(Rare));
        Assert.False(second.Register(Rare)); // held by the first: "taken by another app"
        first.Unregister();
        Assert.True(second.Register(Rare));
    });

    [Fact]
    public void RegisteringAgainReplacesTheOldShortcut() => Sta.Run(() =>
    {
        using var w = new HiddenWindow();
        using var hotkey = new GlobalHotkey(w);
        Assert.True(hotkey.Register(Rare));
        Assert.True(hotkey.Register(Rare with { VirtualKey = 0x86 }));
        using var w2 = new HiddenWindow();
        using var other = new GlobalHotkey(w2);
        Assert.True(other.Register(Rare)); // the first combo was released
    });

    [Fact]
    public void PressRaisesPressed() => Sta.Run(() =>
    {
        using var w = new HiddenWindow();
        using var hotkey = new GlobalHotkey(w);
        var pressed = 0;
        hotkey.Pressed += () => pressed++;
        hotkey.Register(Rare);
        hotkey.Simulate();
        Assert.Equal(1, pressed);
    });
}

using System.Text.Json;
using Capture.Core.Hotkey;
using Capture.Core.Settings;

namespace Capture.Core.Tests;

public class KeyComboTests
{
    const int Vk4 = 0x34, Vk5 = 0x35, VkK = 0x4B, VkF5 = 0x74, VkSpace = 0x20;

    [Fact]
    public void DisplayControlShift4()
    {
        Assert.Equal("Ctrl+Shift+4", KeyCombo.Default.Display);
        Assert.Equal(Vk4, KeyCombo.Default.VirtualKey);
    }

    [Fact]
    public void DisplayOrderIsControlOptionShiftCommand()
    {
        var all = new KeyCombo(ModifierKeys.Windows | ModifierKeys.Shift | ModifierKeys.Alt | ModifierKeys.Control, VkK);
        Assert.Equal("Ctrl+Alt+Shift+Win+K", all.Display);
        Assert.Equal("Win+F5", new KeyCombo(ModifierKeys.Windows, VkF5).Display);
        Assert.Equal("Alt+Space", new KeyCombo(ModifierKeys.Alt, VkSpace).Display);
    }

    [Fact]
    public void CodableRoundTrip()
    {
        var json = JsonSerializer.Serialize(KeyCombo.Default);
        Assert.Equal(KeyCombo.Default, JsonSerializer.Deserialize<KeyCombo>(json));
    }

    [Fact]
    public void RequiresModifier()
    {
        Assert.Null(KeyCombo.From(Vk4, ModifierKeys.None));
        Assert.Null(KeyCombo.From(Vk4, ModifierKeys.Shift));
        Assert.Equal(KeyCombo.Default, KeyCombo.From(Vk4, ModifierKeys.Control | ModifierKeys.Shift));
        Assert.NotNull(KeyCombo.From(Vk4, ModifierKeys.Windows));
    }

    [Fact]
    public void FromKeyEvent()
    {
        // Holding a modifier alone fires key events for it: those aren't shortcuts.
        foreach (var vk in new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5 })
            Assert.Null(KeyCombo.FromKeyEvent(vk, ModifierKeys.Control | ModifierKeys.Shift));
        Assert.Equal(KeyCombo.Default, KeyCombo.FromKeyEvent(Vk4, ModifierKeys.Control | ModifierKeys.Shift));
        Assert.Null(KeyCombo.FromKeyEvent(Vk4, ModifierKeys.Shift));
    }

    [Fact]
    public void SettingsHotkeyDefaultsAndPersists()
    {
        var dir = Directory.CreateTempSubdirectory("capture-hotkey-").FullName;
        try
        {
            var path = Path.Combine(dir, "settings.json");
            Assert.Equal(KeyCombo.Default, AppSettings.Load(path).Hotkey);
            var custom = new KeyCombo(ModifierKeys.Control | ModifierKeys.Alt, Vk5);
            AppSettings.Load(path).Hotkey = custom;
            Assert.Equal(custom, AppSettings.Load(path).Hotkey);
            AppSettings.Load(path).Hotkey = null;
            Assert.Null(AppSettings.Load(path).Hotkey);
            Assert.Contains("\"hotkey\": \"\"", File.ReadAllText(path));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

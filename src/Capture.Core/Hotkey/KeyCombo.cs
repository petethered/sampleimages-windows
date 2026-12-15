using System.Text.Json.Serialization;

namespace Capture.Core.Hotkey;

/// <summary>Modifier flags with the values <c>RegisterHotKey</c> takes (MOD_ALT, MOD_CONTROL, …).</summary>
[Flags]
public enum ModifierKeys
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
    Windows = 8,
}

/// <summary>A global shortcut: modifiers plus a Windows virtual-key code.</summary>
public readonly record struct KeyCombo(
    [property: JsonPropertyName("modifiers")] ModifierKeys Modifiers,
    [property: JsonPropertyName("keyCode")] int VirtualKey)
{
    /// <summary>Ctrl+Shift+4.</summary>
    public static KeyCombo Default { get; } = new(ModifierKeys.Control | ModifierKeys.Shift, 0x34);

    /// <summary>A shortcut needs Ctrl, Alt or Win: Shift alone would steal typing.</summary>
    [JsonIgnore]
    public bool IsValid => (Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0;

    /// <summary>The combo for a key press, or null when it has no Ctrl, Alt or Win.</summary>
    public static KeyCombo? From(int virtualKey, ModifierKeys modifiers)
    {
        var combo = new KeyCombo(modifiers, virtualKey);
        return combo.IsValid ? combo : null;
    }

    /// <summary>The combo for a recorder key press; null for a modifier key on its own (Ctrl held alone) or no Ctrl, Alt or Win.</summary>
    public static KeyCombo? FromKeyEvent(int virtualKey, ModifierKeys modifiers) =>
        virtualKey is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5) ? null : From(virtualKey, modifiers);

    /// <summary>Like "Ctrl+Shift+4": Ctrl, Alt, Shift, Win, then the key.</summary>
    [JsonIgnore]
    public string Display
    {
        get
        {
            var parts = new List<string>(5);
            if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
            if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
            if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
            if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
            parts.Add(KeyName(VirtualKey));
            return string.Join("+", parts);
        }
    }

    static string KeyName(int vk) => vk switch
    {
        >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
        >= 0x60 and <= 0x69 => $"Num {vk - 0x60}",
        0x20 => "Space", 0x0D => "Enter", 0x09 => "Tab", 0x08 => "Backspace", 0x1B => "Esc",
        0x2E => "Delete", 0x2D => "Insert", 0x24 => "Home", 0x23 => "End", 0x21 => "PgUp", 0x22 => "PgDn",
        0x25 => "Left", 0x26 => "Up", 0x27 => "Right", 0x28 => "Down", 0x2C => "PrtScn",
        0xBD => "-", 0xBB => "=", 0xDB => "[", 0xDD => "]", 0xBA => ";", 0xDE => "'",
        0xBC => ",", 0xBE => ".", 0xBF => "/", 0xDC => "\\", 0xC0 => "`",
        _ => $"Key {vk}",
    };
}

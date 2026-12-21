using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Capture.Core.Hotkey;
using Capture.Core.Settings;

namespace Capture.App.ViewModels;

/// <summary>The Shortcut tab: the recorder for Ctrl+Shift+4 and what it copies.</summary>
public sealed partial class SettingsViewModel
{
    public const string ShortcutHint = "Opens Snipping Tool, then copies once the upload finishes.";

    /// <summary>The recorder is listening for a key press (the shortcut itself is suspended meanwhile).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShortcutText), nameof(RecorderName), nameof(CanClear), nameof(ShortcutProblem))]
    public partial bool Recording { get; private set; }

    /// <summary>What the last recording attempt ran into: a shortcut another app holds, or one Windows uses.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShortcutProblem))] public partial string? ShortcutError { get; private set; }

    /// <summary>Shown in red under the recorder: the last attempt's problem, or a shortcut taken at launch.</summary>
    public string? ShortcutProblem => ShortcutError ?? (Recording ? null : model.HotkeyNotice);

    /// <summary>The Mac's recorder labels.</summary>
    public string ShortcutText => Recording ? "Press the new shortcut…" : model.Settings.Hotkey?.Display ?? "Not set";

    /// <summary>Screen readers hear the shortcut too, not only the row's name.</summary>
    public string RecorderName => $"Capture shortcut, {ShortcutText}";

    /// <summary>"Clear" shows when a shortcut is set and the recorder isn't listening.</summary>
    public bool CanClear => !Recording && model.Settings.Hotkey is not null;

    /// <summary>Shortcuts Windows or every app relies on: registering one would break it everywhere.</summary>
    static readonly HashSet<KeyCombo> Reserved =
    [
        new(ModifierKeys.Alt, 0x73), new(ModifierKeys.Alt, 0x09), new(ModifierKeys.Control, 0x1B),
        new(ModifierKeys.Control, 0x43), new(ModifierKeys.Control, 0x56), new(ModifierKeys.Control, 0x58),
        new(ModifierKeys.Control, 0x5A), new(ModifierKeys.Control, 0x41),
    ];

    /// <summary>Starts listening; clicking again while listening cancels, as on the Mac.</summary>
    [RelayCommand]
    void StartRecording()
    {
        if (Recording)
        {
            StopRecording();
            return;
        }
        ShortcutError = null;
        model.SuspendHotkey();
        Recording = true;
    }

    void ShortcutChanged()
    {
        OnPropertyChanged(nameof(ShortcutText));
        OnPropertyChanged(nameof(RecorderName));
        OnPropertyChanged(nameof(CanClear));
        OnPropertyChanged(nameof(ShortcutProblem));
    }

    /// <summary>
    /// A key press while recording. Esc cancels; a modifier on its own, or a key without Ctrl, Alt
    /// or Win, keeps listening (false). Anything else is tried as the new shortcut.
    /// </summary>
    public bool RecordKey(int virtualKey, ModifierKeys modifiers)
    {
        if (!Recording) return false;
        if (virtualKey == 0x1B && modifiers == ModifierKeys.None)
        {
            StopRecording();
            return true;
        }
        if (KeyCombo.FromKeyEvent(virtualKey, modifiers) is not { } combo) return false;
        if (Reserved.Contains(combo))
        {
            ShortcutError = $"{combo.Display} is used by Windows. Choose another shortcut.";
            return false;
        }
        Recording = false;
        ShortcutError = model.SetHotkey(combo);
        ShortcutChanged();
        return true;
    }

    /// <summary>Focus left the recorder: put the saved shortcut back.</summary>
    public void StopRecording()
    {
        if (!Recording) return;
        Recording = false;
        model.ResumeHotkey();
    }

    [RelayCommand]
    void ClearShortcut()
    {
        Recording = false;
        ShortcutError = model.SetHotkey(null);
        ShortcutChanged();
    }

    /// <summary>"It copies": what Ctrl+Shift+4 puts on the clipboard once its upload finishes.</summary>
    public HotkeyCopies ItCopies
    {
        get => model.Settings.ControlShift4Copies;
        set
        {
            model.Settings.ControlShift4Copies = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ItCopiesHint));
        }
    }

    public string ItCopiesHint => ItCopies switch
    {
        HotkeyCopies.ShareLink => "Shares the capture, then copies its public link.",
        HotkeyCopies.AiPaste => "The link plus the text in the image, ready to paste to Claude.",
        _ => "Private unless the capture is shared.",
    };
}

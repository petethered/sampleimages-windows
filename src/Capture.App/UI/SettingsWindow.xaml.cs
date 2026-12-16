using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Capture.App.ViewModels;

namespace Capture.App.UI;

/// <summary>Capture Settings (direction S3). Closing hides it, so it opens again where it was.</summary>
public partial class SettingsWindow : Window
{
    readonly SettingsViewModel model;

    public SettingsWindow(SettingsViewModel model)
    {
        InitializeComponent();
        Theme.FollowTitleBar(this);
        this.model = model;
        DataContext = model;
        Activated += (_, _) => model.Reload();
        model.PropertyChanged += (_, e) =>
        {
            // The password is cleared after a sign-in; PasswordBox can't bind, so mirror it here.
            if (e.PropertyName == nameof(SettingsViewModel.Password) && model.Password.Length == 0) PasswordBox.Clear();
        };
    }

    public void ShowAndActivate()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (!model.SignedIn && model.Tab == Core.Settings.SettingsTab.Account) EmailBox.Focus();
    }

    void OnPasswordChanged(object sender, RoutedEventArgs e) => model.Password = PasswordBox.Password;

    /// <summary>While the recorder listens, every key press goes to it (Alt and F10 arrive as system keys).</summary>
    void OnRecorderKeyDown(object sender, KeyEventArgs e)
    {
        if (!model.Recording) return;
        // Alt combos arrive as system keys; under an IME or a dead key, the real key is held separately.
        var key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            Key.DeadCharProcessed => e.DeadCharProcessedKey,
            _ => e.Key,
        };
        var mods = Core.Hotkey.ModifierKeys.None;
        if (Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control)) mods |= Core.Hotkey.ModifierKeys.Control;
        if (Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Alt)) mods |= Core.Hotkey.ModifierKeys.Alt;
        if (Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift)) mods |= Core.Hotkey.ModifierKeys.Shift;
        if (Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Windows)) mods |= Core.Hotkey.ModifierKeys.Windows;
        model.RecordKey(KeyInterop.VirtualKeyFromKey(key), mods);
        e.Handled = true;
    }

    void OnRecorderLostFocus(object sender, KeyboardFocusChangedEventArgs e) => model.StopRecording();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (Dispatcher.HasShutdownStarted) return;   // quitting: let it close
        e.Cancel = true;
        Hide();
    }
}

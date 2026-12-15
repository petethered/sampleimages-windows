using System.ComponentModel;
using System.Windows;
using Capture.App.ViewModels;

namespace Capture.App.UI;

/// <summary>Capture Settings (direction S3). Closing hides it, so it opens again where it was.</summary>
public partial class SettingsWindow : Window
{
    readonly SettingsViewModel model;

    public SettingsWindow(SettingsViewModel model)
    {
        InitializeComponent();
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

    protected override void OnClosing(CancelEventArgs e)
    {
        if (Dispatcher.HasShutdownStarted) return;   // quitting: let it close
        e.Cancel = true;
        Hide();
    }
}

using System.Windows;

namespace Capture.App.UI;

/// <summary>
/// Shown once, on the first launch: Windows 11 hides new tray icons in the overflow, so it shows
/// where Capture is and how to pin it, then offers to sign in.
/// </summary>
public partial class PinHintWindow : Window
{
    readonly Action signIn;

    public PinHintWindow(Action signIn)
    {
        InitializeComponent();
        Theme.FollowTitleBar(this);
        this.signIn = signIn;
    }

    void OnSignIn(object sender, RoutedEventArgs e)
    {
        Close();
        signIn();
    }

    void OnNotNow(object sender, RoutedEventArgs e) => Close();
}

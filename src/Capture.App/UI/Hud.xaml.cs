using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Capture.App.Platform;

namespace Capture.App.UI;

/// <summary>
/// The small "✓ Link copied" capsule (BEHAVIOR.md §9): topmost, never activated, click-through,
/// centred 12 px below the top of the work area of the monitor under the mouse. It stays 1.5 s,
/// then fades over 0.3 s. A new message replaces the old one and restarts the timer.
/// </summary>
public partial class Hud : Window
{
    static readonly TimeSpan Stay = TimeSpan.FromSeconds(1.5);
    static readonly TimeSpan Fade = TimeSpan.FromSeconds(0.3);
    const int GwlExStyle = -20;
    const long WsExNoActivate = 0x08000000, WsExToolWindow = 0x80, WsExTopmost = 0x8, WsExTransparent = 0x20;

    readonly DispatcherTimer timer;

    public Hud()
    {
        InitializeComponent();
        timer = new DispatcherTimer { Interval = Stay };
        timer.Tick += (_, _) => { timer.Stop(); FadeOut(); };
    }

    public string? Message { get; private set; }
    public int ShowCount { get; private set; }

    public void Show(string message)
    {
        Message = message;
        ShowCount++;
        Label.Text = message;
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
        if (!IsVisible) Show();
        UpdateLayout();
        Position();
        timer.Stop();
        timer.Start();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        var style = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        SetWindowLongPtr(hwnd, GwlExStyle, new nint(style | WsExNoActivate | WsExToolWindow | WsExTopmost | WsExTransparent));
    }

    void FadeOut()
    {
        var fade = new DoubleAnimation(0, Fade);
        fade.Completed += (_, _) => { if (Opacity == 0) Hide(); };
        BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>Centred at the top of the work area of the monitor under the mouse, in physical pixels.</summary>
    void Position()
    {
        if (!Monitors.WorkAreaUnderCursor(out var work, out var monitorScale)) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var width = (int)Math.Round(ActualWidth * scale);
        var x = work.Left + (work.Right - work.Left - width) / 2;
        var y = work.Top + (int)Math.Round(4 * monitorScale);   // the Border's 8 px margin makes it 12
        Monitors.MoveWithoutActivating(hwnd, x, y);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern nint GetWindowLongPtr(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);
}

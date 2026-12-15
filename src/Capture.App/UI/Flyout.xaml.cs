using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Capture.App.Platform;
using Capture.App.ViewModels;

namespace Capture.App.UI;

/// <summary>
/// The tray flyout. Opens next to the cursor on the taskbar's side of the screen, clamped to the
/// work area; closes when it loses focus or on Escape. Arrows move through the rows, Enter copies
/// the AI paste, Ctrl+C copies the image.
/// </summary>
public partial class Flyout : Window
{
    const int Gap = 8;
    readonly FlyoutViewModel model;
    DateTime hiddenAt;
    Monitors.Point anchor;

    public Flyout(FlyoutViewModel model)
    {
        InitializeComponent();
        this.model = model;
        DataContext = model;
        Deactivated += (_, _) => { hiddenAt = DateTime.UtcNow; Hide(); };
        PreviewKeyDown += OnKey;
        // Content can change while open (a new capture): keep it inside the work area.
        SizeChanged += (_, _) => { if (IsVisible) Place(); };
    }

    /// <summary>Shows the flyout by the cursor (where the tray click was), or hides it if it's open.</summary>
    public void Toggle()
    {
        if (IsVisible) { Hide(); return; }
        // A click on the tray icon while open first deactivates (hides) the flyout: don't reopen it.
        if (DateTime.UtcNow - hiddenAt < TimeSpan.FromMilliseconds(300)) return;
        model.Query = "";
        model.Refresh();
        RowList.SelectedIndex = -1;
        anchor = Monitors.Cursor();
        Opacity = 0;
        Show();
        UpdateLayout();
        Place();
        Opacity = 1;
        Activate();
        Search.Focus();
    }

    void Place()
    {
        var cursor = anchor;
        if (!Monitors.WorkAreaAt(cursor, out var work, out var bounds, out var scale)) return;
        var w = (int)Math.Round(ActualWidth * scale);
        var h = (int)Math.Round(ActualHeight * scale);
        var gap = (int)Math.Round(Gap * scale);
        // Which edge the taskbar is on: the side where the work area stops short of the monitor.
        int x, y;
        if (work.Left > bounds.Left) { x = work.Left + gap; y = cursor.Y - h / 2; }
        else if (work.Top > bounds.Top) { x = cursor.X - w / 2; y = work.Top + gap; }
        else if (work.Right < bounds.Right) { x = work.Right - w - gap; y = cursor.Y - h / 2; }
        else { x = cursor.X - w / 2; y = work.Bottom - h - gap; }
        x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - w));
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - h));
        Monitors.Move(new WindowInteropHelper(this).Handle, x, y);
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        var selected = RowList.SelectedItem as CaptureItemViewModel ?? model.Latest;
        switch (e.Key)
        {
            case Key.Escape:
                Hide();
                e.Handled = true;
                break;
            case Key.Down or Key.Up when model.Rows.Count > 0:
                var next = RowList.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
                RowList.SelectedIndex = Math.Clamp(next, -1, model.Rows.Count - 1);
                if (RowList.SelectedItem is { } item) RowList.ScrollIntoView(item);
                e.Handled = true;
                break;
            case Key.Enter when selected is not null:
                selected.CopyAiPasteCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.C when Keyboard.Modifiers == ModifierKeys.Control && selected is not null && Search.SelectionLength == 0:
                selected.CopyImageCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    void OnNoticeAction(object sender, RoutedEventArgs e)
    {
        Hide();
        model.Notice?.Action?.Invoke();
    }
}

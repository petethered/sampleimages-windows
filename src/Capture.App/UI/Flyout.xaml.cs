using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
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
    /// <summary>Watches the mouse button after focus moved away mid-click: a drag may be on its way here.</summary>
    DispatcherTimer? buttonWatch;
    Monitors.Point anchor;

    public Flyout(FlyoutViewModel model)
    {
        InitializeComponent();
        this.model = model;
        DataContext = model;
        Deactivated += (_, _) => OnDeactivated();
        DragEnter += OnDragOver;
        DragOver += OnDragOver;
        // DragLeave also fires when moving between child elements: hide only when the pointer has left.
        DragLeave += (_, e) =>
        {
            var p = e.GetPosition(this);
            if (p.X <= 0 || p.Y <= 0 || p.X >= ActualWidth || p.Y >= ActualHeight) DropOverlay.Visibility = Visibility.Collapsed;
        };
        Drop += OnDrop;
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

    // --- Drops (BEHAVIOR.md §14) -----------------------------------------------------------------

    /// <summary>
    /// Dragging a file out of Explorer starts with a click there, which takes focus from the flyout.
    /// While that mouse button is held the flyout stays (it's topmost), so the drag can land on it;
    /// once the button is let go anywhere else, it closes as usual.
    /// </summary>
    void OnDeactivated()
    {
        if (!ButtonDown())
        {
            HideNow();
            return;
        }
        buttonWatch ??= new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Normal, (_, _) =>
        {
            if (ButtonDown()) return;
            buttonWatch!.Stop();
            if (!IsActive) HideNow();
        }, Dispatcher);
        buttonWatch.Start();
    }

    /// <summary>Either mouse button: Explorer also drags with the right one (Copy here / Move here).</summary>
    static bool ButtonDown() => ((Native.GetAsyncKeyState(0x01) | Native.GetAsyncKeyState(0x02)) & 0x8000) != 0;

    void HideNow()
    {
        buttonWatch?.Stop();
        DropOverlay.Visibility = Visibility.Collapsed;
        hiddenAt = DateTime.UtcNow;
        Hide();
    }

    /// <summary>Copy or link, never move: the source keeps its file.</summary>
    void OnDragOver(object sender, DragEventArgs e)
    {
        var ok = DropDataReader.MightAccept(e.Data);
        e.Effects = !ok ? DragDropEffects.None
            : e.AllowedEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy
            : e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : DragDropEffects.None;
        DropOverlay.Visibility = e.Effects == DragDropEffects.None ? Visibility.Collapsed : Visibility.Visible;
        e.Handled = true;
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        // Read now: a browser's data is only there during the drop.
        var entries = DropDataReader.Read(e.Data);
        e.Effects = e.AllowedEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : DragDropEffects.Link;
        e.Handled = true;
        HideNow();
        _ = model.DropAsync(entries);
    }

    void OnNoticeAction(object sender, RoutedEventArgs e)
    {
        Hide();
        model.Notice?.Action?.Invoke();
    }
}

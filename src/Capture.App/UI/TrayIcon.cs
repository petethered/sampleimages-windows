using System.ComponentModel;
using System.Windows.Controls;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Linq;
using H.NotifyIcon;
using CommunityToolkit.Mvvm.Input;

namespace Capture.App.UI;

/// <summary>
/// The tray icon: the app icon, with a badge for the app's state (BEHAVIOR.md §15).
/// Left click opens the flyout; right click gives Open, Settings…, Quit.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    readonly TaskbarIcon icon;
    readonly AppModel model;

    public TrayIcon(AppModel model, Action open, Action settings, Action quit)
    {
        this.model = model;
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = "Open", Command = new RelayCommand(open) });
        menu.Items.Add(new MenuItem { Header = "Settings…", Command = new RelayCommand(settings) });
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "Quit", Command = new RelayCommand(quit) });
        icon = new TaskbarIcon
        {
            ContextMenu = menu,
            NoLeftClickDelay = true,
            LeftClickCommand = new RelayCommand(open),
        };
        Refresh();
        icon.ForceCreate(enablesEfficiencyMode: false);
        model.PropertyChanged += OnModelChanged;
    }

    /// <summary>Glyphs from Segoe Fluent Icons.</summary>
    public static string Glyph(TrayState state) => state switch
    {
        TrayState.Paused => "",    // Pause
        TrayState.Warning => "",   // Warning
        TrayState.Uploading => "", // Upload
        _ => "",                   // Camera
    };

    /// <summary>
    /// One installed icon font: Segoe Fluent Icons (Windows 11), else Segoe MDL2 Assets (Windows 10).
    /// GDI+, which draws the generated icon, takes a single family name, not a fallback list.
    /// </summary>
    public static string GlyphFont() => glyphFont.Value;

    // Listing every installed font is slow, and the icon is rebuilt on every state change: look once.
    static readonly Lazy<string> glyphFont = new(() =>
        Fonts.SystemFontFamilies.Any(f => f.Source == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets");

    /// <summary>The badge fill: near-black, with a white ring so it reads on light and dark taskbars.</summary>
    static readonly Color BadgeFill = Color.FromRgb(0x1F, 0x1F, 0x1F);

    /// <summary>
    /// The icon image: the app icon (AppIconArt), faded while paused, with a small dark badge carrying the
    /// state's glyph in the bottom-right corner unless idle. Drawn with WPF (H.NotifyIcon's generated
    /// icons came out blank), 32 px, which Windows scales per DPI. The badge has a white ring so it reads on
    /// both light and dark taskbars.
    /// </summary>
    public static System.Drawing.Icon IconFor(TrayState state)
    {
        const int size = 32;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            AppIconArt.Draw(dc, size, state == TrayState.Paused ? 0.45 : 1);
            if (state != TrayState.Idle)
            {
                var centre = new Point(24.5, 24.5);
                dc.DrawEllipse(new SolidColorBrush(BadgeFill), new Pen(Brushes.White, 1.5), centre, 7, 7);
                var text = new FormattedText(Glyph(state), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(GlyphFont()), 9, Brushes.White, 1.0);
                dc.DrawText(text, new Point(centre.X - text.Width / 2, centre.Y - text.Height / 2));
            }
        }
        using var png = new MemoryStream(AppIconArt.Png(visual, size));
        using var gdi = new System.Drawing.Bitmap(png);
        var handle = gdi.GetHicon();
        try { return (System.Drawing.Icon)System.Drawing.Icon.FromHandle(handle).Clone(); }
        finally { DestroyIcon(handle); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool DestroyIcon(nint handle);

    public static string Tooltip(TrayState state) => state switch
    {
        TrayState.Paused => "SampleImages: paused",
        TrayState.Warning => "SampleImages: needs attention",
        TrayState.Uploading => "SampleImages: uploading",
        _ => "SampleImages",
    };

    void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppModel.TrayState)) Refresh();
    }

    void Refresh()
    {
        var state = model.TrayState;
        var old = icon.Icon;
        icon.Icon = IconFor(state);
        old?.Dispose();
        icon.ToolTipText = Tooltip(state);
    }

    public void Dispose()
    {
        model.PropertyChanged -= OnModelChanged;
        icon.Dispose();
    }
}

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
/// The tray icon: a Segoe Fluent glyph for the app's state (BEHAVIOR.md §15), white or black to
/// suit the taskbar. Left click opens the flyout; right click gives Open, Settings…, Quit.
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
        Theme.Changed += Refresh;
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
    public static string GlyphFont() =>
        Fonts.SystemFontFamilies.Any(f => f.Source == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    /// <summary>
    /// The icon image: the state's glyph, black on a light taskbar, white on a dark one. Drawn with
    /// WPF (H.NotifyIcon's generated icons came out blank), 32 px, which Windows scales per DPI.
    /// </summary>
    public static System.Drawing.Icon IconFor(TrayState state, bool lightTaskbar)
    {
        const int size = 32;
        var text = new FormattedText(Glyph(state), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(GlyphFont()), 26, lightTaskbar ? Brushes.Black : Brushes.White, 1.0);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawText(text, new Point((size - text.Width) / 2, (size - text.Height) / 2));
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var png = new MemoryStream();
        encoder.Save(png);
        png.Position = 0;
        using var gdi = new System.Drawing.Bitmap(png);
        var handle = gdi.GetHicon();
        try { return (System.Drawing.Icon)System.Drawing.Icon.FromHandle(handle).Clone(); }
        finally { DestroyIcon(handle); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool DestroyIcon(nint handle);

    public static string Tooltip(TrayState state) => state switch
    {
        TrayState.Paused => "Capture: paused",
        TrayState.Warning => "Capture: needs attention",
        TrayState.Uploading => "Capture: uploading",
        _ => "Capture",
    };

    void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppModel.TrayState)) Refresh();
    }

    void Refresh()
    {
        var state = model.TrayState;
        var old = icon.Icon;
        icon.Icon = IconFor(state, Theme.TaskbarLight);
        old?.Dispose();
        icon.ToolTipText = Tooltip(state);
    }

    public void Dispose()
    {
        model.PropertyChanged -= OnModelChanged;
        Theme.Changed -= Refresh;
        icon.Dispose();
    }
}

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Capture.App.UI;

public enum ThemeKind { Light, Dark, Contrast }

/// <summary>The colours a contrast theme sets (Aquatic, Desert, Dusk, Night sky, or the user's own).</summary>
public sealed record ContrastPalette(Color Window, Color WindowText, Color Highlight, Color HighlightText,
    Color HotTrack, Color GrayText, Color ButtonFace, Color ButtonText)
{
    public static ContrastPalette Current() => new(
        SystemColors.WindowColor, SystemColors.WindowTextColor, SystemColors.HighlightColor, SystemColors.HighlightTextColor,
        SystemColors.HotTrackColor, SystemColors.GrayTextColor, SystemColors.ControlColor, SystemColors.ControlTextColor);
}

/// <summary>
/// Follows Windows, live (DESIGN.md): light or dark from AppsUseLightTheme, and in a contrast theme only the theme's own
/// colours. Windows use colours as DynamicResource, so swapping the colour dictionary restyles open windows.
/// </summary>
public static partial class Theme
{
    const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    /// <summary>Forces a theme for a test run: light, dark or contrast (the contrast mapping with this PC's system colours).</summary>
    public const string ForceVariable = "CAPTURE_THEME";
    const string ColoursMarker = "ThemeColours";

    public static ThemeKind Current { get; private set; } = ThemeKind.Light;
    /// <summary>Raised on the UI thread after the colours change.</summary>
    public static event Action? Changed;

    public static ThemeKind Pick(bool highContrast, bool appsLight) =>
        highContrast ? ThemeKind.Contrast : appsLight ? ThemeKind.Light : ThemeKind.Dark;

    public static ThemeKind? Forced(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "light" => ThemeKind.Light,
        "dark" => ThemeKind.Dark,
        "contrast" => ThemeKind.Contrast,
        _ => null,
    };

    /// <summary>Only dark mode asks for a dark title bar; Windows draws contrast title bars in the theme's colours itself.</summary>
    public static bool DarkTitleBar(ThemeKind kind) => kind == ThemeKind.Dark;

    public static ThemeKind FromSystem() =>
        Forced(Environment.GetEnvironmentVariable(ForceVariable)) ?? Pick(SystemParameters.HighContrast, ReadFlag("AppsUseLightTheme"));

    /// <summary>The colour keys of Colors.Light.xaml, mapped onto a contrast theme's system colours.</summary>
    public static ResourceDictionary ContrastColors(ContrastPalette p)
    {
        var map = new Dictionary<string, Color>
        {
            ["Surface"] = p.Window,
            ["SurfaceBorder"] = p.WindowText,
            ["Text"] = p.WindowText,
            ["TextSecondary"] = p.WindowText,
            ["TextDisabled"] = p.GrayText,
            ["Ok"] = p.WindowText,
            ["Busy"] = p.WindowText,
            ["Problem"] = p.WindowText,
            ["Control"] = p.ButtonFace,
            ["ControlHover"] = p.ButtonFace,
            ["ControlBorder"] = p.ButtonText,
            ["ControlBorderHover"] = p.Highlight,
            ["Hairline"] = p.WindowText,
            ["HudBackground"] = p.Window,
            ["Accent"] = p.Highlight,
            ["AccentDisabled"] = p.Window,
            ["OnAccent"] = p.HighlightText,
            ["OnAccentDisabled"] = p.GrayText,
            ["AccentText"] = p.HotTrack,
            ["AccentWash"] = p.Window,
            ["Selected"] = p.Highlight,
            ["OnSelected"] = p.HighlightText,
            ["SegmentSelected"] = p.Highlight,
            ["OnSegmentSelected"] = p.HighlightText,
            ["RowSelected"] = p.Window,
            ["FocusRing"] = p.Highlight,
            ["Edge"] = p.WindowText,
            ["EdgeHover"] = p.Highlight,
            ["EdgeSelected"] = p.Highlight,
            ["EdgeDisabled"] = p.GrayText,
        };
        var colours = new ResourceDictionary();
        foreach (var (key, colour) in map)
        {
            var brush = new SolidColorBrush(colour);
            brush.Freeze();
            colours[key] = brush;
        }
        return colours;
    }

    static ResourceDictionary Colours(ThemeKind kind) => kind == ThemeKind.Contrast
        ? ContrastColors(ContrastPalette.Current())
        : new ResourceDictionary { Source = new Uri($"pack://application:,,,/Capture;component/UI/Colors.{kind}.xaml") };

    public static void Apply(Application app)
    {
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Capture;component/UI/Tokens.xaml") });
        Use(app.Resources, FromSystem());
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle or UserPreferenceCategory.Color or UserPreferenceCategory.Accessibility)
                app.Dispatcher.BeginInvoke(() => Refresh(app));
        };
        // WPF updates SystemParameters and SystemColors on its own; refresh after it so a contrast theme's colours are current.
        SystemParameters.StaticPropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SystemParameters.HighContrast)) app.Dispatcher.BeginInvoke(() => Refresh(app));
        };
    }

    static void Refresh(Application app) => Use(app.Resources, FromSystem());

    /// <summary>Puts this theme's colours into the resources, replacing the previous theme's.</summary>
    public static void Use(ResourceDictionary resources, ThemeKind kind)
    {
        var next = Colours(kind);
        next[ColoursMarker] = kind;
        var previous = resources.MergedDictionaries.FirstOrDefault(d => d.Contains(ColoursMarker));
        if (previous is not null) resources.MergedDictionaries.Remove(previous);
        resources.MergedDictionaries.Add(next);
        Current = kind;
        Changed?.Invoke();
    }

    /// <summary>Keeps a window's title bar dark in dark mode, now and after a theme change.</summary>
    public static void FollowTitleBar(Window window)
    {
        void Paint() => SetDarkTitleBar(window, DarkTitleBar(Current));
        window.SourceInitialized += (_, _) => Paint();
        Changed += Paint;
        window.Closed += (_, _) => Changed -= Paint;
    }

    static void SetDarkTitleBar(Window window, bool dark)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        int on = dark ? 1 : 0;
        DwmSetWindowAttribute(handle, ImmersiveDarkMode, ref on, sizeof(int));
    }

    const int ImmersiveDarkMode = 20; // DWMWA_USE_IMMERSIVE_DARK_MODE, Windows 10 20H1 and later

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    static bool ReadFlag(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Personalize);
        return key?.GetValue(name) is not int value || value != 0;
    }
}

using System.Windows;
using Microsoft.Win32;

namespace Capture.App.UI;

/// <summary>Follows the system light/dark setting, live (DESIGN.md).</summary>
public static class Theme
{
    const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    static ResourceDictionary? current;

    /// <summary>Apps in light mode (AppsUseLightTheme).</summary>
    public static bool AppsLight => ReadFlag("AppsUseLightTheme");

    /// <summary>The taskbar in light mode (SystemUsesLightTheme): the tray glyph's colour follows this.</summary>
    public static bool TaskbarLight => ReadFlag("SystemUsesLightTheme");

    public static event Action? Changed;

    public static void Apply(Application app)
    {
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Capture;component/UI/Tokens.xaml") });
        Swap(app);
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle or UserPreferenceCategory.Color)
                app.Dispatcher.BeginInvoke(() => { Swap(app); Changed?.Invoke(); });
        };
    }

    static void Swap(Application app)
    {
        var next = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/Capture;component/UI/Colors.{(AppsLight ? "Light" : "Dark")}.xaml"),
        };
        if (current is not null) app.Resources.MergedDictionaries.Remove(current);
        app.Resources.MergedDictionaries.Add(next);
        current = next;
    }

    static bool ReadFlag(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Personalize);
        return key?.GetValue(name) is not int value || value != 0;
    }
}

using System.Globalization;
using System.Windows.Data;

namespace Capture.App.UI;

/// <summary>The window title: "SampleImages Settings — Account".</summary>
public sealed class SettingsTitle : IValueConverter
{
    public static SettingsTitle Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => $"SampleImages Settings — {value}";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

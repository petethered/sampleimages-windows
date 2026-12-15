using System.Globalization;
using System.Windows;
using System.Windows.Data;
using Capture.App.ViewModels;

namespace Capture.App.UI;

/// <summary>Null (or an empty string) → Collapsed; anything else → Visible. Parameter "invert" flips it.</summary>
public sealed class NullToCollapsed : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var hasValue = value is not null && value is not string { Length: 0 } && value is not false;
        if (parameter is "invert") hasValue = !hasValue;
        return hasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A status tone → its theme brush (Ok, Busy, Problem).</summary>
public sealed class ToneToBrush : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Application.Current?.TryFindResource(value is StatusTone tone ? tone.ToString() : "TextSecondary");

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

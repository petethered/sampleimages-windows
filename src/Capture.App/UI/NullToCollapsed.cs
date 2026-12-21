using System.Globalization;
using System.Windows;
using System.Windows.Data;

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

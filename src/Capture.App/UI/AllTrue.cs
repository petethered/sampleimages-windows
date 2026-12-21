using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Capture.App.UI;

/// <summary>
/// Visible when every bound value is true. With parameter "second-false", the second value must be
/// false instead (the signed-out pane: on the Account tab and not signed in).
/// </summary>
public sealed class AllTrue : IMultiValueConverter
{
    public static AllTrue Instance { get; } = new();

    public object Convert(object?[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        var flags = values.Select(v => v is true).ToArray();
        if (parameter is "second-false" && flags.Length > 1) flags[1] = !flags[1];
        return flags.All(f => f) ? Visibility.Visible : Visibility.Collapsed;
    }

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

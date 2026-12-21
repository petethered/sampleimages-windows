using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Capture.App.UI;

/// <summary>An enum value equals the parameter (by name) → Visible, else Collapsed.</summary>
public sealed class EnumVisible : IValueConverter
{
    public static EnumVisible Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value?.ToString() == parameter as string ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

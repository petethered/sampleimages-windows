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

/// <summary>An enum value equals the parameter (by name) → true; setting true picks that value.</summary>
public sealed class EnumEquals : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value?.ToString() == parameter as string;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true && parameter is string name ? Enum.Parse(targetType, name) : Binding.DoNothing;
}

/// <summary>The window title: "SampleImages Settings — Account".</summary>
public sealed class SettingsTitle : IValueConverter
{
    public static SettingsTitle Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => $"SampleImages Settings — {value}";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>An enum value equals the parameter (by name) → Visible, else Collapsed.</summary>
public sealed class EnumVisible : IValueConverter
{
    public static EnumVisible Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value?.ToString() == parameter as string ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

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

using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Wheelhouse.Core;

namespace Wheelhouse.Views.Cutout;

/// Binds a group of radio buttons to one enum value: checked when the bound value equals the
/// button's parameter, and checking a button sets the value (the Mac's segmented pickers).
public sealed class ChoiceConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Equals(value, parameter);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? parameter : Binding.DoNothing;
}

/// Visible when the bound value equals the parameter (or, with "!" in front of a parameter of the
/// form "!Name", when it doesn't). Used to show the controls for the chosen mode or format.
public sealed class ChoiceVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool invert = parameter is string text && text.StartsWith('!');
        object? expected = invert ? ((string)parameter!)[1..] : parameter;
        bool match = expected is string name && value is Enum ? value.ToString() == name : Equals(value, expected);
        return match != invert ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// Visible for true; with the parameter "!", visible for false.
public sealed class FlagVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        (value is true) != (parameter as string == "!") ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// Multiplies by the parameter (a fraction shown as a percentage slider: 0.15 ↔ 15).
public sealed class ScaleConverter : IValueConverter
{
    static double Factor(object? parameter) =>
        double.TryParse(parameter as string, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && f != 0 ? f : 1;

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is double d ? Math.Round(d * Factor(parameter), 6) : 0.0;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is double d ? d / Factor(parameter) : Binding.DoNothing;
}

/// A design colour as a WPF brush (for swatches).
public sealed class ColorBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is RGBAColor c ? ToBrush(c) : Brushes.Transparent;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;

    public static SolidColorBrush ToBrush(RGBAColor c)
    {
        var brush = new SolidColorBrush(ToColor(c));
        brush.Freeze();
        return brush;
    }

    public static Color ToColor(RGBAColor c) =>
        Color.FromArgb((byte)RGBAColor.Byte(c.Alpha), (byte)RGBAColor.Byte(c.Red), (byte)RGBAColor.Byte(c.Green), (byte)RGBAColor.Byte(c.Blue));
}

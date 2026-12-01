using System.Collections.Concurrent;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Wheelhouse.Core;
using Wheelhouse.Editor.Panels;
using MediaColor = System.Windows.Media.Color;
using MediaFontFamily = System.Windows.Media.FontFamily;

namespace Wheelhouse.Controls;

/// Colour conversions between the model's <see cref="RGBAColor"/> and WPF.
public static class ColorBridge
{
    public static MediaColor ToMediaColor(this RGBAColor color) =>
        MediaColor.FromArgb((byte)RGBAColor.Byte(color.Alpha), (byte)RGBAColor.Byte(color.Red),
                            (byte)RGBAColor.Byte(color.Green), (byte)RGBAColor.Byte(color.Blue));

    public static RGBAColor ToRgba(this MediaColor color) =>
        new(color.R / 255.0, color.G / 255.0, color.B / 255.0, color.A / 255.0);

    /// A frozen brush of <paramref name="color"/>.
    public static SolidColorBrush Brush(RGBAColor color)
    {
        var brush = new SolidColorBrush(color.ToMediaColor());
        brush.Freeze();
        return brush;
    }
}

/// RGBAColor → SolidColorBrush (the colour as it is, alpha included).
public sealed class ColorToBrushConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is RGBAColor color ? ColorBridge.Brush(color) : null;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// RGBAColor → "#4E88CA".
public sealed class HexConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is RGBAColor color ? ColorText.Hex(color) : "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// True → Collapsed, false → Visible (the inverse of BooleanToVisibilityConverter).
public sealed class CollapsedWhenTrueConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// Text with "\n" line breaks (as stored, like the Mac) ↔ "\r\n" (what a Windows text box types).
public sealed class LineBreakConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        (value as string ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        (value as string ?? "").Replace("\r\n", "\n", StringComparison.Ordinal);
}

/// Null → Visible, anything else → Collapsed (placeholders shown until a picture arrives).
public sealed class VisibleWhenNullConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is null ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// CSS weight (100…900) → FontWeight.
public sealed class CssWeightConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int weight ? FontWeight.FromOpenTypeWeight(Math.Clamp(weight, 1, 999)) : FontWeights.Normal;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// True → Italic, false → Normal.
public sealed class ItalicConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? FontStyles.Italic : FontStyles.Normal;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// ElementKind → its icon character (<see cref="Glyphs.For(ElementKind)"/>).
public sealed class KindGlyphConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is ElementKind kind ? Glyphs.For(kind) : Glyphs.Shape;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// True when the bound value equals the parameter; checking an option gives back the parameter
/// (two-way radio-style choices).
public sealed class ChoiceConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Equals(value, parameter);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? parameter : Binding.DoNothing;
}

/// Installed font families as WPF font families, and whether each is a symbol font (Wingdings and
/// friends), whose names the font picker shows in the interface font with a sample beside them.
///
/// WPF only lists fonts installed for everyone (in Windows\Fonts), but since Windows 10 1809 a
/// font can also be installed just for one user, into <see cref="UserFontFolder"/>; Wheelhouse's
/// renderer finds those through DirectWrite. A family WPF doesn't know is loaded from that folder,
/// so the font picker and the in-place text editor show the same face the canvas draws.
public static class FontFamilies
{
    static readonly ConcurrentDictionary<string, MediaFontFamily> Families = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, bool> Symbols = new(StringComparer.OrdinalIgnoreCase);
    static readonly Lazy<HashSet<string>> SystemNames = new(LoadSystemNames);
    static readonly Lazy<Dictionary<string, MediaFontFamily>> UserFamilies = new(LoadUserFamilies);

    /// Where Windows installs fonts for the current user only.
    public static string UserFontFolder =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts");

    /// The WPF font family for <paramref name="name"/>: the installed family, or the per-user one
    /// with that name when only the current user has it.
    public static MediaFontFamily For(string name) => Families.GetOrAdd(name, Resolve);

    static MediaFontFamily Resolve(string name)
    {
        if (!SystemNames.Value.Contains(name) && UserFamilies.Value.TryGetValue(name, out var userFamily)) return userFamily;
        return new MediaFontFamily(name);
    }

    /// Every name (in every language) of the fonts WPF can see by name.
    static HashSet<string> LoadSystemNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var family in Fonts.SystemFontFamilies)
        {
            foreach (var familyName in family.FamilyNames.Values) names.Add(familyName);
        }
        return names;
    }

    /// The families in the per-user font folder, by every one of their names.
    static Dictionary<string, MediaFontFamily> LoadUserFamilies()
    {
        var families = new Dictionary<string, MediaFontFamily>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!System.IO.Directory.Exists(UserFontFolder)) return families;
            var folder = new Uri(UserFontFolder.TrimEnd('\\') + "\\");
            foreach (var family in Fonts.GetFontFamilies(folder))
            {
                foreach (var familyName in family.FamilyNames.Values)
                {
                    families.TryAdd(familyName, new MediaFontFamily(folder, "./#" + familyName));
                }
            }
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or UriFormatException or ArgumentException)
        {
            // Without the folder, per-user fonts show in the closest installed font.
        }
        return families;
    }

    public static bool IsSymbolFont(string name) => Symbols.GetOrAdd(name, n =>
    {
        try
        {
            var typeface = new Typeface(For(n), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            return typeface.TryGetGlyphTypeface(out var glyphs) && glyphs.Symbol;
        }
        catch (Exception e) when (e is System.IO.IOException or UriFormatException or ArgumentException or NotSupportedException)
        {
            return false; // a damaged font file: show its name in its own (fallback) font
        }
    });
}

/// Family name → the font to show it in: its own typeface, or the interface font for symbol fonts.
public sealed class FontPreviewConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string { Length: > 0 } name) return DependencyProperty.UnsetValue;
        return FontFamilies.IsSymbolFont(name) ? DependencyProperty.UnsetValue : FontFamilies.For(name);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// Family name → the font itself (for the symbol sample).
public sealed class FontFamilyConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string { Length: > 0 } name ? FontFamilies.For(name) : DependencyProperty.UnsetValue;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// Family name → Visible for symbol fonts (their sample row), Collapsed otherwise.
public sealed class SymbolFontVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string { Length: > 0 } name && FontFamilies.IsSymbolFont(name) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

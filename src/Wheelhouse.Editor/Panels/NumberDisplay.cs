using System.Globalization;
using System.Text;
using Wheelhouse.Core;

namespace Wheelhouse.Editor.Panels;

/// How a number field shows and reads a value: decimals, a scale (100 for percentages), a suffix
/// and, for lengths, the design's unit.
///
/// Formatting follows the Mac's `.number.precision(.fractionLength(0...decimals))` (no trailing
/// zeros) but without grouping separators, so values are easy to select and retype. Reading is
/// forgiving, for typing and for voice dictation: the suffix is optional ("50" or "50%"), a typed
/// unit is converted to the field's unit ("10 mm" in a pixel field), both "." and "," work as the
/// decimal mark, and the Unicode minus sign is understood.
public sealed record NumberDisplay(int Decimals = 0, string Suffix = "", double Scale = 1, MeasurementUnit? Unit = null)
{
    /// Whole percentages of a 0…1 value ("85%"), as the Mac's opacity and crop sliders show them.
    public static NumberDisplay Percent { get; } = new(0, "%", 100);

    /// Degrees with one decimal ("12.5°").
    public static NumberDisplay Degrees { get; } = new(1, "°");

    /// Whole degrees ("45°"), as the Mac's effect direction and gradient angle sliders show them.
    public static NumberDisplay WholeDegrees { get; } = new(0, "°");

    /// A multiple with two decimals ("1.15×"), as the Mac's line height slider shows it.
    public static NumberDisplay Multiplier { get; } = new(2, "×");

    /// One decimal, the Mac's default slider readout (`formatNumber(value, precision: 1)`).
    public static NumberDisplay Number { get; } = new(1);

    /// Lengths in the design's unit, with the unit's usual decimals. The suffix is shown only when asked.
    public static NumberDisplay Length(MeasurementUnit unit, bool showSuffix = false) =>
        new(unit.Decimals(), showSuffix ? unit.Symbol() : "", 1, unit);

    /// The value as the field shows it, without the suffix ("1080", "12.5").
    public string Format(double value, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        double shown = value * Scale;
        if (!double.IsFinite(shown)) return "0";
        double rounded = Math.Round(shown, Math.Clamp(Decimals, 0, 15), MidpointRounding.AwayFromZero);
        if (rounded == 0) rounded = 0; // no "-0"
        var format = Decimals > 0 ? "0." + new string('#', Decimals) : "0";
        return rounded.ToString(format, culture);
    }

    /// The value with its suffix ("85%", "12.5°", "1.15×"; lengths get a space: "210 mm").
    public string FormatWithSuffix(double value, CultureInfo? culture = null)
    {
        var text = Format(value, culture);
        if (Suffix.Length == 0) return text;
        return char.IsLetter(Suffix[0]) ? $"{text} {Suffix}" : text + Suffix;
    }

    /// Reads typed text as a value in the field's own terms (a percentage field returns 0.5 for "50").
    /// Null when the text isn't a number this field understands.
    public double? Parse(string? text, CultureInfo? culture = null)
    {
        if (text is null) return null;
        culture ??= CultureInfo.CurrentCulture;
        var (number, unit) = Split(Normalize(text));
        if (number.Length == 0) return null;
        if (ParseNumber(number, culture) is not { } value) return null;

        if (unit.Length > 0 && !SuffixMatches(unit))
        {
            // A length typed in another unit ("10 mm" in a pixel field).
            if (Unit is not { } fieldUnit || UnitFromText(unit) is not { } typed) return null;
            value = fieldUnit.FromPixels(typed.ToPixels(value));
            return value;
        }
        return value / Scale;
    }

    /// <paramref name="value"/> moved by one step up (+1) or down (-1); Shift steps are ten times larger.
    public static double Stepped(double value, double step, int direction, bool large) =>
        value + Math.Sign(direction) * step * (large ? 10 : 1);

    bool SuffixMatches(string unit)
    {
        if (Suffix.Length > 0 && string.Equals(unit, Suffix, StringComparison.OrdinalIgnoreCase)) return true;
        return Suffix switch
        {
            "%" => unit is "%" or "percent" or "per cent",
            "°" => unit is "°" or "deg" or "degree" or "degrees",
            "×" => unit is "×" or "x" or "times",
            _ => Unit is { } fieldUnit && UnitFromText(unit) == fieldUnit,
        };
    }

    /// Units people type or dictate after a length.
    static MeasurementUnit? UnitFromText(string unit) => unit switch
    {
        "px" or "pixel" or "pixels" => MeasurementUnit.Px,
        "mm" or "millimetre" or "millimetres" or "millimeter" or "millimeters" => MeasurementUnit.Mm,
        "cm" or "centimetre" or "centimetres" or "centimeter" or "centimeters" => MeasurementUnit.Cm,
        "in" or "inch" or "inches" or "\"" or "″" => MeasurementUnit.Inch,
        "pt" or "point" or "points" => MeasurementUnit.Pt,
        _ => null,
    };

    /// Unicode minus and dashes become "-", the spaces some cultures group digits with are removed.
    static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.Trim())
        {
            switch (c)
            {
                case '−' or '–' or '‒': builder.Append('-'); break;
                case ' ' or ' ' or ' ': break;
                default: builder.Append(c); break;
            }
        }
        return builder.ToString();
    }

    /// "12.5 mm" → ("12.5", "mm"); "-3°" → ("-3", "°").
    static (string Number, string Unit) Split(string text)
    {
        int end = 0;
        bool sawDigit = false;
        while (end < text.Length)
        {
            char c = text[end];
            if (char.IsAsciiDigit(c)) sawDigit = true;
            else if (!(c is '.' or ',' or '\'' or ' ' || (c is '-' or '+' && !sawDigit))) break;
            end++;
        }
        if (!sawDigit) return ("", "");
        return (text[..end].Replace(" ", "", StringComparison.Ordinal), text[end..].Trim().ToLowerInvariant());
    }

    /// Reads a number written with either "." or "," as the decimal mark. Group separators count only
    /// in proper groups of three ("1,080" is 1080 in English, "1.080" in German), so "1,5" is 1.5 everywhere.
    static double? ParseNumber(string number, CultureInfo culture)
    {
        var format = culture.NumberFormat;
        string group = format.NumberGroupSeparator, decimalMark = format.NumberDecimalSeparator;
        if (group.Length == 1 && IsGrouped(number, group[0], decimalMark) &&
            double.TryParse(number, NumberStyles.Float | NumberStyles.AllowThousands, culture, out var grouped))
        {
            return grouped;
        }
        if (double.TryParse(number, NumberStyles.Float, culture, out var plain)) return plain;
        // The other decimal mark ("1.5" on a German system, "1,5" on an English one).
        var swapped = number.Replace(',', '.');
        if (swapped.Count(c => c == '.') <= 1 &&
            double.TryParse(swapped, NumberStyles.Float, CultureInfo.InvariantCulture, out var other))
        {
            return other;
        }
        return null;
    }

    /// "1,080" or "-12,345.5": digits in groups of three separated by <paramref name="group"/>.
    static bool IsGrouped(string number, char group, string decimalMark)
    {
        var body = number.TrimStart('-', '+');
        int point = decimalMark.Length > 0 ? body.IndexOf(decimalMark, StringComparison.Ordinal) : -1;
        var whole = point >= 0 ? body[..point] : body;
        var parts = whole.Split(group);
        if (parts.Length < 2) return false;
        if (parts[0].Length is < 1 or > 3 || !parts[0].All(char.IsAsciiDigit)) return false;
        return parts.Skip(1).All(p => p.Length == 3 && p.All(char.IsAsciiDigit));
    }
}

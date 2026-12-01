using Wheelhouse.Core;

namespace Wheelhouse.Editor.Panels;

/// A colour as hue (0…360°), saturation and value (0…1), plus alpha: the coordinates of the colour
/// picker's saturation/value square and hue slider.
public readonly record struct HsvColor(double Hue, double Saturation, double Value, double Alpha = 1)
{
    /// The HSV form of <paramref name="color"/>. Greys and black have no hue of their own, so
    /// <paramref name="hueForGrey"/> (the picker's current hue) is kept for them instead of jumping to red.
    public static HsvColor FromRgb(RGBAColor color, double hueForGrey = 0)
    {
        double r = color.Red, g = color.Green, b = color.Blue;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;
        double saturation = max > 0 ? delta / max : 0;
        double hue = hueForGrey;
        if (delta > 1e-9)
        {
            if (max == r) hue = 60 * ((g - b) / delta % 6);
            else if (max == g) hue = 60 * ((b - r) / delta + 2);
            else hue = 60 * ((r - g) / delta + 4);
            if (hue < 0) hue += 360;
        }
        return new HsvColor(hue, saturation, max, color.Alpha);
    }

    public RGBAColor ToRgb()
    {
        double h = (Hue % 360 + 360) % 360 / 60;
        double s = Math.Clamp(Saturation, 0, 1), v = Math.Clamp(Value, 0, 1);
        double c = v * s;
        double x = c * (1 - Math.Abs(h % 2 - 1));
        double m = v - c;
        var (r, g, b) = (int)h switch
        {
            0 => (c, x, 0.0),
            1 => (x, c, 0.0),
            2 => (0.0, c, x),
            3 => (0.0, x, c),
            4 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return new RGBAColor(r + m, g + m, b + m, Alpha);
    }

    public HsvColor WithHue(double hue) => this with { Hue = Math.Clamp(hue, 0, 360) };
    public HsvColor WithSaturationValue(double saturation, double value) =>
        this with { Saturation = Math.Clamp(saturation, 0, 1), Value = Math.Clamp(value, 0, 1) };
    public HsvColor WithAlpha(double alpha) => this with { Alpha = Math.Clamp(alpha, 0, 1) };
}

/// Colours as text: hex codes (as the Mac's colour rows show them) and plain-language names for
/// Narrator and voice control.
public static class ColorText
{
    /// "#4E88CA" (upper case, like the Mac's colour rows; alpha not included).
    public static string Hex(RGBAColor color) => color.HexString.ToUpperInvariant();

    /// "#4E88CA", or "#4E88CA80" when the colour is partly transparent.
    public static string HexWithAlpha(RGBAColor color) =>
        color.Alpha >= 1 ? Hex(color) : $"{Hex(color)}{RGBAColor.Byte(color.Alpha):X2}";

    /// Reads "#4E88CA", "4e88ca", "#4E8" or "#4E88CA80" (spaces are ignored, so dictated codes work).
    /// A code without alpha keeps <paramref name="alpha"/>. Null when it isn't a hex colour.
    public static RGBAColor? ParseHex(string? text, double alpha = 1)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var compact = new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (compact.StartsWith("hash", StringComparison.OrdinalIgnoreCase)) compact = compact[4..];
        var digits = compact.TrimStart('#');
        if (RGBAColor.FromHex(digits) is not { } color) return null;
        return digits.Length is 3 or 6 ? color.WithAlpha(alpha) : color;
    }

    /// "Colour #4E88CA, brand blue" — what a swatch is called for Narrator and voice control
    /// (the Mac labels swatches "Colour #4e88ca"; the name makes them easier to tell apart and say).
    public static string AccessibleName(RGBAColor color) => $"Colour {HexWithAlpha(color)}, {Describe(color)}";

    /// A rough plain-language name: "brand blue", "white", "light grey", "dark green", "pink"…
    public static string Describe(RGBAColor color)
    {
        if (color.Alpha <= 0) return "transparent";
        var opaque = color.WithAlpha(1);
        string name;
        if (opaque.SwatchKey == RGBAColor.BrandBlue.SwatchKey) name = "brand blue";
        else if (opaque.SwatchKey == RGBAColor.BrandOrange.SwatchKey) name = "brand orange";
        else name = HueName(HsvColor.FromRgb(opaque));
        return color.Alpha < 1 ? $"{name}, {Math.Round(color.Alpha * 100, MidpointRounding.AwayFromZero)}% opaque" : name;
    }

    static string HueName(HsvColor hsv)
    {
        double s = hsv.Saturation, v = hsv.Value, h = hsv.Hue;
        if (v < 0.1) return "black";
        if (s < 0.12 || (s < 0.25 && v < 0.3))
        {
            return v switch
            {
                > 0.96 => "white",
                > 0.75 => "light grey",
                > 0.4 => "grey",
                _ => "dark grey",
            };
        }
        string hue = h switch
        {
            < 12 or >= 345 => "red",
            < 40 => "orange",
            < 66 => "yellow",
            < 160 => "green",
            < 195 => "teal",
            < 255 => "blue",
            < 290 => "purple",
            _ => "pink",
        };
        if (hue is "orange" or "red" && v < 0.65 && s > 0.3) return v < 0.35 ? "dark brown" : "brown";
        if (v < 0.45) return $"dark {hue}";
        if (s < 0.45 && v > 0.8) return $"light {hue}";
        return hue;
    }
}

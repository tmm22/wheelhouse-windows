using System.Globalization;

namespace Wheelhouse.Core;

/// An sRGB colour with straight (non-premultiplied) alpha. Components are 0…1 (clamped).
public readonly struct RGBAColor : IEquatable<RGBAColor>
{
    public double Red { get; }
    public double Green { get; }
    public double Blue { get; }
    public double Alpha { get; }

    public RGBAColor(double red, double green, double blue, double alpha = 1)
    {
        Red = Clamp01(red);
        Green = Clamp01(green);
        Blue = Clamp01(blue);
        Alpha = Clamp01(alpha);
    }

    public static RGBAColor FromWhite(double white, double alpha = 1) => new(white, white, white, alpha);

    public static readonly RGBAColor Black = FromWhite(0);
    public static readonly RGBAColor White = FromWhite(1);
    public static readonly RGBAColor Clear = FromWhite(0, 0);

    /// Wheelie Mods brand blue, as used in the logo artwork.
    public static readonly RGBAColor BrandBlue = FromHex("#4e88ca")!.Value;
    /// Wheelie Mods brand orange, as used in the wheelchair mark.
    public static readonly RGBAColor BrandOrange = FromHex("#e35f41")!.Value;

    /// Parses <c>#rgb</c>, <c>#rgba</c>, <c>#rrggbb</c> and <c>#rrggbbaa</c> (the <c>#</c> is optional).
    public static RGBAColor? FromHex(string hex)
    {
        var s = hex.Trim();
        if (s.StartsWith('#')) s = s[1..];
        if (s.Length == 0 || !s.All(Uri.IsHexDigit)) return null;
        if (s.Length is 3 or 4) s = string.Concat(s.Select(c => new string(c, 2)));
        if (s.Length is not (6 or 8)) return null;
        if (!ulong.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) return null;
        if (s.Length == 6)
        {
            return new RGBAColor(((value >> 16) & 0xff) / 255.0, ((value >> 8) & 0xff) / 255.0, (value & 0xff) / 255.0);
        }
        return new RGBAColor(((value >> 24) & 0xff) / 255.0, ((value >> 16) & 0xff) / 255.0,
                             ((value >> 8) & 0xff) / 255.0, (value & 0xff) / 255.0);
    }

    /// <c>#rrggbb</c> in lower case (alpha is not included).
    public string HexString => $"#{Byte(Red):x2}{Byte(Green):x2}{Byte(Blue):x2}";

    /// Two colours are "the same swatch" when their 8-bit sRGB values match.
    public uint SwatchKey => (uint)Byte(Red) << 24 | (uint)Byte(Green) << 16 | (uint)Byte(Blue) << 8 | (uint)Byte(Alpha);

    public RGBAColor WithAlpha(double alpha) => new(Red, Green, Blue, alpha);

    /// This colour mixed toward white by <paramref name="amount"/> (0…1), keeping its alpha.
    public RGBAColor Lightened(double amount)
    {
        double a = Clamp01(amount);
        return new RGBAColor(Red + (1 - Red) * a, Green + (1 - Green) * a, Blue + (1 - Blue) * a, Alpha);
    }

    /// Relative luminance (WCAG), useful for choosing legible contrasting colours.
    public double Luminance
    {
        get
        {
            static double Lin(double c) => c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            return 0.2126 * Lin(Red) + 0.7152 * Lin(Green) + 0.0722 * Lin(Blue);
        }
    }

    /// 0…255 value of a 0…1 component, rounded half away from zero (like Swift's rounded()).
    public static int Byte(double v) => (int)Math.Round(Clamp01(v) * 255, MidpointRounding.AwayFromZero);

    static double Clamp01(double v) => double.IsNaN(v) ? 0 : Math.Min(Math.Max(v, 0), 1);

    public static bool operator ==(RGBAColor a, RGBAColor b) =>
        a.Red == b.Red && a.Green == b.Green && a.Blue == b.Blue && a.Alpha == b.Alpha;
    public static bool operator !=(RGBAColor a, RGBAColor b) => !(a == b);

    public bool Equals(RGBAColor other) => this == other;
    public override bool Equals(object? obj) => obj is RGBAColor c && this == c;
    public override int GetHashCode() => HashCode.Combine(Red, Green, Blue, Alpha);
    public override string ToString() => Alpha >= 1 ? HexString : $"{HexString}@{Alpha.ToString("0.###", CultureInfo.InvariantCulture)}";
}

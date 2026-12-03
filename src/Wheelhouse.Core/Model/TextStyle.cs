namespace Wheelhouse.Core;

// Canva-style text styling: effects (Shadow, Outline, Neon…) and gradient fills. A port of the Mac
// version's TextStyle.swift; the names, ranges, defaults and colours are the Mac's, so documents
// look the same on both.

/// The effect styles, in the order the inspector shows them.
public enum TextEffectStyle { Shadow, Lift, Glow, Echo, Outline, Background, Splice, Hollow, Glitch, Neon }

/// A setting shown in the inspector. <see cref="Size"/> is Glow's name for <see cref="Blur"/>.
public enum TextEffectControl { Offset, Direction, Blur, Size, Transparency, Intensity, Thickness, Roundness, Spread, Color, ColorPair }

public static class TextEffectStyleExtensions
{
    /// Every style, in the Mac's order.
    public static readonly IReadOnlyList<TextEffectStyle> AllCases = Enum.GetValues<TextEffectStyle>();

    public static string DisplayName(this TextEffectStyle style) => style switch
    {
        TextEffectStyle.Shadow => "Shadow",
        TextEffectStyle.Lift => "Lift",
        TextEffectStyle.Glow => "Glow",
        TextEffectStyle.Echo => "Echo",
        TextEffectStyle.Outline => "Outline",
        TextEffectStyle.Background => "Background",
        TextEffectStyle.Splice => "Splice",
        TextEffectStyle.Hollow => "Hollow",
        TextEffectStyle.Glitch => "Glitch",
        TextEffectStyle.Neon => "Neon",
        _ => style.ToString(),
    };

    /// One line for tooltips and screen readers.
    public static string Summary(this TextEffectStyle style) => style switch
    {
        TextEffectStyle.Shadow => "A copy of the text behind it, offset and optionally blurred",
        TextEffectStyle.Lift => "A soft shadow under the text, as if it floats above the page",
        TextEffectStyle.Glow => "A soft halo of colour around the letters",
        TextEffectStyle.Echo => "Two fading copies trailing behind the text",
        TextEffectStyle.Outline => "A line of colour around the letters",
        TextEffectStyle.Background => "A rounded box of colour behind each line",
        TextEffectStyle.Splice => "Outlined letters with a solid copy offset behind them",
        TextEffectStyle.Hollow => "Only the outline of the letters, see-through inside",
        TextEffectStyle.Glitch => "Two coloured copies split either side, like a glitchy screen",
        TextEffectStyle.Neon => "Bright letters glowing in the text colour",
        _ => "",
    };

    /// The settings this style uses, in the order the inspector shows them.
    public static IReadOnlyList<TextEffectControl> Controls(this TextEffectStyle style) => style switch
    {
        TextEffectStyle.Shadow => [TextEffectControl.Offset, TextEffectControl.Direction, TextEffectControl.Blur, TextEffectControl.Transparency, TextEffectControl.Color],
        TextEffectStyle.Lift => [TextEffectControl.Intensity],
        TextEffectStyle.Glow => [TextEffectControl.Size, TextEffectControl.Transparency, TextEffectControl.Color],
        TextEffectStyle.Echo => [TextEffectControl.Offset, TextEffectControl.Direction, TextEffectControl.Color],
        TextEffectStyle.Outline => [TextEffectControl.Thickness, TextEffectControl.Color],
        TextEffectStyle.Background => [TextEffectControl.Roundness, TextEffectControl.Spread, TextEffectControl.Transparency, TextEffectControl.Color],
        TextEffectStyle.Splice => [TextEffectControl.Thickness, TextEffectControl.Offset, TextEffectControl.Direction, TextEffectControl.Color],
        TextEffectStyle.Hollow => [TextEffectControl.Thickness],
        TextEffectStyle.Glitch => [TextEffectControl.Offset, TextEffectControl.Direction, TextEffectControl.ColorPair],
        TextEffectStyle.Neon => [TextEffectControl.Intensity],
        _ => [],
    };

    /// The name in <c>.wheelhouse</c> files ("shadow", "lift"…).
    public static string Raw(this TextEffectStyle style) => style.ToString().ToLowerInvariant();

    public static TextEffectStyle? FromRaw(string raw)
    {
        foreach (var style in AllCases)
        {
            if (style.Raw() == raw) return style;
        }
        return null;
    }
}

public static class TextEffectControlExtensions
{
    public static string DisplayName(this TextEffectControl control) => control switch
    {
        TextEffectControl.Offset => "Offset",
        TextEffectControl.Direction => "Direction",
        TextEffectControl.Blur => "Blur",
        TextEffectControl.Size => "Size",
        TextEffectControl.Transparency => "Transparency",
        TextEffectControl.Intensity => "Intensity",
        TextEffectControl.Thickness => "Thickness",
        TextEffectControl.Roundness => "Roundness",
        TextEffectControl.Spread => "Spread",
        TextEffectControl.Color => "Colour",
        TextEffectControl.ColorPair => "Colours",
        _ => control.ToString(),
    };

    /// The name used in coalescing keys ("offset", "colorPair"…), as on the Mac.
    public static string Raw(this TextEffectControl control) =>
        control == TextEffectControl.ColorPair ? "colorPair" : control.ToString().ToLowerInvariant();

    /// Whether the setting is a slider (the others are colours).
    public static bool IsSlider(this TextEffectControl control) => control is not (TextEffectControl.Color or TextEffectControl.ColorPair);

    /// Slider range: −180…180 for Direction, 0…100 for the rest (colours have none).
    public static (double Minimum, double Maximum) Range(this TextEffectControl control) =>
        control == TextEffectControl.Direction ? (-180, 180) : (0, 100);

    public static double Clamp(this TextEffectControl control, double value)
    {
        var (min, max) = control.Range();
        return double.IsNaN(value) ? min : Math.Clamp(value, min, max);
    }
}

/// A Canva-style text effect. A text box has at most one (Curve is separate and combines with any).
///
/// Every setting is stored, whichever style is chosen, so files stay simple; each style uses only
/// some of them (see <see cref="TextEffectStyleExtensions.Controls"/>). Sliders run 0…100 and
/// Direction −180…180, as in Canva. Distances scale with the font size, so effects keep their look
/// when text is resized.
public sealed record TextEffect
{
    public TextEffectStyle Style { get; set; }
    /// How far shadow, echo, splice and glitch copies sit from the text (0…100).
    public double Offset { get; set; } = 50;
    /// Which way those copies go, in degrees: 0 is right, 90 up, −90 down, ±180 left.
    public double Direction { get; set; } = -45;
    /// Shadow softness, or Glow's size (0…100).
    public double Blur { get; set; }
    /// 0 is solid, 100 invisible (shadow, glow and background).
    public double Transparency { get; set; }
    /// Strength of Lift and Neon (0…100).
    public double Intensity { get; set; } = 50;
    /// Line weight for Outline, Hollow and Splice (0…100).
    public double Thickness { get; set; } = 50;
    /// Background corners: 0 square, 100 fully rounded.
    public double Roundness { get; set; } = 50;
    /// How far the background reaches past the letters (0…100).
    public double Spread { get; set; } = 50;
    /// The effect's colour. Null uses the text colour (or gradient).
    public RGBAColor? Color { get; set; }
    /// Glitch's second colour.
    public RGBAColor? SecondColor { get; set; }

    public TextEffect() { }
    public TextEffect(TextEffectStyle style) { Style = style; }

    public TextEffect Copy() => this with { };

    /// The glitch colour pairs offered (Canva offers the same two).
    public static readonly IReadOnlyList<(string Name, RGBAColor First, RGBAColor Second)> GlitchPairs =
    [
        ("Cyan and pink", RGBAColor.FromHex("#00d9ff")!.Value, RGBAColor.FromHex("#ff2e93")!.Value),
        ("Blue and red", RGBAColor.FromHex("#2e5bff")!.Value, RGBAColor.FromHex("#ff2a2a")!.Value),
    ];

    static readonly RGBAColor NearBlack = RGBAColor.FromHex("#1d1d1f")!.Value;

    /// A style with its starting settings. Colours are picked to show up against <paramref name="textColor"/>.
    public static TextEffect Make(TextEffectStyle style, RGBAColor textColor)
    {
        bool lightText = textColor.Luminance > 0.5;
        return style switch
        {
            TextEffectStyle.Shadow => new(style) { Offset = 50, Direction = -45, Blur = 20, Transparency = 40, Color = RGBAColor.Black },
            TextEffectStyle.Lift => new(style) { Intensity = 50 },
            TextEffectStyle.Glow => new(style) { Blur = 50, Transparency = 20, Color = RGBAColor.FromHex("#ffd84d")!.Value },
            TextEffectStyle.Echo => new(style) { Offset = 50, Direction = -45 },
            TextEffectStyle.Outline => new(style) { Thickness = 50, Color = lightText ? NearBlack : RGBAColor.BrandOrange },
            TextEffectStyle.Background => new(style)
            {
                Transparency = 0, Roundness = 50, Spread = 50,
                Color = lightText ? NearBlack : RGBAColor.FromHex("#ffe45c")!.Value,
            },
            TextEffectStyle.Splice => new(style) { Offset = 50, Direction = -45, Thickness = 50, Color = RGBAColor.FromHex("#bfc7d1")!.Value },
            TextEffectStyle.Hollow => new(style) { Thickness = 50 },
            TextEffectStyle.Glitch => new(style) { Offset = 30, Direction = 0, Color = GlitchPairs[0].First, SecondColor = GlitchPairs[0].Second },
            _ => new(style) { Intensity = 50 }, // Neon
        };
    }

    /// Reads a setting by control (for generic sliders). Colours read as 0.
    public double Value(TextEffectControl control) => control switch
    {
        TextEffectControl.Offset => Offset,
        TextEffectControl.Direction => Direction,
        TextEffectControl.Blur or TextEffectControl.Size => Blur,
        TextEffectControl.Transparency => Transparency,
        TextEffectControl.Intensity => Intensity,
        TextEffectControl.Thickness => Thickness,
        TextEffectControl.Roundness => Roundness,
        TextEffectControl.Spread => Spread,
        _ => 0,
    };

    /// Sets a setting by control, kept within its range.
    public void SetValue(double value, TextEffectControl control)
    {
        double v = control.Clamp(value);
        switch (control)
        {
            case TextEffectControl.Offset: Offset = v; break;
            case TextEffectControl.Direction: Direction = v; break;
            case TextEffectControl.Blur or TextEffectControl.Size: Blur = v; break;
            case TextEffectControl.Transparency: Transparency = v; break;
            case TextEffectControl.Intensity: Intensity = v; break;
            case TextEffectControl.Thickness: Thickness = v; break;
            case TextEffectControl.Roundness: Roundness = v; break;
            case TextEffectControl.Spread: Spread = v; break;
        }
    }
}

/// A gradient fill for text: evenly spaced colours along a line at <see cref="Angle"/> across the letters.
public sealed record TextGradient
{
    public const int MaximumColors = 5;

    /// Two to five colours, first to last.
    public ValueList<RGBAColor> Colors { get; set; } = [];
    /// Degrees clockwise from left-to-right: 0 runs left to right, 90 top to bottom.
    public double Angle { get; set; }

    public TextGradient() { }
    public TextGradient(IEnumerable<RGBAColor> colors, double angle = 0)
    {
        Colors = new ValueList<RGBAColor>(colors);
        Angle = angle;
    }

    public TextGradient Copy() => this with { Colors = new ValueList<RGBAColor>(Colors) };

    /// A gradient starting from a text colour, ending in a colour that goes with it.
    public static TextGradient Starting(RGBAColor color)
    {
        var end = color.SwatchKey == RGBAColor.BrandOrange.SwatchKey ? RGBAColor.BrandBlue : RGBAColor.BrandOrange;
        return new TextGradient([color.WithAlpha(1), end], 0);
    }

    /// Where the gradient starts and ends to cover <paramref name="box"/>.
    public (PointD Start, PointD End) Endpoints(RectD box)
    {
        double theta = Angle * Math.PI / 180;
        var d = new PointD(Math.Cos(theta), Math.Sin(theta));
        double half = (box.Width * Math.Abs(d.X) + box.Height * Math.Abs(d.Y)) / 2;
        var c = new PointD(box.MidX, box.MidY);
        return (new PointD(c.X - d.X * half, c.Y - d.Y * half), new PointD(c.X + d.X * half, c.Y + d.Y * half));
    }

    /// Stop positions, 0…1, evenly spaced.
    public IReadOnlyList<double> Locations =>
        Colors.Count > 1 ? Enumerable.Range(0, Colors.Count).Select(i => (double)i / (Colors.Count - 1)).ToArray() : [0];
}

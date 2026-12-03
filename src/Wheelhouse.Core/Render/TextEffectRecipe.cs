namespace Wheelhouse.Core;

/// What a text paint layer covers.
public enum TextLayerShapeKind
{
    /// The letters (with any underline or strikethrough).
    Glyphs,
    /// A box behind each line (see <see cref="TextLayerShape"/>).
    Background,
}

/// The letters, or a box behind each line reaching <see cref="PadX"/> / <see cref="PadY"/> past the
/// line's letters. <see cref="Roundness"/> (0…1) rounds the box's corners: 1 makes the short sides
/// fully round.
public readonly record struct TextLayerShape(TextLayerShapeKind Kind, double PadX = 0, double PadY = 0, double Roundness = 0)
{
    public static readonly TextLayerShape Glyphs = new(TextLayerShapeKind.Glyphs);

    public static TextLayerShape Background(double padX, double padY, double roundness) =>
        new(TextLayerShapeKind.Background, padX, padY, roundness);
}

public enum TextPaintKind
{
    /// The text colour, or its gradient.
    Text,
    /// A colour of its own.
    Color,
    /// The text colour (or gradient) mixed toward white (Neon's bright core).
    LightText,
}

/// What a layer is painted with, before the text's colour and gradient are known.
public readonly record struct TextPaint(TextPaintKind Kind, RGBAColor Color = default, double Amount = 0)
{
    public static readonly TextPaint Text = new(TextPaintKind.Text);
    public static TextPaint Of(RGBAColor color) => new(TextPaintKind.Color, color);
    public static TextPaint LightText(double amount) => new(TextPaintKind.LightText, Amount: amount);
}

/// One thing to paint for a text element. Text with an effect is drawn as a stack of these, bottom
/// first: copies of the letters (or a box behind them), each with its own paint, offset, blur and
/// opacity. The canvas, PNG/PDF export and SVG export all draw the same stack, and the Mac app uses
/// the same recipe (TextEffectRecipe.swift), so effects look the same everywhere.
public sealed record TextPaintLayer
{
    public TextLayerShape Shape { get; init; } = TextLayerShape.Glyphs;
    public TextPaint Paint { get; init; } = TextPaint.Text;
    /// Fill the shape.
    public bool Fill { get; init; } = true;
    /// When above 0, also stroke the shape's outline with round corners, this wide (half of it
    /// reaching outside the letters).
    public double StrokeWidth { get; init; }
    /// Where this copy sits relative to the text, in the element's space (y down).
    public PointD Offset { get; init; }
    /// Softness, in the same units as an element's drop-shadow blur (0 = sharp).
    public double Blur { get; init; }
    public double Opacity { get; init; } = 1;
    /// The text itself (which also carries the older outline setting).
    public bool IsText { get; init; }

    /// Plain text: the letters filled in the text colour.
    public static readonly TextPaintLayer PlainText = new() { IsText = true };

    /// Whether this is the text drawn plainly, so it can be drawn as real (selectable) text.
    public bool IsPlainText => this == PlainText;
}

/// Turns a text effect into the layers that draw it. All sizes are fractions of the font size; the
/// numbers are the Mac's.
public static class TextEffectRecipe
{
    /// Copy distance at Offset 100.
    const double MaxOffset = 0.2;
    /// Shadow blur at Blur 100.
    const double MaxShadowBlur = 0.3;
    /// How far an Outline reaches past the letters at Thickness 100.
    const double MaxOutline = 0.12;
    /// Hollow and Splice line weight: base + Thickness × this.
    const double HollowBase = 0.006;
    const double HollowPerThickness = 0.0006;

    public static IReadOnlyList<TextPaintLayer> Layers(TextContent text)
    {
        if (text.Effect is not { } e) return [TextPaintLayer.PlainText];
        double s = double.IsFinite(text.FontSize) ? Math.Max(0, text.FontSize) : 0;
        double theta = e.Direction * Math.PI / 180;
        PointD Shift(double distance) => new(Math.Cos(theta) * distance, -Math.Sin(theta) * distance);
        double distance = s * MaxOffset * (e.Offset / 100);
        double opacity = 1 - e.Transparency / 100;
        var effectPaint = e.Color is { } color ? TextPaint.Of(color) : TextPaint.Text;
        double hollowWidth = s * (HollowBase + HollowPerThickness * e.Thickness);
        var text0 = TextPaintLayer.PlainText;

        switch (e.Style)
        {
            case TextEffectStyle.Shadow:
                return [new() { Paint = effectPaint, Offset = Shift(distance), Blur = s * MaxShadowBlur * (e.Blur / 100), Opacity = opacity }, text0];
            case TextEffectStyle.Lift:
                {
                    double i = e.Intensity / 100;
                    return [new() { Paint = TextPaint.Of(RGBAColor.Black), Offset = new PointD(0, s * (0.02 + 0.04 * i)),
                                    Blur = s * (0.08 + 0.24 * i), Opacity = 0.15 + 0.55 * i }, text0];
                }
            case TextEffectStyle.Glow:
                {
                    double size = e.Blur / 100;
                    return [new() { Paint = effectPaint, StrokeWidth = s * (0.02 + 0.08 * size), Blur = s * (0.04 + 0.36 * size), Opacity = opacity }, text0];
                }
            case TextEffectStyle.Echo:
                return [new() { Paint = effectPaint, Offset = Shift(distance * 2), Opacity = 0.25 },
                        new() { Paint = effectPaint, Offset = Shift(distance), Opacity = 0.5 }, text0];
            case TextEffectStyle.Outline:
                {
                    double reach = s * MaxOutline * (e.Thickness / 100);
                    if (!(reach > 0)) return [text0];
                    return [new() { Paint = effectPaint, StrokeWidth = reach * 2 }, text0];
                }
            case TextEffectStyle.Background:
                {
                    double spread = e.Spread / 100;
                    return [new() { Shape = TextLayerShape.Background(s * (0.05 + 0.45 * spread), s * (0.02 + 0.18 * spread), e.Roundness / 100),
                                    Paint = effectPaint, Opacity = opacity }, text0];
                }
            case TextEffectStyle.Splice:
                return [new() { Paint = effectPaint, Offset = Shift(distance) },
                        new() { Fill = false, StrokeWidth = hollowWidth, IsText = true }];
            case TextEffectStyle.Hollow:
                return [new() { Fill = false, StrokeWidth = hollowWidth, IsText = true }];
            case TextEffectStyle.Glitch:
                {
                    var first = e.Color ?? TextEffect.GlitchPairs[0].First;
                    var second = e.SecondColor ?? TextEffect.GlitchPairs[0].Second;
                    return [new() { Paint = TextPaint.Of(first), Offset = Shift(-distance) },
                            new() { Paint = TextPaint.Of(second), Offset = Shift(distance) }, text0];
                }
            default: // Neon
                {
                    double i = e.Intensity / 100;
                    return [new() { StrokeWidth = s * (0.04 + 0.06 * i), Blur = s * (0.08 + 0.3 * i), Opacity = 0.6 + 0.4 * i },
                            new() { StrokeWidth = s * 0.02, Blur = s * 0.04 },
                            new() { Paint = TextPaint.LightText(0.6), IsText = true }];
                }
        }
    }

    /// How far the layers can paint past the letters' own box (for redraw and layer bounds):
    /// copies' offsets plus blur and stroke reach.
    public static double Outset(TextContent text)
    {
        double reach = 0;
        foreach (var layer in Layers(text))
        {
            double r = Math.Sqrt(layer.Offset.X * layer.Offset.X + layer.Offset.Y * layer.Offset.Y) + layer.Blur * 1.5 + layer.StrokeWidth / 2;
            if (layer.Shape.Kind == TextLayerShapeKind.Background) r += Math.Max(layer.Shape.PadX, layer.Shape.PadY);
            reach = Math.Max(reach, r);
        }
        return reach;
    }
}

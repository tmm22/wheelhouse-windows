using SkiaSharp;

namespace Wheelhouse.Core;

/// What a text layer is painted with, once the text's colour and gradient are known: one colour,
/// or a gradient across the letters.
public readonly record struct ResolvedTextPaint(RGBAColor Color, TextGradient? Gradient)
{
    public static ResolvedTextPaint Solid(RGBAColor color) => new(color, null);
    public static ResolvedTextPaint Of(TextGradient gradient) => new(default, gradient);

    /// A single colour standing in for the paint (blurred layers are one colour).
    public RGBAColor FirstColor => Gradient is { } g ? (g.Colors.Count > 0 ? g.Colors[0] : RGBAColor.Black) : Color;
}

// Drawing a text layout: the stack of paint layers its effect makes (TextEffectRecipe), bottom
// first, as the Mac's TextDrawing.swift does. Plain straight text in one colour is drawn exactly as
// before (and stays real text in PDFs); everything else is drawn from outlines.
public sealed partial class TextLayout
{
    /// The paint a layer uses for this text.
    public ResolvedTextPaint Resolve(TextPaint paint)
    {
        switch (paint.Kind)
        {
            case TextPaintKind.Color:
                return ResolvedTextPaint.Solid(paint.Color);
            case TextPaintKind.LightText:
                if (Content.Gradient is { } light)
                {
                    return ResolvedTextPaint.Of(new TextGradient(light.Colors.Select(c => c.Lightened(paint.Amount)), light.Angle));
                }
                return ResolvedTextPaint.Solid(Content.Color.Lightened(paint.Amount));
            default:
                return Content.Gradient is { } gradient ? ResolvedTextPaint.Of(gradient) : ResolvedTextPaint.Solid(Content.Color);
        }
    }

    /// The area a gradient spans: the letters' own (ink) box, or the layout box when there is no ink.
    public RectD GradientBox
    {
        get
        {
            var ink = data.Outline.Value.TightBounds;
            return ink.IsEmpty ? new RectD(0, 0, Size.Width, Size.Height) : ink.ToRectD();
        }
    }

    /// The outline a layer fills (before its offset): the letters or the background boxes, with any
    /// stroke merged in. Made once per layout and shared: don't change or dispose it.
    internal SKPath LayerShape(TextPaintLayer layer) =>
        data.Shape((layer.Shape, layer.StrokeWidth, layer.Fill), () => BuildShape(layer));

    SKPath BuildShape(TextPaintLayer layer)
    {
        var basePath = layer.Shape.Kind == TextLayerShapeKind.Background
            ? BackgroundPath(layer.Shape.PadX, layer.Shape.PadY, layer.Shape.Roundness)
            : new SKPath(data.Outline.Value);
        if (!(layer.StrokeWidth > 0)) return basePath;
        using var stroke = RoundStroke(layer.StrokeWidth);
        var stroked = stroke.GetFillPath(basePath) ?? new SKPath();
        if (!layer.Fill)
        {
            basePath.Dispose();
            return stroked;
        }
        var merged = basePath.Op(stroked, SKPathOp.Union);
        if (merged is null)
        {
            // Skia couldn't merge them: drawing both still fills the same area.
            using var builder = new SKPathBuilder(basePath);
            builder.AddPath(stroked, SKPathAddMode.Append);
            merged = builder.Detach();
        }
        basePath.Dispose();
        stroked.Dispose();
        return merged;
    }

    /// Draws into a canvas whose coordinates are the element's local box (y down).
    /// Glyphs are filled as outlines, like Core Graphics renders them on the Mac: the coverage is
    /// exact and identical on every OS (platform glyph rasterisers each thin or thicken text in their
    /// own way). Use <see cref="Draw(SKCanvas, bool)"/> with selectableText for PDF and other vector
    /// output, where text must stay text.
    public void Draw(SKCanvas canvas) => Draw(canvas, selectableText: false);

    /// Draws into a canvas whose coordinates are the element's local box (y down): every layer of
    /// the text's effect, bottom first. With <paramref name="selectableText"/>, plain straight text
    /// in one colour is drawn as text runs (PDF: real, searchable text with the font embedded);
    /// otherwise, and for effects, gradients and curves, glyphs are drawn as filled outlines.
    public void Draw(SKCanvas canvas, bool selectableText)
    {
        if (Content.DisplayText.Length == 0) return;
        foreach (var layer in TextEffectRecipe.Layers(Content)) Draw(canvas, layer, selectableText);
    }

    void Draw(SKCanvas canvas, TextPaintLayer layer, bool selectableText)
    {
        if (layer.IsPlainText && data.Arc is null && Content.Gradient is null)
        {
            DrawPlainText(canvas, selectableText);
            return;
        }
        var paint = Resolve(layer.Paint);
        var path = LayerShape(layer);
        float alpha = (float)Math.Clamp(layer.Opacity, 0, 1);
        if (layer.Blur > 0)
        {
            DrawBlurred(canvas, path, paint.FirstColor, layer.Offset, layer.Blur, alpha);
            return;
        }
        int save = canvas.Save();
        canvas.Translate((float)layer.Offset.X, (float)layer.Offset.Y);
        Fill(canvas, path, paint, alpha);
        bool textFill = layer.IsText && layer.Fill && !(layer.StrokeWidth > 0);
        if (textFill && data.Glyphs.Value.ColorGlyphs is { } colorGlyphs)
        {
            // Colour emoji have no outlines: they are drawn as text (turned onto the arc when curved).
            using var emoji = new SKPaint { IsAntialias = true, ColorF = WithAlpha(paint.FirstColor, alpha) };
            canvas.DrawText(colorGlyphs, 0, 0, emoji);
        }
        if (textFill && Content.Outline is { Width: > 0 } outline)
        {
            // The older outline setting: a stroke over the letters' edges.
            using var stroke = Renderer.StrokePaint(outline, alpha);
            canvas.DrawPath(data.Outline.Value, stroke);
        }
        canvas.RestoreToCount(save);
    }

    /// Fills <paramref name="path"/> with a colour or the gradient across the letters.
    void Fill(SKCanvas canvas, SKPath path, ResolvedTextPaint paint, float alpha)
    {
        if (path.IsEmpty) return;
        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        using var shader = paint.Gradient is { Colors.Count: >= 2 } g ? GradientShader(g) : null;
        if (shader is not null)
        {
            fill.Shader = shader;
            fill.ColorF = new SKColorF(0, 0, 0, alpha); // the paint's alpha fades the gradient
        }
        else
        {
            fill.ColorF = WithAlpha(paint.FirstColor, alpha);
        }
        canvas.DrawPath(path, fill);
    }

    /// The gradient across <see cref="GradientBox"/>, carrying on past its ends in the end colours.
    internal SKShader GradientShader(TextGradient gradient)
    {
        var (start, end) = gradient.Endpoints(GradientBox);
        return SKShader.CreateLinearGradient(start.ToSKPoint(), end.ToSKPoint(), gradient.Colors.Select(c => c.ToSKColorF()).ToArray(),
                                             SKColorSpace.CreateSrgb(), gradient.Locations.Select(l => (float)l).ToArray(),
                                             SKShaderTileMode.Clamp);
    }

    /// A soft one-colour silhouette of <paramref name="path"/> (shadows, glows): blurred like an
    /// element's drop shadow (the blur is in the same units), moved by <paramref name="offset"/>.
    static void DrawBlurred(SKCanvas canvas, SKPath path, RGBAColor color, PointD offset, double blur, float alpha)
    {
        if (path.IsEmpty) return;
        float sigma = (float)(blur * Renderer.ShadowSigmaPerBlur);
        int save = canvas.Save();
        canvas.Translate((float)offset.X, (float)offset.Y);
        using var filter = SKImageFilter.CreateBlur(sigma, sigma);
        using var layerPaint = new SKPaint { ImageFilter = filter };
        var bounds = path.Bounds;
        bounds.Inflate(1, 1);
        canvas.SaveLayer(bounds, layerPaint);
        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, ColorF = WithAlpha(color, alpha) };
        canvas.DrawPath(path, fill);
        canvas.RestoreToCount(save);
    }

    static SKColorF WithAlpha(RGBAColor color, float alpha)
    {
        var c = color.ToSKColorF();
        return new SKColorF(c.Red, c.Green, c.Blue, c.Alpha * alpha);
    }

    /// Straight text in one colour, as it has always been drawn: outlines (or text runs for
    /// selectable output), the older outline stroked over them, and underline/strikethrough.
    void DrawPlainText(SKCanvas canvas, bool selectableText)
    {
        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, ColorF = Content.Color.ToSKColorF() };
        // Core Text's negative stroke width: fill, then stroke the outlines (width in points).
        using var stroke = Content.Outline is { Width: > 0 } outline && Content.FontSize > 0
            ? new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = (float)outline.Width,
                StrokeJoin = SKStrokeJoin.Miter,
                StrokeCap = SKStrokeCap.Butt,
                StrokeMiter = 10,
                ColorF = outline.Color.ToSKColorF(),
            }
            : null;
        if (selectableText)
        {
            // Real text for the fill; the outline is drawn as a path so the text isn't emitted twice
            // (copying or searching a PDF would otherwise find every word doubled).
            var blobs = data.Blobs.Value;
            if (blobs.Fill is { } fillBlob) canvas.DrawText(fillBlob, 0, 0, fill);
            if (stroke is not null && data.Glyphs.Value.Outlines is { IsEmpty: false } outlines) canvas.DrawPath(outlines, stroke);
        }
        else
        {
            var glyphs = data.Glyphs.Value;
            if (!glyphs.Outlines.IsEmpty) canvas.DrawPath(glyphs.Outlines, fill);
            if (glyphs.ColorGlyphs is { } colorBlob) canvas.DrawText(colorBlob, 0, 0, fill);
            if (stroke is not null && !glyphs.Outlines.IsEmpty) canvas.DrawPath(glyphs.Outlines, stroke);
        }
        // Underline and strikethrough, in the text colour.
        if (data.Decorations.Length == 0) return;
        using var decorations = DecorationPath();
        canvas.DrawPath(decorations, fill);
    }
}

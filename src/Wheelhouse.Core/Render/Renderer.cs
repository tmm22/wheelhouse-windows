using System.Runtime.CompilerServices;
using SkiaSharp;

namespace Wheelhouse.Core;

public sealed record RenderOptions
{
    /// Longest side for decoded images (null = full resolution).
    public int? MaxImagePixelSize { get; init; }
    public bool DrawBackground { get; init; } = true;
    /// Elements not drawn (e.g. text currently being edited in place).
    public IReadOnlySet<Guid> SkippedElements { get; init; } = new HashSet<Guid>();
    public ImageStore ImageStore { get; init; } = ImageStore.Shared;
    /// Draw text as real text runs (PDF and other vector output: selectable, searchable text) rather
    /// than as filled glyph outlines (raster output; matches the Mac's rendering on every OS).
    public bool SelectableText { get; init; }
    /// For vector back ends that can only draw paths and images (XPS printing): elements with
    /// effects such back ends drop or get wrong — translucency, drop shadows, colour emoji — are
    /// drawn as an image at this many pixels per design unit; everything else stays vector.
    /// Null (the default) draws every element natively.
    public double? FlattenEffectsScale { get; init; }
    /// Empty frames show a grey placeholder (on the canvas and in previews, not in exports).
    public bool ShowsFramePlaceholders { get; init; }
}

/// Draws designs with SkiaSharp. The canvas, PNG/JPEG/PDF export, printing and thumbnails all use
/// this, so what you see while editing is exactly what gets exported.
///
/// Drawing follows the Mac renderer (Core Graphics) step for step: background, then each visible
/// element in its own group — opacity and drop shadow apply to the element as a whole — with its
/// rotation/flip transform, then its content (shape, text, image, vector or frame).
public static partial class Renderer
{
    static readonly RenderOptions DefaultOptions = new();

    /// Draws the whole design. The canvas's coordinates must be design coordinates, y down.
    public static void Draw(Design design, SKCanvas canvas, RenderOptions? options = null)
    {
        options ??= DefaultOptions;
        if (options.DrawBackground && design.Background is { } background)
        {
            using var paint = new SKPaint { Style = SKPaintStyle.Fill, ColorF = background.ToSKColorF() };
            canvas.DrawRect(design.Bounds.ToSKRect(), paint);
        }
        foreach (var element in design.Elements)
        {
            if (element.IsHidden || options.SkippedElements.Contains(element.Id)) continue;
            Draw(element, design.Assets, canvas, options);
        }
    }

    public static void Draw(Element element, IReadOnlyDictionary<Guid, byte[]> assets, SKCanvas canvas, RenderOptions? options = null)
    {
        options ??= DefaultOptions;
        double width = Math.Abs(element.Frame.Width), height = Math.Abs(element.Frame.Height);
        if (!(width > 0) || !(height > 0 || element.Kind == ElementKind.Shape)) return;
        double opacity = Math.Clamp(element.Opacity, 0, 1);
        if (opacity <= 0) return; // fully transparent: nothing (not even a shadow) is visible
        if (options.FlattenEffectsScale is { } flattenScale && NeedsFlattening(element))
        {
            DrawFlattened(element, assets, canvas, options, flattenScale);
            return;
        }

        // Core Graphics draws the element as a transparency layer composited with the global alpha and
        // shadow: first the layer's shadow, then the layer itself, each faded by the opacity (so a
        // translucent element shows its own shadow through it).
        float alpha = (float)opacity;
        // Layers only need to cover what the element draws (a full-canvas layer per element would be
        // slow on screen).
        SKRect? bounds = opacity < 1 || element.Shadow is not null ? LayerBounds(element) : null;
        if (element.Shadow is { } shadow) DrawShadow(element, shadow, alpha, bounds!.Value, assets, canvas, options);
        int saveCount = canvas.Save();
        try
        {
            if (opacity < 1)
            {
                using var layerPaint = new SKPaint { ColorF = new SKColorF(0, 0, 0, alpha) };
                canvas.SaveLayer(bounds!.Value, layerPaint);
            }
            canvas.Concat(element.Transform.ToSKMatrix());
            DrawContent(element, assets, canvas, options);
        }
        finally
        {
            canvas.RestoreToCount(saveCount);
        }
    }

    /// Whether <see cref="RenderOptions.FlattenEffectsScale"/> draws this element as an image:
    /// it is translucent, casts a shadow, is text with colour (emoji) glyphs, a gradient, or an
    /// effect with soft or see-through layers, or is a frame with a vignette or see-through parts.
    internal static bool NeedsFlattening(Element element) =>
        element.Opacity < 1 || element.Shadow is not null ||
        (element.Content is TextContent text &&
         (text.Gradient is not null || TextEffectRecipe.Layers(text).Any(l => l.Blur > 0 || l.Opacity < 1) ||
          new TextLayout(text, Math.Abs(element.Frame.Width)).HasColorGlyphs)) ||
        (element.Content is FrameContent frame && FrameDrawing.HasTranslucency(frame));

    /// Longest side of the image an element is flattened into; larger elements get a lower resolution.
    const int MaxFlattenedSide = 8192;

    /// Draws the element (shadow, opacity and all) into an image and places that image where the
    /// element would have drawn.
    static void DrawFlattened(Element element, IReadOnlyDictionary<Guid, byte[]> assets, SKCanvas canvas, RenderOptions options, double scale)
    {
        var bounds = LayerBounds(element);
        if (element.Shadow is { } shadow)
        {
            float reach = (float)(Math.Max(0, shadow.Blur * ShadowSigmaPerBlur) * 3 + 1);
            var shadowBounds = bounds;
            shadowBounds.Offset((float)shadow.OffsetX, (float)shadow.OffsetY);
            shadowBounds.Inflate(reach, reach);
            bounds.Union(shadowBounds);
        }
        // Only the part that can be seen (the canvas clip, e.g. the artboard) needs pixels.
        var visible = canvas.LocalClipBounds;
        if (!visible.IsEmpty)
        {
            if (!bounds.IntersectsWith(visible)) return;
            bounds.Intersect(visible);
        }
        if (bounds.IsEmpty) return;
        double pixelScale = Math.Min(scale, MaxFlattenedSide / Math.Max(bounds.Width, bounds.Height));
        int width = Math.Max(1, (int)Math.Ceiling(bounds.Width * pixelScale));
        int height = Math.Max(1, (int)Math.Ceiling(bounds.Height * pixelScale));
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb());
        using var surface = SKSurface.Create(info);
        if (surface is null) return;
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.Scale((float)(width / bounds.Width), (float)(height / bounds.Height));
        surface.Canvas.Translate(-bounds.Left, -bounds.Top);
        Draw(element, assets, surface.Canvas, options with { FlattenEffectsScale = null });
        using var image = surface.Snapshot();
        using var paint = new SKPaint { IsAntialias = true };
        canvas.DrawImage(image, bounds, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
    }

    /// Gaussian sigma for a Core Graphics shadow blur value (fitted to Core Graphics renders: its blur
    /// is about 2.13 × sigma).
    internal const double ShadowSigmaPerBlur = 0.47;

    /// The element's drop shadow (the shadow only; the element is drawn separately on top, so it stays
    /// vector — and its text stays text — in PDF output). Offset and blur are design units, y down:
    /// Skia maps image-filter parameters through the canvas matrix, so the shadow scales with zoom,
    /// 2× export and PDF exactly as the Mac converts them to device space.
    static void DrawShadow(Element element, Shadow shadow, float alpha, SKRect contentBounds, IReadOnlyDictionary<Guid, byte[]> assets,
                           SKCanvas canvas, RenderOptions options)
    {
        float sigma = (float)Math.Max(0, shadow.Blur * ShadowSigmaPerBlur);
        using var filter = SKImageFilter.CreateDropShadowOnly((float)shadow.OffsetX, (float)shadow.OffsetY, sigma, sigma,
                                                              shadow.Color.ToSKColor());
        using var paint = new SKPaint { ImageFilter = filter, ColorF = new SKColorF(0, 0, 0, alpha) };
        int save = canvas.SaveLayer(contentBounds, paint);
        canvas.Concat(element.Transform.ToSKMatrix());
        DrawContent(element, assets, canvas, options);
        canvas.RestoreToCount(save);
    }

    /// Conservative bounds (design coordinates) of everything <paramref name="element"/> draws, its
    /// shadow aside: for copying it as a picture, and for showing parts that hang off the artboard.
    public static RectD DrawnBounds(Element element)
    {
        var b = LayerBounds(element);
        return new RectD(b.Left, b.Top, b.Width, b.Height);
    }

    /// Conservative bounds (design coordinates) of everything an element's content can draw: its box,
    /// stroke outsets (miter joins included), text that overflows its box, outlines and decorations,
    /// and a frame's outside border and accents.
    static SKRect LayerBounds(Element element)
    {
        var size = element.Frame.Size;
        var local = new SKRect(0, 0, (float)size.Width, (float)size.Height);
        switch (element.Content)
        {
            case ShapeContent shape:
                {
                    var paths = ShapeGeometry.Paths(shape, size);
                    var b = paths.Body.Bounds;
                    if (paths.Head is { } head) b.Union(head.Bounds);
                    paths.Body.Dispose();
                    paths.Head?.Dispose();
                    if (shape.Stroke is { Width: > 0 } stroke) b.Inflate(StrokeOutset(stroke), StrokeOutset(stroke));
                    local.Union(b);
                    break;
                }
            case TextContent text:
                local.Union(new TextLayout(text, size.Width).InkBounds.ToSKRect());
                break;
            case VectorContent vector when vector.ViewBox.Width > 0 && vector.ViewBox.Height > 0:
                {
                    var vb = vector.ViewBox;
                    double sx = size.Width / vb.Width, sy = size.Height / vb.Height;
                    foreach (var path in vector.Paths)
                    {
                        var skPath = CachedPath(path.Data, path.FillRule);
                        if (skPath.IsEmpty) continue;
                        var b = skPath.Bounds;
                        if (path.Stroke is { Width: > 0 } stroke) b.Inflate(StrokeOutset(stroke), StrokeOutset(stroke));
                        local.Union(new SKRect((float)((b.Left - vb.MinX) * sx), (float)((b.Top - vb.MinY) * sy),
                                               (float)((b.Right - vb.MinX) * sx), (float)((b.Bottom - vb.MinY) * sy)).Standardized);
                    }
                    break;
                }
            case FrameContent frame:
                local.Union(FrameGeometry.LayoutFor(frame, size).VisualBounds.ToSKRect());
                break;
        }
        local.Inflate(2, 2); // antialiasing
        var mapped = new RectD(local.Left, local.Top, local.Width, local.Height).Applying(element.Transform);
        return mapped.ToSKRect();
    }

    /// How far a stroke can reach outside its path: half the width, or the miter length (limit 10).
    static float StrokeOutset(Stroke stroke) =>
        (float)(stroke.Join == StrokeJoin.Miter ? stroke.Width * 5 : stroke.Width * (stroke.EffectiveCap == StrokeCap.Square ? 0.75 : 0.5));

    /// Draws an element's content in its local box (origin top-left, y down) without transform or effects.
    public static void DrawContent(Element element, IReadOnlyDictionary<Guid, byte[]> assets, SKCanvas canvas, RenderOptions? options = null)
    {
        var size = element.Frame.Size;
        switch (element.Content)
        {
            case ShapeContent shape:
                DrawShape(shape, size, canvas);
                break;
            case TextContent text:
                new TextLayout(text, size.Width).Draw(canvas, (options ?? DefaultOptions).SelectableText);
                break;
            case ImageContent image:
                DrawImage(image, size, assets, canvas, options);
                break;
            case VectorContent vector:
                DrawVector(vector, size, canvas);
                break;
            case FrameContent frame:
                DrawFrame(frame, size, assets, canvas, options);
                break;
        }
    }

    /// A stroke paint configured like the Mac's Renderer.apply(_:to:) (miter limit 10, dashes from 0).
    internal static SKPaint StrokePaint(Stroke stroke, float opacity = 1)
    {
        var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)stroke.Width,
            StrokeMiter = 10,
            StrokeJoin = stroke.Join switch
            {
                StrokeJoin.Round => SKStrokeJoin.Round,
                StrokeJoin.Bevel => SKStrokeJoin.Bevel,
                _ => SKStrokeJoin.Miter,
            },
            StrokeCap = stroke.EffectiveCap switch
            {
                StrokeCap.Round => SKStrokeCap.Round,
                StrokeCap.Square => SKStrokeCap.Square,
                _ => SKStrokeCap.Butt,
            },
            ColorF = WithOpacity(stroke.Color, opacity),
        };
        var pattern = stroke.DashPattern;
        if (pattern.Length > 0 && pattern.Any(v => v > 0) && pattern.All(v => v >= 0))
        {
            // Skia needs an even count (Core Graphics repeats an odd pattern twice).
            var intervals = (pattern.Length % 2 == 0 ? pattern : [.. pattern, .. pattern]).Select(v => (float)v).ToArray();
            paint.PathEffect = SKPathEffect.CreateDash(intervals, 0);
        }
        return paint;
    }

    static SKColorF WithOpacity(RGBAColor color, float opacity)
    {
        var c = color.ToSKColorF();
        return new SKColorF(c.Red, c.Green, c.Blue, c.Alpha * opacity);
    }

    public static void DrawShape(ShapeContent shape, SizeD size, SKCanvas canvas)
    {
        var paths = ShapeGeometry.Paths(shape, size);
        try
        {
            if (!shape.ShapeKind.IsOpen() && shape.Fill is { } fill)
            {
                using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, ColorF = fill.ToSKColorF() };
                canvas.DrawPath(paths.Body, paint);
            }
            if (shape.Stroke is { Width: > 0 } stroke)
            {
                using (var paint = StrokePaint(stroke)) canvas.DrawPath(paths.Body, paint);
                if (paths.Head is { } head)
                {
                    using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, ColorF = stroke.Color.ToSKColorF() };
                    canvas.DrawPath(head, paint);
                }
            }
        }
        finally
        {
            paths.Body.Dispose();
            paths.Head?.Dispose();
        }
    }

    /// Skia paths for vector path data, built once per (immutable) PathData and fill rule.
    static readonly ConditionalWeakTable<PathData, SKPath>[] vectorPaths = [new(), new()];

    static SKPath CachedPath(PathData data, FillRule rule) =>
        vectorPaths[rule == FillRule.EvenOdd ? 1 : 0].GetValue(data, d =>
        {
            var path = d.ToSKPath(rule);
            _ = path.Bounds; // computed once here, so concurrent readers never race to fill it in
            return path;
        });

    public static void DrawVector(VectorContent vector, SizeD size, SKCanvas canvas)
    {
        var vb = vector.ViewBox;
        if (!(vb.Width > 0) || !(vb.Height > 0)) return;
        int save = canvas.Save();
        canvas.Scale((float)(size.Width / vb.Width), (float)(size.Height / vb.Height));
        canvas.Translate((float)-vb.MinX, (float)-vb.MinY);
        foreach (var path in vector.Paths)
        {
            var skPath = CachedPath(path.Data, path.FillRule);
            // Core Graphics' global alpha applies to the fill and the stroke separately.
            float opacity = (float)Math.Clamp(path.Opacity, 0, 1);
            if (path.Fill is { } fill)
            {
                using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, ColorF = WithOpacity(fill, opacity) };
                canvas.DrawPath(skPath, paint);
            }
            if (path.Stroke is { Width: > 0 } stroke)
            {
                using var paint = StrokePaint(stroke, opacity);
                canvas.DrawPath(skPath, paint);
            }
        }
        canvas.RestoreToCount(save);
    }

    public static void DrawImage(ImageContent image, SizeD size, IReadOnlyDictionary<Guid, byte[]> assets, SKCanvas canvas,
                                 RenderOptions? options = null)
    {
        options ??= DefaultOptions;
        var box = new SKRect(0, 0, (float)size.Width, (float)size.Height);
        var picture = options.ImageStore.Image(image, assets, options.MaxImagePixelSize);
        if (picture is null)
        {
            // Missing asset: draw a placeholder so the element stays visible and selectable.
            using var placeholder = new SKPaint { Style = SKPaintStyle.Fill, ColorF = RGBAColor.FromWhite(0.85).ToSKColorF() };
            canvas.DrawRect(box, placeholder);
            return;
        }
        int save = canvas.Save();
        if (image.CornerRadius > 0)
        {
            double r = Math.Min(image.CornerRadius, Math.Min(size.Width, size.Height) / 2);
            using var builder = new SKPathBuilder();
            ShapeGeometry.AddRoundedRect(builder, new RectD(0, 0, size.Width, size.Height), r);
            using var clip = builder.Detach();
            canvas.ClipPath(clip, SKClipOperation.Intersect, true);
        }
        else
        {
            canvas.ClipRect(box, SKClipOperation.Intersect, true);
        }
        var crop = image.Crop;
        var full = new SKRect((float)(-crop.MinX / crop.Width * size.Width), (float)(-crop.MinY / crop.Height * size.Height), 0, 0);
        full.Right = full.Left + (float)(size.Width / crop.Width);
        full.Bottom = full.Top + (float)(size.Height / crop.Height);
        using (var paint = new SKPaint { IsAntialias = true })
            canvas.DrawImage(picture, full, Sampling(canvas, picture, full), paint);
        canvas.RestoreToCount(save);
    }

    /// High-quality sampling like Core Graphics' .high interpolation: mipmapped bilinear when the image
    /// is shrunk on screen, Mitchell cubic when it is enlarged.
    static SKSamplingOptions Sampling(SKCanvas canvas, SKImage image, SKRect destination)
    {
        var m = canvas.TotalMatrix;
        double scaleX = Math.Sqrt(m.ScaleX * m.ScaleX + m.SkewY * m.SkewY) * destination.Width / image.Width;
        double scaleY = Math.Sqrt(m.SkewX * m.SkewX + m.ScaleY * m.ScaleY) * destination.Height / image.Height;
        return Math.Min(scaleX, scaleY) >= 1
            ? new SKSamplingOptions(SKCubicResampler.Mitchell)
            : new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
    }

    // MARK: - Raster output

    /// Largest image side <see cref="MakeImage"/> will render.
    public const int MaxImageSide = 20_000;

    /// Renders <paramref name="region"/> (design coordinates; default = whole artboard) at
    /// <paramref name="scale"/> pixels per design unit. Null if too large (over 20,000 px a side).
    /// The image is sRGB, premultiplied RGBA. Empty frames show their placeholder only when
    /// <paramref name="showsFramePlaceholders"/> is set (previews, never exports).
    public static SKImage? MakeImage(Design design, RectD? region = null, double scale = 1, bool transparent = false,
                                     IReadOnlySet<Guid>? onlyElements = null, int? maxImagePixelSize = null,
                                     bool showsFramePlaceholders = false)
    {
        var area = (region ?? design.Bounds).Integral;
        if (area.IsNull || !(area.Width > 0) || !(area.Height > 0)) return null;
        int width = Math.Max(1, (int)Math.Round(area.Width * scale, MidpointRounding.AwayFromZero));
        int height = Math.Max(1, (int)Math.Round(area.Height * scale, MidpointRounding.AwayFromZero));
        if (width > MaxImageSide || height > MaxImageSide) return null;
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb());
        using var surface = SKSurface.Create(info);
        if (surface is null) return null;
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        canvas.Scale((float)(width / area.Width), (float)(height / area.Height));
        canvas.Translate((float)-area.X, (float)-area.Y);
        Draw(Filtered(design, transparent, onlyElements), canvas,
             new RenderOptions { MaxImagePixelSize = maxImagePixelSize, ShowsFramePlaceholders = showsFramePlaceholders });
        canvas.Flush();
        return surface.Snapshot();
    }

    /// The design with only the requested elements and (optionally) no background. Shares the
    /// elements and assets: drawing never modifies them.
    static Design Filtered(Design design, bool transparent, IReadOnlySet<Guid>? onlyElements)
    {
        if (!transparent && onlyElements is null) return design;
        return design with
        {
            Background = transparent ? null : design.Background,
            Elements = onlyElements is null ? design.Elements : new ValueList<Element>(design.Elements.Where(e => onlyElements.Contains(e.Id))),
        };
    }

    /// Vector PDF (text stays selectable). Page size follows the design's physical size (96 px = 1 in).
    public static byte[]? MakePdf(Design design, RectD? region = null, bool transparent = false,
                                  IReadOnlySet<Guid>? onlyElements = null)
    {
        var area = region ?? design.Bounds;
        if (area.IsNull || !(area.Width > 0) || !(area.Height > 0)) return null;
        const float pointsPerPixel = 72f / 96f;
        using var stream = new MemoryStream();
        var metadata = new SKDocumentPdfMetadata
        {
            Creator = "Wheelhouse",
            Producer = "Wheelhouse",
            Title = "",
            RasterDpi = 300,
            EncodingQuality = 95,
            Creation = DateTime.Now,
            Modified = DateTime.Now,
        };
        using (var document = SKDocument.CreatePdf(stream, metadata))
        {
            if (document is null) return null;
            var canvas = document.BeginPage((float)(area.Width * pointsPerPixel), (float)(area.Height * pointsPerPixel));
            canvas.Scale(pointsPerPixel, pointsPerPixel);
            canvas.Translate((float)-area.X, (float)-area.Y);
            canvas.ClipRect(area.ToSKRect());
            Draw(Filtered(design, transparent, onlyElements), canvas, new RenderOptions { SelectableText = true });
            document.EndPage();
            document.Close();
        }
        // Embed only the glyphs used (SkiaSharp embeds whole font files).
        return PdfFontSubsetter.Subset(stream.ToArray());
    }

    /// Small preview for galleries (fits within <paramref name="maxSide"/> pixels).
    public static SKImage? Thumbnail(Design design, double maxSide)
    {
        double longest = Math.Max(design.Size.Width, design.Size.Height);
        if (!(longest > 0)) return null;
        return MakeImage(design, scale: maxSide / longest, maxImagePixelSize: (int)(maxSide * 2), showsFramePlaceholders: true);
    }
}

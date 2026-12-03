using SkiaSharp;

namespace Wheelhouse.Core;

public static partial class Renderer
{
    /// Draws a frame in its local box: the mat, the photo (or fill, or placeholder) in the window,
    /// the vignette, details, the caption and the border, in that order (the Mac's drawFrame).
    public static void DrawFrame(FrameContent frame, SizeD size, IReadOnlyDictionary<Guid, byte[]> assets, SKCanvas canvas,
                                 RenderOptions? options = null)
    {
        options ??= DefaultOptions;
        var layout = FrameGeometry.LayoutFor(frame, size);

        if (layout.Mat is { } mat && frame.Mat is { } matStyle) FillPath(canvas, mat, matStyle.Color);

        int save = canvas.Save();
        canvas.ClipPath(layout.Window, SKClipOperation.Intersect, true);
        if (frame.Fill is { } fill)
        {
            using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, ColorF = fill.ToSKColorF() };
            canvas.DrawRect(layout.WindowFillRect.ToSKRect(), paint);
        }
        if (frame.Photo is { } photo)
        {
            if (options.ImageStore.Image(photo.ImageContent, assets, options.MaxImagePixelSize) is { } image)
            {
                DrawFramePhoto(image, photo, FrameGeometry.PhotoRect(photo, layout.WindowBox), canvas);
            }
            else
            {
                using var missing = new SKPaint { Style = SKPaintStyle.Fill, ColorF = RGBAColor.FromWhite(0.85).ToSKColorF() };
                canvas.DrawRect(layout.WindowBox.ToSKRect(), missing);
            }
        }
        else if (options.ShowsFramePlaceholders && frame.Fill is null)
        {
            DrawFramePlaceholder(layout.WindowBox, canvas);
        }
        if (frame.Vignette > 0) DrawVignette(frame.Vignette, layout.WindowBox, canvas);
        canvas.RestoreToCount(save);

        if (layout.Liner is { } liner && frame.Mat?.Liner is { } linerColor) FillPath(canvas, liner, linerColor);
        foreach (var detail in layout.Details) FillPath(canvas, detail.Path, detail.Color);
        if (frame.Mat?.Caption is { } caption && layout.CaptionBox is { } captionBox &&
            FrameDrawing.CaptionLayout(caption, captionBox) is { } captionLayout)
        {
            int captionSave = canvas.Save();
            canvas.Translate((float)captionLayout.Origin.X, (float)captionLayout.Origin.Y);
            captionLayout.Layout.Draw(canvas, options.SelectableText);
            canvas.RestoreToCount(captionSave);
        }
        if (layout.Border is { } border && frame.Border is { } borderStyle) FillPath(canvas, border, borderStyle.Color);
    }

    static void FillPath(SKCanvas canvas, SKPath path, RGBAColor color)
    {
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, ColorF = color.ToSKColorF() };
        canvas.DrawPath(path, paint);
    }

    /// Draws the photo into <paramref name="rect"/> (its whole shown rectangle), turned and mirrored as asked.
    public static void DrawFramePhoto(SKImage image, FramePhoto photo, RectD rect, SKCanvas canvas)
    {
        int save = canvas.Save();
        canvas.Translate((float)rect.MidX, (float)rect.MidY);
        canvas.Scale(photo.FlipX ? -1 : 1, photo.FlipY ? -1 : 1);
        canvas.RotateDegrees(photo.QuarterTurns * 90);
        bool turned = photo.QuarterTurns % 2 != 0;
        double w = turned ? rect.Height : rect.Width, h = turned ? rect.Width : rect.Height;
        var destination = new SKRect((float)(-w / 2), (float)(-h / 2), (float)(w / 2), (float)(h / 2));
        using (var paint = new SKPaint { IsAntialias = true })
            canvas.DrawImage(image, destination, Sampling(canvas, image, destination), paint);
        canvas.RestoreToCount(save);
    }

    /// Light grey with a picture symbol: an empty frame on the canvas.
    static void DrawFramePlaceholder(RectD box, SKCanvas canvas)
    {
        using (var paint = new SKPaint { Style = SKPaintStyle.Fill, ColorF = FrameDrawing.PlaceholderFill.ToSKColorF() })
            canvas.DrawRect(box.ToSKRect(), paint);
        using var icon = FrameDrawing.PlaceholderIcon(box);
        FillPath(canvas, icon, FrameDrawing.PlaceholderInk);
    }

    /// Darkens towards the edges of <paramref name="box"/> (an oval fade).
    static void DrawVignette(double strength, RectD box, SKCanvas canvas)
    {
        if (!(box.Width > 0 && box.Height > 0)) return;
        float alpha = (float)(strength / 100 * FrameDrawing.VignetteMaxAlpha);
        int save = canvas.Save();
        // A circle of radius 1 stretched over the box's corners (radius = half the diagonal per axis).
        canvas.Translate((float)box.MidX, (float)box.MidY);
        canvas.Scale((float)(box.Width / 2 * Math.Sqrt(2)), (float)(box.Height / 2 * Math.Sqrt(2)));
        using var shader = SKShader.CreateRadialGradient(SKPoint.Empty, 1, [new SKColorF(0, 0, 0, 0), new SKColorF(0, 0, 0, alpha)],
                                                         SKColorSpace.CreateSrgb(), [(float)FrameDrawing.VignetteStart, 1],
                                                         SKShaderTileMode.Clamp);
        using var paint = new SKPaint { IsAntialias = true, Shader = shader };
        canvas.DrawPaint(paint);
        canvas.RestoreToCount(save);
    }
}

/// Shared numbers and helpers for drawing frames (also used by SVG export).
public static class FrameDrawing
{
    public static readonly RGBAColor PlaceholderFill = RGBAColor.FromHex("#e3e7ec")!.Value;
    public static readonly RGBAColor PlaceholderInk = RGBAColor.FromHex("#a3adb8")!.Value;
    public const double VignetteStart = 0.55;
    public const double VignetteMaxAlpha = 0.75;

    /// A small picture symbol (a card with hills and a sun), centred in <paramref name="box"/>,
    /// filled with the even-odd rule. Caller disposes.
    public static SKPath PlaceholderIcon(RectD box)
    {
        double side = Math.Min(Math.Max(Math.Min(box.Width, box.Height) * 0.3, 10), 96);
        double w = side, h = side * 0.78;
        var card = new RectD(box.MidX - w / 2, box.MidY - h / 2, w, h);
        double line = side * 0.07;
        using var b = new SKPathBuilder { FillType = SKPathFillType.EvenOdd };
        ShapeGeometry.AddRoundedRect(b, card, side * 0.1);
        var inner = card.InsetBy(line, line);
        ShapeGeometry.AddRoundedRect(b, inner, side * 0.05);
        // Hills (filled) and the sun.
        b.MoveTo(new PointD(inner.MinX, inner.MaxY).ToSKPoint());
        b.LineTo(new PointD(inner.MinX + inner.Width * 0.36, inner.MinY + inner.Height * 0.42).ToSKPoint());
        b.LineTo(new PointD(inner.MinX + inner.Width * 0.58, inner.MinY + inner.Height * 0.7).ToSKPoint());
        b.LineTo(new PointD(inner.MinX + inner.Width * 0.72, inner.MinY + inner.Height * 0.55).ToSKPoint());
        b.LineTo(new PointD(inner.MaxX, inner.MaxY).ToSKPoint());
        b.Close();
        double sun = inner.Width * 0.13;
        ShapeGeometry.AddEllipse(b, new RectD(inner.MaxX - inner.Width * 0.3, inner.MinY + inner.Height * 0.16, sun, sun));
        return b.Detach();
    }

    /// Whether a frame draws anything see-through: a vignette, or a colour (or detail, such as tape or
    /// a browser's address bar) that isn't opaque. Printing to XPS flattens such frames into an image.
    public static bool HasTranslucency(FrameContent frame)
    {
        if (frame.Vignette > 0) return true;
        if (frame.Fill is { Alpha: < 1 } || frame.Border is { Color.Alpha: < 1 } || frame.Accent is { Color.Alpha: < 1 }) return true;
        if (frame.Mat is { } mat && (mat.Color.Alpha < 1 || mat.Liner is { Alpha: < 1 } || mat.Caption is { Color.Alpha: < 1 })) return true;
        return frame.Mat is not null && frame.Shape.Kind == FrameShapeKind.Browser;
    }

    /// The caption's text laid out to fit the band, and where its top-left goes.
    public static (TextLayout Layout, PointD Origin)? CaptionLayout(FrameCaption caption, RectD box)
    {
        var text = caption.Text.Trim();
        if (text.Length == 0 || !(box.Width > 1) || !(box.Height > 1)) return null;
        var content = new TextContent(text)
        {
            FontFamily = caption.FontFamily,
            PostScriptName = caption.PostScriptName,
            FontSize = box.Height * caption.Size / 100,
            Color = caption.Color,
            Alignment = TextAlignment.Center,
            LineHeight = 1,
        };
        // Shrink to fit the band's width on one line.
        var natural = TextLayout.NaturalSize(content);
        if (natural.Width > box.Width * 0.96) content.FontSize *= box.Width * 0.96 / natural.Width;
        var layout = new TextLayout(content, box.Width);
        return (layout, new PointD(box.MinX, box.MidY - layout.Size.Height / 2));
    }
}

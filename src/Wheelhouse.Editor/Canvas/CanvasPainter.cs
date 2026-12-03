using SkiaSharp;
using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// Colours of the canvas chrome. The Mac uses the brand blue for selection and the brand orange for
/// guides; on Windows the host passes the user's accent colour, light or dark mode, and high-contrast
/// colours when that is on.
public sealed record CanvasTheme
{
    /// #4E88CA, the Mac canvas's selection colour.
    public static readonly SKColor BrandBlue = new(78, 136, 202);
    /// The Mac's guide colour (brand orange).
    public static readonly SKColor BrandOrange = new(227, 94, 65);

    public static readonly CanvasTheme Light = new();
    public static readonly CanvasTheme Dark = new() { Pasteboard = new SKColor(33, 33, 33), IsDark = true };

    /// Selection outlines, handles and the marquee.
    public SKColor Accent { get; init; } = BrandBlue;
    /// Snapping guides.
    public SKColor Guide { get; init; } = BrandOrange;
    /// The area around the artboard.
    public SKColor Pasteboard { get; init; } = new(236, 237, 239);
    /// Dark squares of the transparency checkerboard (light squares are white).
    public SKColor Checker { get; init; } = new(219, 219, 219);
    /// Fill of handles.
    public SKColor HandleFill { get; init; } = SKColors.White;
    public bool IsDark { get; init; }
    /// Font for the measurement badge and tags (falls back to the system default).
    public string UiFontFamily { get; init; } = "Segoe UI";

    /// Light or dark pasteboard with the given accent colour.
    public static CanvasTheme For(bool dark, SKColor? accent = null)
    {
        var theme = dark ? Dark : Light;
        return accent is { } a ? theme with { Accent = a } : theme;
    }
}

/// Draws the canvas: the pasteboard, the artboard with its shadow (and a checkerboard behind
/// transparent designs), parts hanging off the artboard faded, the design itself through the shared
/// <see cref="Renderer"/> (skipping text being edited in place), and the overlays: busy images,
/// hover and selection outlines, handles, the rotate knob, snapping and spacing guides, the marquee, the drop
/// highlight and the measurement badge. A port of the Mac CanvasView's draw(_:).
///
/// Overlays are drawn in view units so lines stay one pixel wide at every zoom. The design is
/// recorded into pictures that are reused until it changes; while dragging, only the elements being
/// dragged (and those between them in the stack) are drawn afresh each frame.
public sealed class CanvasPainter : IDisposable
{
    /// Images are decoded at most this large on the canvas (the Mac's 3072).
    public const int MaxImagePixelSize = 3072;

    readonly CanvasController _controller;
    readonly DesignLayerCache _layers = new();
    /// Handle shadow: 1 down, blur 3, 30% black.
    readonly SKPaint _shadow = new()
    {
        Color = SKColors.Black.WithAlpha((byte)Math.Round(0.3 * 255)),
        MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3 * 0.47f),
        IsAntialias = true,
    };
    SKImage? _checker;
    SKTypeface? _typeface;
    string? _typefaceFamily;

    public CanvasPainter(CanvasController controller)
    {
        _controller = controller;
    }

    public CanvasTheme Theme { get; set; } = CanvasTheme.Light;

    /// Draws into a canvas whose units are device pixels, covering the view
    /// (<see cref="CanvasViewport.ViewSize"/> × <see cref="CanvasViewport.DeviceScale"/>).
    public void Paint(SKCanvas canvas)
    {
        var viewport = _controller.Viewport;
        var model = _controller.Model;
        // A photo dragged over a frame shows inside it.
        var design = _controller.DisplayedDesign;
        canvas.Clear(Theme.Pasteboard);
        int save = canvas.Save();
        canvas.Scale((float)viewport.DeviceScale);

        var art = viewport.ToView(design.Bounds);
        DrawArtboard(canvas, art, transparent: design.Background is null);

        IReadOnlySet<Guid> skipped = model.EditingTextId is { } editing ? new HashSet<Guid> { editing } : new HashSet<Guid>();
        // Empty frames show a placeholder on the canvas (never in exports).
        var options = new RenderOptions
        {
            MaxImagePixelSize = MaxImagePixelSize, DrawBackground = false, SkippedElements = skipped, ShowsFramePlaceholders = true,
        };
        canvas.Save();
        canvas.Concat(viewport.DesignToView.ToSKMatrix());
        var artDesign = design.Bounds.ToSKRect();

        // Parts hanging off the artboard are shown faintly so nothing gets lost.
        if (design.Elements.Any(e => !e.IsHidden && !design.Bounds.Contains(e.Kind == ElementKind.Frame ? Renderer.DrawnBounds(e) : e.BoundingBox)))
        {
            canvas.Save();
            canvas.ClipRect(artDesign, SKClipOperation.Difference);
            using var ghost = new SKPaint { Color = SKColors.Black.WithAlpha((byte)Math.Round(0.28 * 255)) };
            canvas.SaveLayer(ghost);
            _layers.Draw(canvas, design, _controller.LiveElementIds, options);
            canvas.Restore();
            canvas.Restore();
        }

        canvas.Save();
        canvas.ClipRect(artDesign);
        if (design.Background is { } background)
        {
            using var fill = new SKPaint { Style = SKPaintStyle.Fill, ColorF = background.ToSKColorF() };
            canvas.DrawRect(artDesign, fill);
        }
        _layers.Draw(canvas, design, _controller.LiveElementIds, options);
        canvas.Restore();
        canvas.Restore();

        DrawOverlays(canvas);
        canvas.RestoreToCount(save);
    }

    /// The canvas as an image at the viewport's size and device scale (tests, screenshots).
    public SKImage Snapshot()
    {
        var viewport = _controller.Viewport;
        int width = Math.Max(1, (int)Math.Ceiling(viewport.ViewSize.Width * viewport.DeviceScale));
        int height = Math.Max(1, (int)Math.Ceiling(viewport.ViewSize.Height * viewport.DeviceScale));
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul))
                            ?? throw new InvalidOperationException("Couldn't create a drawing surface.");
        Paint(surface.Canvas);
        return surface.Snapshot();
    }

    /// Forgets the cached design pictures (for example after fonts were installed).
    public void InvalidateCache() => _layers.Clear();

    // MARK: - Artboard

    void DrawArtboard(SKCanvas canvas, RectD art, bool transparent)
    {
        var rect = art.ToSKRect();
        // Soft shadow: 3 down, blur 18, 22% black (Core Graphics blur ≈ 2.13 × Gaussian sigma).
        using (var shadow = new SKPaint
        {
            Color = SKColors.Black.WithAlpha((byte)Math.Round(0.22 * 255)),
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 18 * 0.47f),
            IsAntialias = true,
        })
        {
            canvas.DrawRect(rect with { Top = rect.Top + 3, Bottom = rect.Bottom + 3 }, shadow);
        }
        using (var white = new SKPaint { Color = SKColors.White })
        {
            canvas.DrawRect(rect, white);
        }
        if (!transparent) return;
        // Checkerboard of 8-unit cells (on screen) anchored at the artboard's corner.
        _checker ??= MakeChecker(Theme.Checker);
        using var shader = _checker.ToShader(SKShaderTileMode.Repeat, SKShaderTileMode.Repeat, new SKSamplingOptions(SKFilterMode.Nearest),
                                             SKMatrix.CreateScaleTranslation(8, 8, rect.Left, rect.Top));
        using var paint = new SKPaint { Shader = shader };
        canvas.DrawRect(rect, paint);
    }

    static SKImage MakeChecker(SKColor dark)
    {
        using var bitmap = new SKBitmap(2, 2, SKColorType.Rgba8888, SKAlphaType.Premul);
        bitmap.SetPixel(0, 0, dark);
        bitmap.SetPixel(1, 1, dark);
        bitmap.SetPixel(1, 0, SKColors.White);
        bitmap.SetPixel(0, 1, SKColors.White);
        return SKImage.FromBitmap(bitmap);
    }

    // MARK: - Overlays

    void DrawOverlays(SKCanvas canvas)
    {
        var viewport = _controller.Viewport;
        var model = _controller.Model;
        var design = model.Design;
        var accent = Theme.Accent;
        var metrics = _controller.Metrics;
        var drag = _controller.DragKind;

        // Busy (background removal) overlay.
        foreach (var id in model.BusyElementIds)
        {
            if (design.FindElement(id) is not { } element) continue;
            using var veil = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(0.55 * 255)), IsAntialias = true };
            using var path = Polygon(ViewCorners(element));
            canvas.DrawPath(path, veil);
            DrawLabel(canvas, "Removing background…", viewport.ToView(element.Center), centered: true);
        }

        // Hover outline.
        if (_controller.HoverId is { } hover && !model.Selection.Contains(hover) && drag == CanvasDragKind.None &&
            design.FindElement(hover) is { } hovered)
        {
            StrokePolygon(canvas, ViewCorners(hovered), 1.5f, accent);
        }

        var selected = model.SelectedElements;
        foreach (var element in selected) StrokePolygon(canvas, ViewCorners(element), 1, accent);

        // Crop mode replaces the selection handles of the image being cropped, and adjust mode those
        // of the frame whose photo is being moved or zoomed.
        if (model.CroppingImage is { } cropping) DrawCrop(canvas, cropping, dragging: drag == CanvasDragKind.Crop);
        else if (model.AdjustingFrame is { } adjusting) DrawFrameAdjust(canvas, adjusting);

        if ((drag is CanvasDragKind.None or CanvasDragKind.Pending) && _controller.Chrome() is { } chrome)
        {
            if (chrome.IsGroup)
            {
                var bounds = Crisp(viewport.ToView(chrome.GroupBounds), 1);
                using var dashed = Stroke(accent, 1);
                using var dash = SKPathEffect.CreateDash([4, 3], 0);
                dashed.PathEffect = dash;
                canvas.DrawRect(bounds, dashed);
            }
            if (chrome.LockedElement is { } locked)
            {
                var top = new PointD(locked.Frame.Width / 2, 0).Applying(CanvasGeometry.BoxTransform(locked));
                DrawLabel(canvas, "Locked", viewport.ToView(top), centered: true, lockIcon: true);
            }
            foreach (var (handle, point) in chrome.Handles)
            {
                var p = viewport.ToView(point).ToSKPoint();
                if (handle.IsCorner()) DrawKnob(canvas, p, (float)metrics.CornerRadius);
                else DrawSideBar(canvas, p, (float)chrome.Angle, handle.Signs().X != 0, metrics);
            }
            if (chrome.RotateStem is { } stem && chrome.RotateKnob is { } knob)
            {
                DrawRotateHandle(canvas, viewport.ToView(stem).ToSKPoint(), viewport.ToView(knob).ToSKPoint(), metrics);
            }
        }

        // Snapping guides.
        if (_controller.Guides.Count > 0)
        {
            using var paint = Stroke(Theme.Guide, 1);
            var size = viewport.ViewSize;
            foreach (var guide in _controller.Guides)
            {
                if (guide.IsVertical)
                {
                    float x = CrispLine(viewport.ToView(new PointD(guide.Position, 0)).X, 1);
                    canvas.DrawLine(x, 0, x, (float)size.Height, paint);
                }
                else
                {
                    float y = CrispLine(viewport.ToView(new PointD(0, guide.Position)).Y, 1);
                    canvas.DrawLine(0, y, (float)size.Width, y, paint);
                }
            }
        }

        // Spacing: how far the moving selection is from its neighbours, and other gaps that match.
        if (_controller.Spacing.Count > 0)
        {
            using var paint = Stroke(Theme.Guide, 1);
            const float tick = 4;
            foreach (var measurement in _controller.Spacing)
            {
                var a = viewport.ToView(measurement.StartPoint);
                var b = viewport.ToView(measurement.EndPoint);
                if (measurement.IsHorizontal)
                {
                    float y = CrispLine(a.Y, 1), x1 = CrispLine(a.X, 1), x2 = CrispLine(b.X, 1);
                    canvas.DrawLine(x1, y, x2, y, paint);
                    canvas.DrawLine(x1, y - tick, x1, y + tick, paint);
                    canvas.DrawLine(x2, y - tick, x2, y + tick, paint);
                }
                else
                {
                    float x = CrispLine(a.X, 1), y1 = CrispLine(a.Y, 1), y2 = CrispLine(b.Y, 1);
                    canvas.DrawLine(x, y1, x, y2, paint);
                    canvas.DrawLine(x - tick, y1, x + tick, y1, paint);
                    canvas.DrawLine(x - tick, y2, x + tick, y2, paint);
                }
            }
            foreach (var measurement in _controller.Spacing)
            {
                DrawLabel(canvas, _controller.SpacingLabel(measurement), viewport.ToView(measurement.MidPoint), centered: true);
            }
        }

        if (_controller.MarqueeRect is { } marquee)
        {
            var rect = Crisp(viewport.ToView(marquee), 1);
            using var fill = new SKPaint { Color = accent.WithAlpha((byte)Math.Round(0.12 * 255)) };
            canvas.DrawRect(rect, fill);
            using var stroke = Stroke(accent, 1);
            canvas.DrawRect(rect, stroke);
        }

        if (_controller.FrameDropTargetId is { } target && design.FindElement(target) is { Content: FrameContent targetFrame } frameElement)
        {
            // The frame's window, outlined, with a hint.
            var layout = FrameGeometry.LayoutFor(targetFrame, frameElement.Frame.Size);
            canvas.Save();
            canvas.Concat(frameElement.Transform.Concat(viewport.DesignToView).ToSKMatrix());
            using (var outline = Stroke(accent, 3 * (float)viewport.OnePixel)) canvas.DrawPath(layout.Window, outline);
            canvas.Restore();
            DrawLabel(canvas, targetFrame.Photo is null ? "Drop to put in frame" : "Drop to replace photo",
                      viewport.ToView(frameElement.Center), centered: true);
        }
        else if (_controller.DropHighlight)
        {
            var art = viewport.ToView(design.Bounds).InsetBy(1.5, 1.5);
            using var stroke = Stroke(accent, 3);
            if (!art.IsNull) canvas.DrawRect(art.ToSKRect(), stroke);
        }

        if (_controller.Badge is { } badge) DrawLabel(canvas, badge.Text, badge.ViewPoint, centered: false);
    }

    // MARK: - Crop mode

    /// The whole picture faded outside the crop, its dashed outline and round corner handles (to
    /// scale it), and the crop with corner brackets and edge bars, plus a rule-of-thirds grid while
    /// dragging. The Mac's drawCrop.
    void DrawCrop(SKCanvas canvas, Element element, bool dragging)
    {
        if (CropGeometry.Layout(element) is not { } layout) return;
        var viewport = _controller.Viewport;
        var model = _controller.Model;
        var metrics = _controller.Metrics;
        var accent = Theme.Accent;
        var crop = layout.Crop;
        var full = layout.Image;
        float px = (float)viewport.OnePixel;
        var designToView = viewport.DesignToView.ToSKMatrix();
        var boxToView = CanvasGeometry.BoxTransform(element).Concat(viewport.DesignToView).ToSKMatrix();

        // The whole picture, faded, outside the crop.
        var ghost = element.Copy();
        var center = CropGeometry.ToDesign(new PointD(full.MidX, full.MidY), element);
        ghost.Frame = new RectD(center.X - full.Width / 2, center.Y - full.Height / 2, full.Width, full.Height);
        if (ghost.Content is ImageContent ghostImage)
        {
            ghostImage.Crop = RectD.Unit;
            ghostImage.CornerRadius = 0;
        }
        ghost.Shadow = null;
        ghost.Opacity = 1;
        canvas.Save();
        canvas.Concat(designToView);
        using (var hole = Polygon(element.Corners)) canvas.ClipPath(hole, SKClipOperation.Difference, antialias: true);
        using (var fade = new SKPaint { Color = SKColors.Black.WithAlpha((byte)Math.Round(0.45 * 255)) })
        {
            canvas.SaveLayer(ghost.BoundingBox.InsetBy(-2, -2).ToSKRect(), fade);
            Renderer.Draw(ghost, model.Design.Assets, canvas, new RenderOptions { MaxImagePixelSize = MaxImagePixelSize });
            canvas.Restore();
        }
        canvas.Restore();

        // Outline of the whole picture, and the crop, in the element's own (rotated) space.
        canvas.Save();
        canvas.Concat(boxToView);
        using (var dashed = Stroke(accent, px))
        {
            using var dash = SKPathEffect.CreateDash([4 * px, 3 * px], 0);
            dashed.PathEffect = dash;
            canvas.DrawRect(full.ToSKRect(), dashed);
        }
        using (var outline = Stroke(accent, 1.5f * px))
        {
            canvas.DrawRect(crop.ToSKRect(), outline);
        }
        if (dragging)
        {
            using var grid = Stroke(Theme.HandleFill.WithAlpha((byte)Math.Round(0.8 * 255)), px);
            for (int i = 1; i <= 2; i++)
            {
                float x = (float)(crop.MinX + crop.Width * i / 3), y = (float)(crop.MinY + crop.Height * i / 3);
                canvas.DrawLine(x, (float)crop.MinY, x, (float)crop.MaxY, grid);
                canvas.DrawLine((float)crop.MinX, y, (float)crop.MaxX, y, grid);
            }
        }
        canvas.Restore();

        // Round handles on the picture's corners scale it; edge bars (freeform only) crop.
        PointD ToView(PointD local) => viewport.ToView(CropGeometry.ToDesign(local, element));
        foreach (var corner in CropGeometry.Corners)
        {
            DrawKnob(canvas, ToView(CropGeometry.HandlePoint(corner, full)).ToSKPoint(), (float)metrics.CornerRadius);
        }
        if (model.CropAspect == CropAspect.Free)
        {
            foreach (var side in new[] { Handle.Top, Handle.Right, Handle.Bottom, Handle.Left })
            {
                DrawSideBar(canvas, ToView(CropGeometry.HandlePoint(side, crop)).ToSKPoint(), (float)element.Rotation,
                            side.Signs().X != 0, metrics);
            }
        }

        // Corner brackets on the crop.
        canvas.Save();
        canvas.Concat(boxToView);
        float arm = (float)Math.Min(16 * px, Math.Min(crop.Width / 3, crop.Height / 3));
        using (var builder = new SKPathBuilder())
        {
            foreach (var corner in CropGeometry.Corners)
            {
                var s = corner.Signs();
                var p = CropGeometry.HandlePoint(corner, crop).ToSKPoint();
                builder.MoveTo(p.X - (float)s.X * arm, p.Y);
                builder.LineTo(p);
                builder.LineTo(p.X, p.Y - (float)s.Y * arm);
            }
            using var brackets = builder.Detach();
            foreach (var (width, color) in new[] { (6 * px, accent), (4 * px, Theme.HandleFill) })
            {
                using var paint = Stroke(color, width);
                paint.StrokeCap = SKStrokeCap.Square;
                paint.StrokeJoin = SKStrokeJoin.Miter;
                canvas.DrawPath(brackets, paint);
            }
        }
        canvas.Restore();
    }

    // MARK: - Adjusting a frame's photo

    /// The photo's whole extent faded outside the frame's window, its dashed outline and round corner
    /// handles (to zoom it), and the window outlined. The Mac's drawFrameAdjust.
    void DrawFrameAdjust(SKCanvas canvas, Element element)
    {
        if (element.Content is not FrameContent { Photo: { } photo } frame) return;
        var viewport = _controller.Viewport;
        var model = _controller.Model;
        float px = (float)viewport.OnePixel;
        var layout = FrameGeometry.LayoutFor(frame, element.Frame.Size);
        var rect = FrameGeometry.PhotoRect(photo, layout.WindowBox);
        canvas.Save();
        canvas.Concat(element.Transform.Concat(viewport.DesignToView).ToSKMatrix());
        if (ImageStore.Shared.Image(photo.ImageContent, model.Design.Assets, MaxImagePixelSize) is { } image)
        {
            canvas.Save();
            canvas.ClipRect(rect.Union(layout.WindowBox).InsetBy(-2, -2).ToSKRect());
            canvas.ClipPath(layout.Window, SKClipOperation.Difference, antialias: true);
            using (var fade = new SKPaint { Color = SKColors.Black.WithAlpha((byte)Math.Round(0.45 * 255)) })
            {
                canvas.SaveLayer(fade);
                Renderer.DrawFramePhoto(image, photo, rect, canvas);
                canvas.Restore();
            }
            canvas.Restore();
        }
        using (var dashed = Stroke(Theme.Accent, px))
        {
            using var dash = SKPathEffect.CreateDash([4 * px, 3 * px], 0);
            dashed.PathEffect = dash;
            canvas.DrawRect(rect.ToSKRect(), dashed);
        }
        using (var window = Stroke(Theme.Accent, 2 * px)) canvas.DrawPath(layout.Window, window);
        canvas.Restore();
        foreach (var corner in CropGeometry.Corners)
        {
            DrawKnob(canvas, viewport.ToView(CropGeometry.HandlePoint(corner, rect).Applying(element.Transform)).ToSKPoint(),
                     (float)_controller.Metrics.CornerRadius);
        }
    }

    /// The element's (rotated, unflipped) box in view coordinates.
    PointD[] ViewCorners(Element element)
    {
        var viewport = _controller.Viewport;
        return element.Corners.Select(viewport.ToView).ToArray();
    }

    static SKPath Polygon(IReadOnlyList<PointD> points)
    {
        using var builder = new SKPathBuilder();
        builder.AddPoly(points.Select(p => p.ToSKPoint()).ToArray(), close: true);
        return builder.Detach();
    }

    static void StrokePolygon(SKCanvas canvas, IReadOnlyList<PointD> points, float width, SKColor color)
    {
        using var path = Polygon(points);
        using var paint = Stroke(color, width);
        canvas.DrawPath(path, paint);
    }

    static SKPaint Stroke(SKColor color, float width) =>
        new() { Style = SKPaintStyle.Stroke, StrokeWidth = width, Color = color, IsAntialias = true };

    /// Puts a line of <paramref name="width"/> view units on whole device pixels so it stays sharp.
    float CrispLine(double value, double width)
    {
        double scale = _controller.Viewport.DeviceScale;
        double device = Math.Max(1, Math.Round(width * scale));
        double offset = device % 2 == 1 ? 0.5 : 0;
        return (float)((Math.Round(value * scale - offset) + offset) / scale);
    }

    SKRect Crisp(RectD rect, double width) =>
        new(CrispLine(rect.MinX, width), CrispLine(rect.MinY, width), CrispLine(rect.MaxX, width), CrispLine(rect.MaxY, width));

    // MARK: - Handles

    void DrawKnob(SKCanvas canvas, SKPoint center, float radius)
    {
        canvas.DrawCircle(center.X, center.Y + 1, radius, _shadow);
        using var fill = new SKPaint { Color = Theme.HandleFill, IsAntialias = true };
        canvas.DrawCircle(center, radius, fill);
        using var stroke = Stroke(Theme.Accent, 1.5f);
        canvas.DrawCircle(center, radius, stroke);
    }

    /// Side handles are short bars along the edge, turned with the element.
    void DrawSideBar(SKCanvas canvas, SKPoint center, float angle, bool horizontalSide, HandleMetrics metrics)
    {
        float length = (float)metrics.SideLength, thickness = (float)metrics.SideThickness;
        var rect = horizontalSide ? new SKRect(-thickness / 2, -length / 2, thickness / 2, length / 2)
                                  : new SKRect(-length / 2, -thickness / 2, length / 2, thickness / 2);
        canvas.Save();
        canvas.Translate(center.X, center.Y);
        canvas.RotateDegrees(angle);
        using var shape = new SKRoundRect(rect, thickness / 2);
        canvas.Save();
        canvas.Translate(0, 1);
        canvas.DrawRoundRect(shape, _shadow);
        canvas.Restore();
        using var fill = new SKPaint { Color = Theme.HandleFill, IsAntialias = true };
        canvas.DrawRoundRect(shape, fill);
        using var stroke = Stroke(Theme.Accent, 1.5f);
        canvas.DrawRoundRect(shape, stroke);
        canvas.Restore();
    }

    void DrawRotateHandle(SKCanvas canvas, SKPoint stem, SKPoint knob, HandleMetrics metrics)
    {
        using (var line = Stroke(Theme.Accent, 1))
        {
            canvas.DrawLine(stem, knob, line);
        }
        float r = (float)metrics.RotateRadius;
        canvas.DrawCircle(knob.X, knob.Y + 1, r, _shadow);
        using (var fill = new SKPaint { Color = Theme.HandleFill, IsAntialias = true })
        {
            canvas.DrawCircle(knob, r, fill);
        }
        using var stroke = Stroke(Theme.Accent, 1.5f);
        canvas.DrawCircle(knob, r, stroke);
        // Circular arrow glyph (the Mac's, scaled with the knob).
        float scale = r / 9;
        float arc = 4.5f * scale;
        using var builder = new SKPathBuilder();
        builder.AddArc(new SKRect(knob.X - arc, knob.Y - arc, knob.X + arc, knob.Y + arc), -27, 261);
        float tipAngle = -0.15f * MathF.PI;
        var tip = new SKPoint(knob.X + arc * MathF.Cos(tipAngle), knob.Y + arc * MathF.Sin(tipAngle));
        builder.MoveTo(tip.X - 2.5f * scale, tip.Y - 2.5f * scale);
        builder.LineTo(tip);
        builder.LineTo(tip.X + 2.8f * scale, tip.Y - 1f * scale);
        using var glyph = builder.Detach();
        using var glyphPaint = Stroke(Theme.Accent, 1.5f);
        glyphPaint.StrokeCap = SKStrokeCap.Round;
        glyphPaint.StrokeJoin = SKStrokeJoin.Round;
        canvas.DrawPath(glyph, glyphPaint);
    }

    // MARK: - Labels

    SKTypeface Typeface()
    {
        if (_typeface is not null && _typefaceFamily == Theme.UiFontFamily) return _typeface;
        _typeface?.Dispose();
        var style = new SKFontStyle(SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        _typeface = SKFontManager.Default.MatchFamily(Theme.UiFontFamily, style)
                    ?? SKFontManager.Default.MatchFamily(null, style)
                    ?? SKTypeface.Default;
        _typefaceFamily = Theme.UiFontFamily;
        return _typeface;
    }

    /// A dark capsule with white text: centred on <paramref name="point"/>, or just below-right of
    /// it (the badge that follows the pointer).
    void DrawLabel(SKCanvas canvas, string text, PointD point, bool centered, bool lockIcon = false)
    {
        using var font = new SKFont(Typeface(), 12) { Subpixel = true, Edging = SKFontEdging.Antialias };
        var fontMetrics = font.Metrics;
        float textWidth = font.MeasureText(text);
        float iconWidth = lockIcon ? 12 : 0;
        float textHeight = fontMetrics.Descent - fontMetrics.Ascent;
        float padX = 8, padY = 4;
        float width = textWidth + iconWidth + padX * 2, height = textHeight + padY * 2;
        float x = centered ? (float)point.X - width / 2 : (float)point.X + 14;
        float y = centered ? (float)point.Y - height / 2 : (float)point.Y + 14;
        x = MathF.Round(x);
        y = MathF.Round(y);
        var rect = new SKRect(x, y, x + width, y + height);
        using (var background = new SKPaint { Color = new SKColor(31, 31, 31, 224), IsAntialias = true })
        {
            canvas.DrawRoundRect(rect, height / 2, height / 2, background);
        }
        using var white = new SKPaint { Color = SKColors.White, IsAntialias = true };
        if (lockIcon) DrawLock(canvas, new SKPoint(x + padX + 4.5f, y + height / 2), white);
        canvas.DrawText(text, x + padX + iconWidth, y + padY - fontMetrics.Ascent, SKTextAlign.Left, font, white);
    }

    /// A small padlock (the Mac shows 🔒, which needs a colour emoji font).
    static void DrawLock(SKCanvas canvas, SKPoint center, SKPaint paint)
    {
        var body = new SKRect(center.X - 4.5f, center.Y - 1, center.X + 4.5f, center.Y + 5);
        canvas.DrawRoundRect(body, 1.2f, 1.2f, paint);
        using var shackle = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f, Color = paint.Color, IsAntialias = true };
        using var builder = new SKPathBuilder();
        builder.MoveTo(center.X - 2.8f, center.Y - 1);
        builder.LineTo(center.X - 2.8f, center.Y - 3);
        builder.ArcTo(new SKRect(center.X - 2.8f, center.Y - 5.8f, center.X + 2.8f, center.Y - 0.2f), 180, 180, false);
        builder.LineTo(center.X + 2.8f, center.Y - 1);
        using var path = builder.Detach();
        canvas.DrawPath(path, shackle);
    }

    public void Dispose()
    {
        _layers.Clear();
        _checker?.Dispose();
        _checker = null;
        _typeface?.Dispose();
        _typeface = null;
        _shadow.Dispose();
    }
}

/// Recorded pictures of the design's elements (without the background), reused until the design
/// changes. During a drag the elements below and above the dragged ones are kept as two pictures
/// and only the dragged range is drawn each frame, so dragging stays smooth on busy designs.
sealed class DesignLayerCache
{
    static readonly SKRect CullRect = new(-1_000_000, -1_000_000, 1_000_000, 1_000_000);

    sealed class Layer
    {
        public SKPicture? Picture;
        public List<Element>? Elements;
        public Design? Design;
        public IReadOnlySet<Guid>? Skipped;
    }

    readonly Layer _all = new();
    readonly Layer _below = new();
    readonly Layer _above = new();

    public void Draw(SKCanvas canvas, Design design, IReadOnlySet<Guid> live, RenderOptions options)
    {
        var elements = design.Elements;
        int lo = -1, hi = -1;
        if (live.Count > 0)
        {
            for (int i = 0; i < elements.Count; i++)
            {
                if (!live.Contains(elements[i].Id)) continue;
                if (lo < 0) lo = i;
                hi = i;
            }
        }
        if (lo < 0)
        {
            if (!ReferenceEquals(_all.Design, design) || !SameSet(_all.Skipped, options.SkippedElements))
            {
                Record(_all, elements, design, options);
                _all.Design = design;
            }
            canvas.DrawPicture(_all.Picture);
            return;
        }
        Ensure(_below, elements.GetRange(0, lo), design, options);
        Ensure(_above, elements.GetRange(hi + 1, elements.Count - hi - 1), design, options);
        canvas.DrawPicture(_below.Picture);
        for (int i = lo; i <= hi; i++)
        {
            var element = elements[i];
            if (element.IsHidden || options.SkippedElements.Contains(element.Id)) continue;
            Renderer.Draw(element, design.Assets, canvas, options);
        }
        canvas.DrawPicture(_above.Picture);
    }

    /// Re-records a layer only when its elements actually changed (compared by value, since every
    /// edit copies the design).
    static void Ensure(Layer layer, List<Element> elements, Design design, RenderOptions options)
    {
        if (layer.Picture is not null && layer.Elements is { } cached && SameSet(layer.Skipped, options.SkippedElements) &&
            cached.Count == elements.Count && cached.SequenceEqual(elements))
        {
            return;
        }
        Record(layer, elements, design, options);
        layer.Design = null;
    }

    static void Record(Layer layer, List<Element> elements, Design design, RenderOptions options)
    {
        using var recorder = new SKPictureRecorder();
        var canvas = recorder.BeginRecording(CullRect);
        foreach (var element in elements)
        {
            if (element.IsHidden || options.SkippedElements.Contains(element.Id)) continue;
            Renderer.Draw(element, design.Assets, canvas, options);
        }
        layer.Picture?.Dispose();
        layer.Picture = recorder.EndRecording();
        layer.Elements = elements;
        layer.Skipped = options.SkippedElements;
    }

    static bool SameSet(IReadOnlySet<Guid>? a, IReadOnlySet<Guid> b) => a is not null && a.Count == b.Count && a.All(b.Contains);

    public void Clear()
    {
        foreach (var layer in new[] { _all, _below, _above })
        {
            layer.Picture?.Dispose();
            layer.Picture = null;
            layer.Elements = null;
            layer.Design = null;
            layer.Skipped = null;
        }
    }
}

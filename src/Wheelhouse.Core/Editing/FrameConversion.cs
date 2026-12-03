using SkiaSharp;

namespace Wheelhouse.Core;

/// Moving photos in and out of frames, and turning other elements into frames (the Mac's
/// FrameConversion).
public static class FrameConversion
{
    /// A photo for a frame, from an image element. A cropped image keeps showing roughly the part
    /// that was cropped to.
    public static FramePhoto PhotoFrom(ImageContent image)
    {
        var crop = image.Crop;
        double zoom = image.IsCropped ? 1 / Math.Max(Math.Max(crop.Width, crop.Height), 0.125) : 1;
        return new FramePhoto(image.AssetId, image.PixelSize, image.MaskAssetId, zoom: zoom, focusX: crop.MidX, focusY: crop.MidY);
    }

    /// Puts <paramref name="photo"/> into a frame, keeping the frame's fit, and resetting zoom and
    /// focus unless the photo brings its own.
    public static FrameContent Filling(FrameContent frame, FramePhoto photo)
    {
        var result = (FrameContent)frame.Copy();
        var placed = photo.Copy();
        if (frame.Photo is { } old) placed.Fit = old.Fit;
        result.Photo = placed;
        return result;
    }

    /// The photo taken out of a frame as an image element in the same place, cropped to the part that showed.
    public static Element? DetachedImage(Element element)
    {
        if (element.Content is not FrameContent { Photo: { } photo } frame) return null;
        var layout = FrameGeometry.LayoutFor(frame, element.Frame.Size);
        var box = layout.WindowBox;
        var visible = FrameGeometry.VisiblePart(photo, box);
        // The rectangle the photo covers inside the window box, in the element's own coordinates.
        var rect = FrameGeometry.PhotoRect(photo, box).Intersection(box);
        if (rect.IsNull || !(rect.Width > 0) || !(rect.Height > 0)) return null;
        // Undo the photo's turn and mirroring on the crop, since an image element has none.
        visible = Unturned(visible, photo);
        bool turned = photo.QuarterTurns % 2 != 0;
        var image = new ImageContent(photo.AssetId, photo.PixelSize, photo.MaskAssetId) { Crop = visible };
        if (!image.IsCropped) image.Crop = RectD.Unit;
        // Keep the centre where it shows on the page (the element may be rotated).
        var shownCenter = new PointD(rect.MidX, rect.MidY).Applying(element.Transform);
        var size = turned ? new SizeD(rect.Height, rect.Width) : new SizeD(rect.Width, rect.Height);
        // The photo shows as element rotation · element flips · photo flips · photo turn. An image
        // element has only a rotation and flips, so the turn moves in front of the flips (a mirror
        // reverses the turn's direction).
        bool flipX = element.FlipX != photo.FlipX, flipY = element.FlipY != photo.FlipY;
        double turn = photo.QuarterTurns * 90 * (flipX != flipY ? -1 : 1);
        return new Element(new RectD(shownCenter.X - size.Width / 2, shownCenter.Y - size.Height / 2, size.Width, size.Height), image)
        {
            Rotation = NormalizedDegrees(element.Rotation + turn),
            FlipX = flipX,
            FlipY = flipY,
            Opacity = element.Opacity,
            Shadow = element.Shadow?.Copy(),
        };
    }

    /// <paramref name="rect"/> (in the shown, turned photo) mapped back to the photo's own pixels.
    internal static RectD Unturned(RectD rect, FramePhoto photo)
    {
        var r = rect;
        if (photo.FlipX) r.X = 1 - r.MaxX;
        if (photo.FlipY) r.Y = 1 - r.MaxY;
        for (int i = 0; i < photo.QuarterTurns; i++)
        {
            // One clockwise turn maps (x, y) in the original to (1 − y, x) shown; undo it.
            r = new RectD(r.MinY, 1 - r.MaxX, r.Height, r.Width);
        }
        return r;
    }

    /// An angle in degrees wrapped into (−180, 180].
    public static double NormalizedDegrees(double degrees)
    {
        double a = degrees % 360;
        if (a > 180) a -= 360;
        if (a <= -180) a += 360;
        return a;
    }

    // MARK: Turning other elements into frames

    /// Whether <see cref="FrameShapeFrom"/> can make a frame from this content.
    public static bool CanMakeFrame(ElementContent content) => content switch
    {
        ShapeContent s => !s.ShapeKind.IsOpen(),
        VectorContent v => v.Paths.Any(p => p.Fill is not null) && v.ViewBox.Width > 0 && v.ViewBox.Height > 0,
        TextContent t => t.DisplayText.Trim().Length > 0,
        ImageContent => true,
        _ => false,
    };

    /// A frame shape with the outline of a shape, logo or text (an image becomes a plain rectangle
    /// with the photo inside: see <see cref="Frame(Element)"/>).
    public static FrameShape? FrameShapeFrom(ElementContent content, SizeD size)
    {
        if (!(size.Width > 0 && size.Height > 0)) return null;
        switch (content)
        {
            case ShapeContent shape:
                {
                    if (shape.ShapeKind.IsOpen()) return null;
                    var paths = ShapeGeometry.Paths(shape, size);
                    paths.Head?.Dispose();
                    using var body = paths.Body;
                    return Custom(body, new RectD(0, 0, size.Width, size.Height), FillRule.NonZero);
                }
            case VectorContent vector:
                {
                    using var builder = new SKPathBuilder();
                    bool any = false;
                    foreach (var path in vector.Paths.Where(p => p.Fill is not null))
                    {
                        using var raw = path.Data.ToSKPath(path.FillRule);
                        using var normalized = raw.Simplify() ?? new SKPath(raw);
                        builder.AddPath(normalized, SKPathAddMode.Append);
                        any = true;
                    }
                    using var combined = builder.Detach();
                    if (!any || combined.IsEmpty) return null;
                    using var merged = combined.Simplify() ?? new SKPath(combined);
                    return Custom(merged, vector.ViewBox, FillRule.NonZero);
                }
            case TextContent text:
                {
                    var str = text.DisplayText.Trim();
                    if (str.Length == 0) return null;
                    return new FrameShape(FrameShapeKind.Text, text: str, fontFamily: text.FontFamily, postScriptName: text.PostScriptName);
                }
            case ImageContent image:
                return new FrameShape(FrameShapeKind.Rectangle, roundness: image.CornerRadius > 0
                    ? Math.Min(100, image.CornerRadius / (Math.Min(size.Width, size.Height) / 2) * 100) : 0);
            default:
                return null;
        }
    }

    /// <paramref name="path"/> (inside <paramref name="box"/>) as a custom shape in a 0…1 box.
    static FrameShape? Custom(SKPath path, RectD box, FillRule fillRule)
    {
        if (!(box.Width > 0 && box.Height > 0)) return null;
        var t = new AffineD(1 / box.Width, 0, 0, 1 / box.Height, -box.MinX / box.Width, -box.MinY / box.Height);
        var unit = PathData.FromSKPath(path).Applying(t);
        return new FrameShape(FrameShapeKind.Custom, path: unit, fillRule: fillRule);
    }

    /// The element turned into a frame in the same place (it keeps its id). Images go inside a
    /// rectangle frame.
    public static Element? FrameFrom(Element element)
    {
        if (FrameShapeFrom(element.Content, element.Frame.Size) is not { } shape) return null;
        var content = new FrameContent(shape);
        switch (element.Content)
        {
            case ImageContent image:
                content.Photo = PhotoFrom(image);
                break;
            case ShapeContent s:
                if (s.Fill is { } fill) content.Fill = fill.WithAlpha(1);
                if (s.Stroke is { Width: > 0 } stroke)
                {
                    content.Border = new FrameBorder(stroke.Color, stroke.Width, FrameBorderPosition.Center, stroke.Dash switch
                    {
                        StrokeDash.Dashed => FrameBorderStyle.Dashed,
                        StrokeDash.Dotted => FrameBorderStyle.Dotted,
                        _ => FrameBorderStyle.Solid,
                    });
                }
                break;
        }
        var result = element.Copy();
        result.Content = content;
        result.Name = element.Kind == ElementKind.Image ? "Photo Frame" : $"{element.Name} Frame";
        if (element.Content is TextContent)
        {
            // Letters frames need room: keep the box's width and give it the letters' proportions.
            double height = Math.Max(element.Frame.Height, element.Frame.Width * 0.38);
            result.Frame = new RectD(element.Frame.MinX, element.Frame.MidY - height / 2, element.Frame.Width, height);
        }
        return result;
    }

    // MARK: Cut lines

    /// The colour cut lines start in: pure red, which laser and vinyl cutters read as "cut".
    public static readonly RGBAColor CutLineColor = RGBAColor.FromHex("#ff0000")!.Value;

    /// A thin outline of the frame's edge (or of its window) as its own vector element, for laser
    /// cutters, vinyl cutters and print-and-cut stickers.
    public static Element? CutLine(Element element, bool window = false, RGBAColor? color = null, double width = 1)
    {
        if (element.Content is not FrameContent frame) return null;
        var size = element.Frame.Size;
        var layout = FrameGeometry.LayoutFor(frame, size);
        SKPath? merged = null;
        var outline = window ? layout.Window : layout.Outline;
        if (!window && layout.Border is { } border && frame.Border?.Position is FrameBorderPosition.Outside or FrameBorderPosition.Center)
        {
            merged = outline.Op(border, SKPathOp.Union);
            if (merged is not null) outline = merged;
        }
        var data = PathData.FromSKPath(outline);
        merged?.Dispose();
        var path = new VectorPath(data, fill: null, stroke: new Stroke(color ?? CutLineColor, width, join: StrokeJoin.Round));
        return new Element(element.Frame, new VectorContent([path], new RectD(0, 0, size.Width, size.Height)),
                           name: window ? "Window Cut Line" : "Cut Line")
        {
            Rotation = element.Rotation,
            FlipX = element.FlipX,
            FlipY = element.FlipY,
        };
    }
}

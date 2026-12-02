namespace Wheelhouse.Core;

/// An image's crop as it looks on the canvas: the whole picture and the visible part of it, in the
/// element's own space (unrotated, with any flips already applied, so left is left on screen; the
/// frame's top-left corner is the origin).
public readonly record struct CropLayout(RectD Image, RectD Crop);

/// Aspect ratios offered while cropping (the common social and photo sizes).
public enum CropAspect
{
    Free, Original, Square, Portrait4x5, Landscape5x4, Landscape3x2, Portrait2x3,
    Landscape4x3, Portrait3x4, Widescreen16x9, Story9x16,
}

public static class CropAspectExtensions
{
    public static readonly IReadOnlyList<CropAspect> AllCases = Enum.GetValues<CropAspect>();

    public static string DisplayName(this CropAspect aspect) => aspect switch
    {
        CropAspect.Free => "Freeform",
        CropAspect.Original => "Original",
        CropAspect.Square => "Square (1:1)",
        CropAspect.Portrait4x5 => "4:5",
        CropAspect.Landscape5x4 => "5:4",
        CropAspect.Landscape3x2 => "3:2",
        CropAspect.Portrait2x3 => "2:3",
        CropAspect.Landscape4x3 => "4:3",
        CropAspect.Portrait3x4 => "3:4",
        CropAspect.Widescreen16x9 => "16:9",
        CropAspect.Story9x16 => "9:16",
        _ => aspect.ToString(),
    };

    /// Width ÷ height, or null for freeform. "Original" is the whole image's shape.
    public static double? Ratio(this CropAspect aspect, SizeD imageSize) => aspect switch
    {
        CropAspect.Free => null,
        CropAspect.Original => imageSize.Height > 0 ? imageSize.Width / imageSize.Height : null,
        CropAspect.Square => 1,
        CropAspect.Portrait4x5 => 4.0 / 5,
        CropAspect.Landscape5x4 => 5.0 / 4,
        CropAspect.Landscape3x2 => 3.0 / 2,
        CropAspect.Portrait2x3 => 2.0 / 3,
        CropAspect.Landscape4x3 => 4.0 / 3,
        CropAspect.Portrait3x4 => 3.0 / 4,
        CropAspect.Widescreen16x9 => 16.0 / 9,
        CropAspect.Story9x16 => 9.0 / 16,
        _ => null,
    };
}

/// The maths behind cropping on the canvas: dragging the crop's edges and corners, sliding the image
/// behind the crop, scaling the image from its corners, and fixed aspect ratios. The image never
/// moves on the page unless it is being slid or scaled, also for rotated and flipped images. The
/// same maths as the Mac's CropGeometry.
public static class CropGeometry
{
    /// The smallest crop, in design units.
    public const double MinimumSize = 8;

    /// The element's crop as it looks on the canvas, or null if it isn't an image.
    public static CropLayout? Layout(Element element)
    {
        if (element.Content is not ImageContent image) return null;
        var d = Mirrored(image.Crop, element.FlipX, element.FlipY);
        double w = element.Frame.Width, h = element.Frame.Height;
        if (!(d.Width > 0) || !(d.Height > 0)) return null;
        double fullWidth = w / d.Width, fullHeight = h / d.Height;
        return new CropLayout(new RectD(-d.MinX * fullWidth, -d.MinY * fullHeight, fullWidth, fullHeight),
                              new RectD(0, 0, w, h));
    }

    /// Applies a layout worked out in <paramref name="original"/>'s space: the frame becomes the crop
    /// (placed so the image sits where the layout says on the page) and the image crop follows.
    /// Returns a changed copy; the original is unchanged.
    public static Element Apply(CropLayout layout, Element original)
    {
        if (original.Content is not ImageContent || !(layout.Image.Width > 0) || !(layout.Image.Height > 0)) return original;
        var crop = layout.Crop;
        var full = layout.Image;
        var center = new PointD(crop.MidX, crop.MidY).Applying(CanvasGeometry.BoxTransform(original));
        var result = original.Copy();
        result.Frame = new RectD(center.X - crop.Width / 2, center.Y - crop.Height / 2, crop.Width, crop.Height);
        var shown = new RectD((crop.MinX - full.MinX) / full.Width, (crop.MinY - full.MinY) / full.Height,
                              crop.Width / full.Width, crop.Height / full.Height);
        ((ImageContent)result.Content).Crop = ClampedUnit(Mirrored(shown, original.FlipX, original.FlipY));
        return result;
    }

    /// A design-space point in the element's own space (the inverse of its box transform).
    public static PointD ToLocal(PointD point, Element element) =>
        point.Applying(CanvasGeometry.BoxTransform(element).Inverted());

    /// A point in the element's own space on the page.
    public static PointD ToDesign(PointD point, Element element) =>
        point.Applying(CanvasGeometry.BoxTransform(element));

    /// Moves the crop's edges with <paramref name="handle"/> by <paramref name="delta"/>, staying
    /// inside the image. Corners keep the crop's current proportions when <paramref name="keepAspect"/>.
    public static CropLayout ResizeCrop(CropLayout layout, Handle handle, PointD delta, bool keepAspect)
    {
        var s = handle.Signs();
        var c = layout.Crop;
        var img = layout.Image;
        if (keepAspect && handle.IsCorner() && c.Width > 0 && c.Height > 0)
        {
            var anchor = new PointD(s.X < 0 ? c.MaxX : c.MinX, s.Y < 0 ? c.MaxY : c.MinY);
            double wanted = Math.Max((c.Width + delta.X * s.X) / c.Width, (c.Height + delta.Y * s.Y) / c.Height);
            double roomX = (s.X > 0 ? img.MaxX - anchor.X : anchor.X - img.MinX) / c.Width;
            double roomY = (s.Y > 0 ? img.MaxY - anchor.Y : anchor.Y - img.MinY) / c.Height;
            double smallest = MinimumSize / Math.Min(c.Width, c.Height);
            double scale = Math.Max(Min3(wanted, roomX, roomY), Min3(smallest, roomX, roomY));
            double w = c.Width * scale, h = c.Height * scale;
            return layout with { Crop = new RectD(s.X > 0 ? anchor.X : anchor.X - w, s.Y > 0 ? anchor.Y : anchor.Y - h, w, h) };
        }
        double minX = c.MinX, maxX = c.MaxX, minY = c.MinY, maxY = c.MaxY;
        if (s.X < 0) minX = Clamp(c.MinX + delta.X, img.MinX, maxX - MinimumSize);
        if (s.X > 0) maxX = Clamp(c.MaxX + delta.X, minX + MinimumSize, img.MaxX);
        if (s.Y < 0) minY = Clamp(c.MinY + delta.Y, img.MinY, maxY - MinimumSize);
        if (s.Y > 0) maxY = Clamp(c.MaxY + delta.Y, minY + MinimumSize, img.MaxY);
        return layout with { Crop = new RectD(minX, minY, maxX - minX, maxY - minY) };
    }

    /// Slides the image behind the crop by <paramref name="delta"/>, keeping the crop covered.
    public static CropLayout MoveImage(CropLayout layout, PointD delta)
    {
        var c = layout.Crop;
        var image = layout.Image.OffsetBy(delta.X, delta.Y);
        image.X = Clamp(image.MinX, c.MaxX - image.Width, c.MinX);
        image.Y = Clamp(image.MinY, c.MaxY - image.Height, c.MinY);
        return new CropLayout(image, c);
    }

    /// Scales the image (keeping its proportions) by dragging <paramref name="corner"/> by
    /// <paramref name="delta"/>; the opposite corner stays put and the image never gets too small
    /// to cover the crop.
    public static CropLayout ScaleImage(CropLayout layout, Handle corner, PointD delta)
    {
        var s = corner.Signs();
        var f = layout.Image;
        var c = layout.Crop;
        if (!corner.IsCorner() || !(f.Width > 0) || !(f.Height > 0)) return layout;
        var anchor = new PointD(s.X < 0 ? f.MaxX : f.MinX, s.Y < 0 ? f.MaxY : f.MinY);
        double wanted = Math.Max((f.Width + delta.X * s.X) / f.Width, (f.Height + delta.Y * s.Y) / f.Height);
        double coverX = (s.X > 0 ? c.MaxX - anchor.X : anchor.X - c.MinX) / f.Width;
        double coverY = (s.Y > 0 ? c.MaxY - anchor.Y : anchor.Y - c.MinY) / f.Height;
        double scale = Math.Min(Math.Max(wanted, Math.Max(coverX, coverY)), 20);
        double w = f.Width * scale, h = f.Height * scale;
        return new CropLayout(new RectD(s.X > 0 ? anchor.X : anchor.X - w, s.Y > 0 ? anchor.Y : anchor.Y - h, w, h), c);
    }

    /// The largest crop of <paramref name="ratio"/> (width ÷ height) that fits the image, centred
    /// where the crop is now.
    public static CropLayout Fitting(CropLayout layout, double ratio)
    {
        var f = layout.Image;
        var c = layout.Crop;
        if (!(ratio > 0) || !(f.Width > 0) || !(f.Height > 0)) return layout;
        double w = f.Width, h = f.Width / ratio;
        if (h > f.Height) { h = f.Height; w = h * ratio; }
        double x = Clamp(c.MidX - w / 2, f.MinX, f.MaxX - w);
        double y = Clamp(c.MidY - h / 2, f.MinY, f.MaxY - h);
        return new CropLayout(f, new RectD(x, y, w, h));
    }

    /// The whole image showing again (at its current size on the page).
    public static CropLayout Reset(CropLayout layout) => new(layout.Image, layout.Image);

    // MARK: - Helpers

    /// The four corners, clockwise from the top-left.
    public static readonly IReadOnlyList<Handle> Corners = [Handle.TopLeft, Handle.TopRight, Handle.BottomRight, Handle.BottomLeft];

    /// Where a handle sits on a rectangle (a corner, or the middle of an edge).
    public static PointD HandlePoint(Handle handle, RectD rect)
    {
        var s = handle.Signs();
        return new PointD(rect.MidX + s.X * rect.Width / 2, rect.MidY + s.Y * rect.Height / 2);
    }

    /// Image-space crop ↔ on-screen crop for flipped elements (its own inverse).
    public static RectD Mirrored(RectD r, bool flipX, bool flipY) =>
        new(flipX ? 1 - r.MaxX : r.MinX, flipY ? 1 - r.MaxY : r.MinY, r.Width, r.Height);

    /// Removes rounding drift so a crop that reaches an edge is exactly 0 or 1 there.
    public static RectD ClampedUnit(RectD r)
    {
        static double Snap(double v) => Math.Abs(v) < 1e-9 ? 0 : Math.Abs(v - 1) < 1e-9 ? 1 : v;
        double minX = Math.Max(0, Snap(r.MinX)), minY = Math.Max(0, Snap(r.MinY));
        double maxX = Math.Min(1, Snap(r.MaxX)), maxY = Math.Min(1, Snap(r.MaxY));
        return new RectD(minX, minY, maxX - minX, maxY - minY);
    }

    static double Clamp(double v, double lo, double hi) => hi < lo ? lo : Math.Min(Math.Max(v, lo), hi);

    static double Min3(double a, double b, double c) => Math.Min(a, Math.Min(b, c));
}

namespace Wheelhouse.Core;

/// Resize handles around a selection.
public enum Handle { TopLeft, Top, TopRight, Right, BottomRight, Bottom, BottomLeft, Left }

public static class HandleExtensions
{
    /// Every handle, clockwise from the top-left corner.
    public static readonly IReadOnlyList<Handle> AllCases =
        [Handle.TopLeft, Handle.Top, Handle.TopRight, Handle.Right, Handle.BottomRight, Handle.Bottom, Handle.BottomLeft, Handle.Left];

    /// Direction from the centre: -1, 0 or 1 on each axis.
    public static (double X, double Y) Signs(this Handle handle) => handle switch
    {
        Handle.TopLeft => (-1, -1),
        Handle.Top => (0, -1),
        Handle.TopRight => (1, -1),
        Handle.Right => (1, 0),
        Handle.BottomRight => (1, 1),
        Handle.Bottom => (0, 1),
        Handle.BottomLeft => (-1, 1),
        Handle.Left => (-1, 0),
        _ => (0, 0),
    };

    public static bool IsCorner(this Handle handle)
    {
        var s = handle.Signs();
        return s.X != 0 && s.Y != 0;
    }
}

/// A snapping guide line: vertical at x = Position, or horizontal at y = Position.
public readonly record struct SnapGuide(bool IsVertical, double Position);

/// Selection handle placement and the resize / rotate maths used by the canvas.
public static class CanvasGeometry
{
    /// Rotation-only transform of an element's local box (flips don't affect handle placement).
    public static AffineD BoxTransform(Element element) =>
        AffineD.Translation(element.Frame.MidX, element.Frame.MidY)
            .Rotated(element.Rotation * Math.PI / 180)
            .Translated(-element.Frame.Width / 2, -element.Frame.Height / 2);

    public static PointD HandlePoint(Handle handle, SizeD size)
    {
        var s = handle.Signs();
        return new PointD(size.Width / 2 * (1 + s.X), size.Height / 2 * (1 + s.Y));
    }

    /// Which handles an element offers.
    public static IReadOnlyList<Handle> Handles(Element element)
    {
        if (element.IsLocked) return [];
        return element.Content switch
        {
            // Curved text sizes itself to its arc: corners scale it, there's no width to change.
            TextContent { IsCurved: true } => [Handle.TopLeft, Handle.TopRight, Handle.BottomRight, Handle.BottomLeft],
            TextContent => [Handle.TopLeft, Handle.TopRight, Handle.BottomRight, Handle.BottomLeft, Handle.Left, Handle.Right],
            ShapeContent shape when shape.ShapeKind.IsOpen() => [Handle.Left, Handle.Right],
            ImageContent => [Handle.TopLeft, Handle.TopRight, Handle.BottomRight, Handle.BottomLeft],
            _ => HandleExtensions.AllCases,
        };
    }

    /// Whether corner resizing keeps proportions by default (Shift inverts this).
    public static bool KeepsAspect(Element element) => element.Kind switch
    {
        ElementKind.Image or ElementKind.Vector or ElementKind.Text or ElementKind.Frame => true,
        _ => false,
    };

    /// Angle in degrees from <paramref name="pivot"/> to <paramref name="p"/> (clockwise on screen).
    public static double Angle(PointD pivot, PointD p) => Math.Atan2(p.Y - pivot.Y, p.X - pivot.X) * 180 / Math.PI;

    /// Wraps an angle into (-180, 180].
    public static double NormalizedDegrees(double value)
    {
        double v = value % 360;
        if (v > 180) v -= 360;
        if (v <= -180) v += 360;
        return Math.Abs(v) < 1e-9 ? 0 : v;
    }

    /// Resizes a single element by dragging <paramref name="handle"/> to <paramref name="point"/>
    /// (design coordinates). Returns a resized copy; the original is unchanged.
    public static Element Resize(Element original, Handle handle, PointD point, bool keepAspect, bool fromCenter)
    {
        var s = handle.Signs();
        double theta = original.Rotation * Math.PI / 180;
        var u = new PointD(Math.Cos(theta), Math.Sin(theta));
        var v = new PointD(-Math.Sin(theta), Math.Cos(theta));
        double w0 = original.Frame.Width, h0 = original.Frame.Height;
        var c0 = original.Center;
        var anchor = fromCenter ? c0 : new PointD(c0.X - s.X * w0 / 2 * u.X - s.Y * h0 / 2 * v.X,
                                                  c0.Y - s.X * w0 / 2 * u.Y - s.Y * h0 / 2 * v.Y);
        var d = new PointD(point.X - anchor.X, point.Y - anchor.Y);
        double du = d.X * u.X + d.Y * u.Y;
        double dv = d.X * v.X + d.Y * v.Y;
        double factor = fromCenter ? 2 : 1;
        const double minSize = 4;
        double w = s.X != 0 ? Math.Max(minSize, du * s.X * factor) : w0;
        double h = s.Y != 0 ? Math.Max(minSize, dv * s.Y * factor) : h0;
        if (keepAspect && handle.IsCorner() && w0 > 0 && h0 > 0)
        {
            double scale = Math.Max(w / w0, h / h0);
            w = Math.Max(minSize, w0 * scale);
            h = Math.Max(minSize, h0 * scale);
        }
        var center = fromCenter ? c0 : new PointD(anchor.X + s.X * w / 2 * u.X + s.Y * h / 2 * v.X,
                                                  anchor.Y + s.X * w / 2 * u.Y + s.Y * h / 2 * v.Y);
        var result = original.Copy();
        if (result.Content is TextContent text && handle.IsCorner() && w0 > 0)
        {
            // Corner handles scale text; side handles only change the wrapping width.
            double textScale = w / w0;
            text.FontSize = Math.Max(1, text.FontSize * textScale);
            text.LetterSpacing *= textScale;
            if (text.Outline is { } outline) outline.Width *= textScale;
        }
        result.Frame = new RectD(center.X - w / 2, center.Y - h / 2, w, h);
        return result;
    }

    // MARK: Canvas drags
    // The Mac version does these inside its canvas view; they live here so the Windows canvas
    // behaves identically and the maths stays testable.

    /// The rotation a rotate-drag aims for: with Shift, 15° steps; otherwise angles within 2.5° of
    /// a multiple of 45° snap to it.
    public static double SnapRotation(double target, bool shift)
    {
        if (shift) return Math.Round(target / 15, MidpointRounding.AwayFromZero) * 15;
        double nearest = Math.Round(target / 45, MidpointRounding.AwayFromZero) * 45;
        return Math.Abs(target - nearest) < 2.5 ? nearest : target;
    }

    /// Rotates an element by <paramref name="degrees"/> about <paramref name="pivot"/> (its own
    /// centre for a single element, the selection's centre for a group). Returns a copy.
    public static Element Rotated(Element original, PointD pivot, double degrees)
    {
        double radians = degrees * Math.PI / 180;
        var c = original.Center;
        var result = original.Copy();
        result.Rotation = NormalizedDegrees(original.Rotation + degrees);
        result.Center = new PointD(pivot.X + (c.X - pivot.X) * Math.Cos(radians) - (c.Y - pivot.Y) * Math.Sin(radians),
                                   pivot.Y + (c.X - pivot.X) * Math.Sin(radians) + (c.Y - pivot.Y) * Math.Cos(radians));
        return result;
    }

    /// Group resize: the uniform scale factor (at least 2 %) for dragging <paramref name="handle"/>
    /// of the selection <paramref name="bounds"/> to <paramref name="point"/>, and the opposite
    /// corner it scales about.
    public static (double Factor, PointD Anchor) GroupScale(Handle handle, PointD point, RectD bounds)
    {
        var s = handle.Signs();
        var anchor = new PointD(s.X < 0 ? bounds.MaxX : bounds.MinX, s.Y < 0 ? bounds.MaxY : bounds.MinY);
        double fx = Math.Abs(point.X - anchor.X) / Math.Max(bounds.Width, 1);
        double fy = Math.Abs(point.Y - anchor.Y) / Math.Max(bounds.Height, 1);
        return (Math.Max(0.02, Math.Max(fx, fy)), anchor);
    }

    /// One member of a group resize: scaled by <paramref name="factor"/> about its own centre, then
    /// moved so its centre keeps its place relative to <paramref name="anchor"/>.
    public static Element ScaledInGroup(Element original, PointD anchor, double factor)
    {
        var c = original.Center;
        var scaled = original.Scaled(factor, c);
        scaled.Center = new PointD(anchor.X + (c.X - anchor.X) * factor, anchor.Y + (c.Y - anchor.Y) * factor);
        return scaled;
    }

    /// Snaps the edges a resize moves (of an unrotated element) to nearby guides. Text only snaps
    /// horizontally, since its height follows its content. Returns the element unchanged when
    /// snapping would make it smaller than 4 × 4.
    public static (Element Element, List<SnapGuide> Guides) SnapResize(Element element, Handle handle, IEnumerable<double> snapXs,
                                                                       IEnumerable<double> snapYs, double threshold)
    {
        var guides = new List<SnapGuide>();
        var frame = element.Frame;
        var s = handle.Signs();
        if (s.X != 0 && Snap([s.X > 0 ? frame.MaxX : frame.MinX], snapXs, threshold) is { } x)
        {
            if (s.X > 0) frame.Width += x.Delta; else { frame.X += x.Delta; frame.Width -= x.Delta; }
            guides.Add(new SnapGuide(true, x.Guide));
        }
        if (s.Y != 0 && element.Kind != ElementKind.Text && Snap([s.Y > 0 ? frame.MaxY : frame.MinY], snapYs, threshold) is { } y)
        {
            if (s.Y > 0) frame.Height += y.Delta; else { frame.Y += y.Delta; frame.Height -= y.Delta; }
            guides.Add(new SnapGuide(false, y.Guide));
        }
        var result = element.Copy();
        if (frame.Width >= 4 && frame.Height >= 4) result.Frame = frame;
        return (result, guides);
    }

    /// Finds the snap adjustment for a set of moving coordinates against candidates: the smallest
    /// move within <paramref name="threshold"/>, and the guide it lines up with.
    public static (double Delta, double Guide)? Snap(IEnumerable<double> moving, IEnumerable<double> candidates, double threshold)
    {
        (double Delta, double Guide)? best = null;
        var targets = candidates as IReadOnlyCollection<double> ?? candidates.ToList();
        foreach (double m in moving)
        {
            foreach (double c in targets)
            {
                double d = c - m;
                if (Math.Abs(d) <= threshold && (best is null || Math.Abs(d) < Math.Abs(best.Value.Delta))) best = (d, c);
            }
        }
        return best;
    }
}

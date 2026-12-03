using SkiaSharp;

namespace Wheelhouse.Core;

/// Builds the outline of a basic shape inside a box of the given size (local coordinates).
///
/// Paths are built segment for segment like Core Graphics builds them on the Mac (same start points,
/// same direction, circular arcs as cubic Béziers), so dashed outlines start in the same place and
/// exported SVG paths match.
public static class ShapeGeometry
{
    /// Main outline (filled for closed shapes, stroked for all) and optional arrowhead (filled with the
    /// stroke colour). Caller disposes both paths.
    public sealed record ShapePaths(SKPath Body, SKPath? Head);

    /// Bézier handle length for a quarter circle of radius 1 (the value Core Graphics uses).
    internal const double Kappa = 0.552284749831;

    public static ShapePaths Paths(ShapeContent shape, SizeD size)
    {
        double w = size.Width, h = size.Height;
        var rect = new RectD(0, 0, w, h);
        switch (shape.ShapeKind)
        {
            case ShapeKind.Rectangle:
                {
                    double r = Math.Min(shape.CornerRadius, Math.Min(w, h) / 2);
                    using var b = new SKPathBuilder();
                    if (r > 0) AddRoundedRect(b, rect, r);
                    else AddRect(b, rect);
                    return new ShapePaths(b.Detach(), null);
                }
            case ShapeKind.Ellipse:
                {
                    using var b = new SKPathBuilder();
                    AddEllipse(b, rect);
                    return new ShapePaths(b.Detach(), null);
                }
            case ShapeKind.Triangle:
                return new ShapePaths(Polygon([new(w / 2, 0), new(w, h), new(0, h)], shape.CornerRadius), null);
            case ShapeKind.Polygon:
                {
                    int n = Math.Max(3, shape.Sides);
                    var pts = new PointD[n];
                    for (int i = 0; i < n; i++)
                    {
                        double a = -Math.PI / 2 + i * 2 * Math.PI / n;
                        pts[i] = new PointD(w / 2 + Math.Cos(a) * w / 2, h / 2 + Math.Sin(a) * h / 2);
                    }
                    return new ShapePaths(Polygon(pts, shape.CornerRadius), null);
                }
            case ShapeKind.Star:
                {
                    int n = Math.Max(3, shape.Sides);
                    double inner = Math.Clamp(shape.InnerRadius, 0.05, 0.95);
                    var pts = new PointD[n * 2];
                    for (int i = 0; i < n * 2; i++)
                    {
                        double a = -Math.PI / 2 + i * Math.PI / n;
                        double r = i % 2 == 0 ? 1 : inner;
                        pts[i] = new PointD(w / 2 + Math.Cos(a) * w / 2 * r, h / 2 + Math.Sin(a) * h / 2 * r);
                    }
                    return new ShapePaths(Polygon(pts, shape.CornerRadius), null);
                }
            case ShapeKind.Line:
                {
                    using var b = new SKPathBuilder();
                    b.MoveTo(P(0, h / 2));
                    b.LineTo(P(w, h / 2));
                    return new ShapePaths(b.Detach(), null);
                }
            case ShapeKind.Arrow:
                {
                    double strokeWidth = shape.Stroke?.Width ?? 4;
                    double headLength = Math.Min(w * 0.5, Math.Max(12, strokeWidth * 4));
                    double headHalf = Math.Max(8, strokeWidth * 2.6);
                    using var shaft = new SKPathBuilder();
                    shaft.MoveTo(P(0, h / 2));
                    shaft.LineTo(P(w - headLength * 0.9, h / 2));
                    using var head = new SKPathBuilder();
                    head.MoveTo(P(w - headLength, h / 2 - headHalf));
                    head.LineTo(P(w, h / 2));
                    head.LineTo(P(w - headLength, h / 2 + headHalf));
                    head.Close();
                    return new ShapePaths(shaft.Detach(), head.Detach());
                }
            case ShapeKind.Heart:
                {
                    using var b = new SKPathBuilder();
                    b.MoveTo(P(w / 2, h));
                    b.CubicTo(P(w * 0.2, h * 0.8), P(0, h * 0.55), P(0, h * 0.3));
                    b.CubicTo(P(0, h * 0.02), P(w * 0.38, -h * 0.04), P(w / 2, h * 0.18));
                    b.CubicTo(P(w * 0.62, -h * 0.04), P(w, h * 0.02), P(w, h * 0.3));
                    b.CubicTo(P(w, h * 0.55), P(w * 0.8, h * 0.8), P(w / 2, h));
                    b.Close();
                    return new ShapePaths(b.Detach(), null);
                }
            case ShapeKind.SpeechBubble:
                {
                    double bodyHeight = h * 0.78;
                    double r = Math.Min(Math.Max(shape.CornerRadius, 0), Math.Min(w, bodyHeight) / 2);
                    using var b = new SKPathBuilder();
                    var body = new RectD(0, 0, w, bodyHeight);
                    if (r > 0) AddRoundedRect(b, body, r);
                    else AddRect(b, body);
                    b.MoveTo(P(w * 0.2, bodyHeight - 1));
                    b.LineTo(P(w * 0.14, h));
                    b.LineTo(P(w * 0.38, bodyHeight - 1));
                    b.Close();
                    return new ShapePaths(b.Detach(), null);
                }
            default:
                {
                    using var b = new SKPathBuilder();
                    AddRect(b, rect);
                    return new ShapePaths(b.Detach(), null);
                }
        }
    }

    static SKPoint P(double x, double y) => new((float)x, (float)y);

    /// CGPath(rect:): top-left, clockwise (on screen).
    internal static void AddRect(SKPathBuilder b, RectD r)
    {
        b.MoveTo(P(r.MinX, r.MinY));
        b.LineTo(P(r.MaxX, r.MinY));
        b.LineTo(P(r.MaxX, r.MaxY));
        b.LineTo(P(r.MinX, r.MaxY));
        b.Close();
    }

    /// CGPath(roundedRect:cornerWidth:cornerHeight:): starts halfway down the right edge and runs
    /// clockwise (on screen), with quarter-circle corners as cubic Béziers.
    internal static void AddRoundedRect(SKPathBuilder b, RectD r, double radius)
    {
        double k = radius * (1 - Kappa);
        double minX = r.MinX, minY = r.MinY, maxX = r.MaxX, maxY = r.MaxY;
        b.MoveTo(P(maxX, r.MidY));
        b.LineTo(P(maxX, maxY - radius));
        b.CubicTo(P(maxX, maxY - k), P(maxX - k, maxY), P(maxX - radius, maxY));
        b.LineTo(P(minX + radius, maxY));
        b.CubicTo(P(minX + k, maxY), P(minX, maxY - k), P(minX, maxY - radius));
        b.LineTo(P(minX, minY + radius));
        b.CubicTo(P(minX, minY + k), P(minX + k, minY), P(minX + radius, minY));
        b.LineTo(P(maxX - radius, minY));
        b.CubicTo(P(maxX - k, minY), P(maxX, minY + k), P(maxX, minY + radius));
        b.Close();
    }

    /// CGPath(ellipseIn:): starts at the right-hand point and runs clockwise (on screen).
    internal static void AddEllipse(SKPathBuilder b, RectD r)
    {
        double cx = r.MidX, cy = r.MidY, rx = r.Width / 2, ry = r.Height / 2;
        double kx = rx * Kappa, ky = ry * Kappa;
        b.MoveTo(P(cx + rx, cy));
        b.CubicTo(P(cx + rx, cy + ky), P(cx + kx, cy + ry), P(cx, cy + ry));
        b.CubicTo(P(cx - kx, cy + ry), P(cx - rx, cy + ky), P(cx - rx, cy));
        b.CubicTo(P(cx - rx, cy - ky), P(cx - kx, cy - ry), P(cx, cy - ry));
        b.CubicTo(P(cx + kx, cy - ry), P(cx + rx, cy - ky), P(cx + rx, cy));
        b.Close();
    }

    /// A closed polygon, its corners rounded with tangent arcs when <paramref name="radius"/> &gt; 0.
    internal static SKPath Polygon(PointD[] points, double radius)
    {
        using var b = new SKPathBuilder();
        if (radius <= 0 || points.Length < 3)
        {
            b.MoveTo(P(points[0].X, points[0].Y));
            for (int i = 1; i < points.Length; i++) b.LineTo(P(points[i].X, points[i].Y));
            b.Close();
            return b.Detach();
        }
        int n = points.Length;
        var current = default(PointD);
        for (int i = 0; i < n; i++)
        {
            PointD prev = points[(i - 1 + n) % n], cur = points[i], next = points[(i + 1) % n];
            double lenA = cur.DistanceTo(prev), lenB = next.DistanceTo(cur);
            double r = Math.Min(radius, Math.Min(lenA, lenB) / 2);
            if (i == 0)
            {
                current = new PointD((prev.X + cur.X) / 2, (prev.Y + cur.Y) / 2);
                b.MoveTo(P(current.X, current.Y));
            }
            current = AddArcTangent(b, current, cur, next, r);
        }
        b.Close();
        return b.Detach();
    }

    /// CGPath.addArc(tangent1End:tangent2End:radius:): a line from the current point to where a circle
    /// of the radius touches both tangents, then the arc between the touching points (as cubic
    /// Béziers). Returns the new current point.
    internal static PointD AddArcTangent(SKPathBuilder b, PointD current, PointD p1, PointD p2, double radius)
    {
        double ax = current.X - p1.X, ay = current.Y - p1.Y, bx = p2.X - p1.X, by = p2.Y - p1.Y;
        double la = Math.Sqrt(ax * ax + ay * ay), lb = Math.Sqrt(bx * bx + by * by);
        if (radius <= 0 || la == 0 || lb == 0)
        {
            b.LineTo(P(p1.X, p1.Y));
            return p1;
        }
        ax /= la; ay /= la; bx /= lb; by /= lb;
        double cos = Math.Clamp(ax * bx + ay * by, -1, 1);
        double angle = Math.Acos(cos);                 // between the two tangent directions
        if (angle < 1e-9 || Math.PI - angle < 1e-9)
        {
            b.LineTo(P(p1.X, p1.Y));                   // collinear: no arc
            return p1;
        }
        double distance = radius / Math.Tan(angle / 2);
        var start = new PointD(p1.X + ax * distance, p1.Y + ay * distance);
        var end = new PointD(p1.X + bx * distance, p1.Y + by * distance);
        b.LineTo(P(start.X, start.Y));

        // Circle centre lies along the bisector at radius / sin(angle / 2) from the corner.
        double mx = ax + bx, my = ay + by, ml = Math.Sqrt(mx * mx + my * my);
        double centreDistance = radius / Math.Sin(angle / 2);
        var centre = new PointD(p1.X + mx / ml * centreDistance, p1.Y + my / ml * centreDistance);
        double a0 = Math.Atan2(start.Y - centre.Y, start.X - centre.X);
        double a1 = Math.Atan2(end.Y - centre.Y, end.X - centre.X);
        double sweep = a1 - a0;
        while (sweep > Math.PI) sweep -= 2 * Math.PI;
        while (sweep < -Math.PI) sweep += 2 * Math.PI;
        AddArc(b, centre, radius, a0, sweep);
        return end;
    }

    /// Appends a circular arc (already at its start point) as cubic Béziers: whole quarter circles
    /// first, then the remainder — the segmentation Core Graphics uses.
    static void AddArc(SKPathBuilder b, PointD centre, double radius, double start, double sweep)
    {
        double a = start, remaining = Math.Abs(sweep), direction = Math.Sign(sweep);
        while (remaining > 1e-9)
        {
            double step = Math.Min(remaining, Math.PI / 2) * direction;
            double handle = 4.0 / 3.0 * Math.Tan(step / 4) * radius;
            double a2 = a + step;
            double c0 = Math.Cos(a), s0 = Math.Sin(a), c1 = Math.Cos(a2), s1 = Math.Sin(a2);
            b.CubicTo(P(centre.X + radius * c0 - handle * s0, centre.Y + radius * s0 + handle * c0),
                      P(centre.X + radius * c1 + handle * s1, centre.Y + radius * s1 - handle * c1),
                      P(centre.X + radius * c1, centre.Y + radius * s1));
            a = a2;
            remaining -= Math.Abs(step);
        }
    }
}

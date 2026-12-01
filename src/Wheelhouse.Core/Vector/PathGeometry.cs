namespace Wheelhouse.Core;

/// Double-precision path helpers with Core Graphics semantics, so imported geometry matches the Mac
/// version: the basic SVG shapes are built with the same commands, start points, directions and
/// Bézier constant as <c>CGPath(rect:)</c>, <c>CGPath(roundedRect:…)</c> and <c>CGPath(ellipseIn:)</c>,
/// and bounds are computed like <c>CGPath.boundingBoxOfPath</c>.
internal static class PathGeometry
{
    /// The quarter-circle Bézier constant Core Graphics uses for ellipses and rounded corners.
    public const double Kappa = 0.5522847498;

    /// Clockwise (on screen) rectangle starting at the top-left corner.
    public static PathData Rect(RectD r) => new([
        PathCommand.Move(new PointD(r.MinX, r.MinY)), PathCommand.Line(new PointD(r.MaxX, r.MinY)),
        PathCommand.Line(new PointD(r.MaxX, r.MaxY)), PathCommand.Line(new PointD(r.MinX, r.MaxY)),
        PathCommand.Close,
    ]);

    /// Ellipse inscribed in <paramref name="r"/>, starting at the right-hand point and running clockwise on screen.
    public static PathData Ellipse(RectD r)
    {
        double cx = r.MidX, cy = r.MidY, rx = r.Width / 2, ry = r.Height / 2;
        double kx = rx * Kappa, ky = ry * Kappa;
        return new PathData([
            PathCommand.Move(new PointD(cx + rx, cy)),
            PathCommand.Cubic(new PointD(cx + rx, cy + ky), new PointD(cx + kx, cy + ry), new PointD(cx, cy + ry)),
            PathCommand.Cubic(new PointD(cx - kx, cy + ry), new PointD(cx - rx, cy + ky), new PointD(cx - rx, cy)),
            PathCommand.Cubic(new PointD(cx - rx, cy - ky), new PointD(cx - kx, cy - ry), new PointD(cx, cy - ry)),
            PathCommand.Cubic(new PointD(cx + kx, cy - ry), new PointD(cx + rx, cy - ky), new PointD(cx + rx, cy)),
            PathCommand.Close,
        ]);
    }

    /// Rounded rectangle with elliptical corners (each radius at most half the side), starting at the
    /// middle of the right edge and running clockwise on screen.
    public static PathData RoundedRect(RectD r, double cornerWidth, double cornerHeight)
    {
        double minX = r.MinX, minY = r.MinY, maxX = r.MaxX, maxY = r.MaxY;
        double rx = cornerWidth, ry = cornerHeight;
        double kx = rx * Kappa, ky = ry * Kappa;
        return new PathData([
            PathCommand.Move(new PointD(maxX, r.MidY)),
            PathCommand.Line(new PointD(maxX, maxY - ry)),
            PathCommand.Cubic(new PointD(maxX, maxY - ry + ky), new PointD(maxX - rx + kx, maxY), new PointD(maxX - rx, maxY)),
            PathCommand.Line(new PointD(minX + rx, maxY)),
            PathCommand.Cubic(new PointD(minX + rx - kx, maxY), new PointD(minX, maxY - ry + ky), new PointD(minX, maxY - ry)),
            PathCommand.Line(new PointD(minX, minY + ry)),
            PathCommand.Cubic(new PointD(minX, minY + ry - ky), new PointD(minX + rx - kx, minY), new PointD(minX + rx, minY)),
            PathCommand.Line(new PointD(maxX - rx, minY)),
            PathCommand.Cubic(new PointD(maxX - rx + kx, minY), new PointD(maxX, minY + ry - ky), new PointD(maxX, minY + ry)),
            PathCommand.Close,
        ]);
    }

    /// Tight bounds of the geometry (curve extrema, not control points) in full double precision;
    /// <see cref="RectD.Null"/> when empty. Like Core Graphics, a move directly followed by another
    /// move is replaced by it, while a trailing move still counts.
    public static RectD TightBounds(PathData path)
    {
        if (path.IsEmpty) return RectD.Null;
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        void Add(PointD p)
        {
            minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
            minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y);
        }

        PointD current = PointD.Zero, subpathStart = PointD.Zero;
        PointD? pendingMove = null;
        bool hasCurrentPoint = false;
        void Commit()
        {
            if (pendingMove is { } p) { Add(p); pendingMove = null; }
        }
        void MoveTo(PointD p)
        {
            pendingMove = p;
            current = p; subpathStart = p; hasCurrentPoint = true;
        }

        foreach (var c in path.Commands)
        {
            switch (c.Kind)
            {
                case PathCommandKind.Move:
                    MoveTo(c.P1);
                    break;
                case PathCommandKind.Line:
                    if (!hasCurrentPoint) { MoveTo(c.P1); break; }
                    Commit();
                    Add(c.P1);
                    current = c.P1;
                    break;
                case PathCommandKind.Quad:
                    if (!hasCurrentPoint) MoveTo(c.P1);
                    Commit();
                    AddQuad(current, c.P1, c.P2, Add);
                    current = c.P2;
                    break;
                case PathCommandKind.Cubic:
                    if (!hasCurrentPoint) MoveTo(c.P1);
                    Commit();
                    AddCubic(current, c.P1, c.P2, c.P3, Add);
                    current = c.P3;
                    break;
                case PathCommandKind.Close:
                    if (!hasCurrentPoint) break;
                    Commit();
                    current = subpathStart;
                    break;
            }
        }
        Commit();
        return double.IsInfinity(minX) ? RectD.Null : new RectD(minX, minY, maxX - minX, maxY - minY);
    }

    static void AddQuad(PointD p0, PointD p1, PointD p2, Action<PointD> add)
    {
        add(p2);
        static double? Extremum(double a, double b, double c)
        {
            double denominator = a - 2 * b + c;
            if (denominator == 0) return null;
            double t = (a - b) / denominator;
            return t > 0 && t < 1 ? t : null;
        }
        foreach (var t in new[] { Extremum(p0.X, p1.X, p2.X), Extremum(p0.Y, p1.Y, p2.Y) })
        {
            if (t is not { } v) continue;
            double u = 1 - v;
            add(new PointD(u * u * p0.X + 2 * u * v * p1.X + v * v * p2.X,
                           u * u * p0.Y + 2 * u * v * p1.Y + v * v * p2.Y));
        }
    }

    static void AddCubic(PointD p0, PointD p1, PointD p2, PointD p3, Action<PointD> add)
    {
        add(p3);
        PointD At(double t)
        {
            double u = 1 - t;
            double a = u * u * u, b = 3 * u * u * t, c = 3 * u * t * t, d = t * t * t;
            return new PointD(a * p0.X + b * p1.X + c * p2.X + d * p3.X, a * p0.Y + b * p1.Y + c * p2.Y + d * p3.Y);
        }
        foreach (var t in Extrema(p0.X, p1.X, p2.X, p3.X).Concat(Extrema(p0.Y, p1.Y, p2.Y, p3.Y))) add(At(t));
    }

    /// Parameters in (0, 1) where one coordinate of a cubic Bézier has zero derivative.
    static IEnumerable<double> Extrema(double p0, double p1, double p2, double p3)
    {
        // B'(t)/3 = a t² + b t + c
        double a = -p0 + 3 * p1 - 3 * p2 + p3;
        double b = 2 * (p0 - 2 * p1 + p2);
        double c = p1 - p0;
        var roots = new List<double>(2);
        const double epsilon = 1e-12;
        if (Math.Abs(a) < epsilon * (Math.Abs(b) + Math.Abs(c) + epsilon))
        {
            if (b != 0) roots.Add(-c / b);
        }
        else
        {
            double discriminant = b * b - 4 * a * c;
            if (discriminant == 0) roots.Add(-b / (2 * a));
            else if (discriminant > 0)
            {
                double sq = Math.Sqrt(discriminant);
                // Numerically stable form of the quadratic formula.
                double q = -0.5 * (b + Math.CopySign(sq, b));
                roots.Add(q / a);
                if (q != 0) roots.Add(c / q);
            }
        }
        return roots.Where(t => t > 0 && t < 1);
    }
}

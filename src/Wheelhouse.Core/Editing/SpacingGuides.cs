namespace Wheelhouse.Core;

/// What a <see cref="SpacingMeasurement"/> measures to.
public enum SpacingKind
{
    /// From the moving selection to the nearest element beside it.
    Neighbour,
    /// From the moving selection to the inside edge of the artboard or of an element containing it.
    Edge,
    /// Between two other elements, shown because it equals a neighbour distance.
    MatchingGap,
}

/// One distance to draw: a line from <see cref="Start"/> to <see cref="End"/> along its axis, at
/// <see cref="Position"/> on the other. Horizontal measurements are left–right gaps.
public readonly record struct SpacingMeasurement(bool IsHorizontal, double Start, double End, double Position, SpacingKind Kind)
{
    public double Distance => End - Start;
    public PointD StartPoint => Point(Start);
    public PointD EndPoint => Point(End);
    public PointD MidPoint => Point((Start + End) / 2);

    PointD Point(double along) => IsHorizontal ? new PointD(along, Position) : new PointD(Position, along);
}

/// Spacing guides for a selection being moved: how far it is from its nearest neighbour on each
/// side (or from the edge of whatever contains it, such as the artboard), which other gaps in the
/// same row or column match those distances, and the snap that makes a gap match. The same maths
/// as the Mac's SpacingGuides.
///
/// Everything works on bounding boxes in design coordinates. A "row" is the set of elements that
/// overlap the moving box vertically (for left–right gaps); a "column" is the same turned 90°.
public static class SpacingGuides
{
    const double Epsilon = 1e-6;

    /// How far to move <paramref name="moving"/> along one axis (x when <paramref name="horizontal"/>)
    /// so that a gap beside it equals another gap in its row, or so it sits exactly midway between
    /// its two neighbours. Returns the smallest such move within <paramref name="threshold"/>, or null.
    public static double? Snap(RectD moving, IReadOnlyList<RectD> others, bool horizontal, double threshold)
    {
        if (moving.IsNull) return null;
        var m = Orient(moving, horizontal);
        var row = Oriented(others, horizontal).Where(r => Across(m, r) is not null).ToList();
        var before = NearestBefore(m, row);
        var after = NearestAfter(m, row);
        if (before is null && after is null) return null;

        // Candidate left edges for the moving box.
        var targets = new List<double>();
        foreach (var gap in Gaps(row, m))
        {
            if (before is { } b) targets.Add(b.MaxX + gap.Size);
            if (after is { } a) targets.Add(a.MinX - gap.Size - m.Width);
        }
        if (before is { } left && after is { } right && right.MinX - left.MaxX >= m.Width)
        {
            targets.Add((left.MaxX + right.MinX - m.Width) / 2);
        }
        double? best = null;
        foreach (double target in targets)
        {
            double delta = target - m.MinX;
            if (Math.Abs(delta) <= threshold && (best is null || Math.Abs(delta) < Math.Abs(best.Value))) best = delta;
        }
        return best;
    }

    /// The distances to show for <paramref name="moving"/>: to the nearest thing on each of its four
    /// sides, plus every gap between other elements in its row or column that matches one of its
    /// neighbour distances to within <paramref name="tolerance"/>.
    public static List<SpacingMeasurement> Measurements(RectD moving, IReadOnlyList<RectD> others, RectD artboard, double tolerance)
    {
        var result = AxisMeasurements(moving, others, artboard, tolerance, horizontal: true);
        result.AddRange(AxisMeasurements(moving, others, artboard, tolerance, horizontal: false));
        return result;
    }

    // MARK: One axis
    // Everything below works left to right; the vertical axis runs it on transposed boxes.

    static List<SpacingMeasurement> AxisMeasurements(RectD moving, IReadOnlyList<RectD> others, RectD artboard, double tolerance, bool horizontal)
    {
        var found = new List<SpacingMeasurement>();
        if (moving.IsNull) return found;
        var m = Orient(moving, horizontal);
        var rects = Oriented(others, horizontal).ToList();
        var row = rects.Where(r => Across(m, r) is not null).ToList();
        var containers = rects.Where(r => Contains(r, m)).ToList();
        if (!artboard.IsNull && Contains(Orient(artboard, horizontal), m)) containers.Add(Orient(artboard, horizontal));

        void Add(double start, double end, double position, SpacingKind kind)
        {
            if (end - start > Epsilon) found.Add(new SpacingMeasurement(horizontal, start, end, position, kind));
        }

        // Before (left, or above): the nearest neighbour edge or container edge.
        (double Edge, double Position, SpacingKind Kind)? before = null;
        if (NearestBefore(m, row) is { } nb && Across(m, nb) is { } nbSpan) before = (nb.MaxX, nbSpan.Mid, SpacingKind.Neighbour);
        foreach (var c in containers)
        {
            if (c.MinX <= m.MinX + Epsilon && (before is null || c.MinX > before.Value.Edge + Epsilon)) before = (c.MinX, m.MidY, SpacingKind.Edge);
        }
        if (before is { } bf) Add(bf.Edge, m.MinX, bf.Position, bf.Kind);

        // After (right, or below).
        (double Edge, double Position, SpacingKind Kind)? after = null;
        if (NearestAfter(m, row) is { } na && Across(m, na) is { } naSpan) after = (na.MinX, naSpan.Mid, SpacingKind.Neighbour);
        foreach (var c in containers)
        {
            if (c.MaxX >= m.MaxX - Epsilon && (after is null || c.MaxX < after.Value.Edge - Epsilon)) after = (c.MaxX, m.MidY, SpacingKind.Edge);
        }
        if (after is { } af) Add(m.MaxX, af.Edge, af.Position, af.Kind);

        // Other gaps in the row that match a neighbour distance.
        var distances = found.Where(f => f.Kind == SpacingKind.Neighbour).Select(f => f.Distance).ToList();
        if (distances.Count > 0)
        {
            foreach (var gap in Gaps(row, m))
            {
                if (distances.Any(d => Math.Abs(d - gap.Size) <= tolerance)) Add(gap.Start, gap.End, gap.Position, SpacingKind.MatchingGap);
            }
        }
        return found;
    }

    readonly record struct Gap(double Start, double End, double Position)
    {
        public double Size => End - Start;
    }

    readonly record struct Span(double Lo, double Hi)
    {
        public double Mid => (Lo + Hi) / 2;
    }

    /// Gaps between neighbouring boxes of a row that overlap each other across it, leaving out any
    /// gap the moving box sits in.
    static List<Gap> Gaps(List<RectD> row, RectD m)
    {
        var result = new List<Gap>();
        for (int i = 0; i < row.Count; i++)
        {
            var a = row[i];
            (RectD Rect, Span Span)? next = null;
            for (int j = 0; j < row.Count; j++)
            {
                var b = row[j];
                if (j == i || b.MinX < a.MaxX - Epsilon || Across(a, b) is not { } span) continue;
                if (next is null || b.MinX < next.Value.Rect.MinX) next = (b, span);
            }
            if (next is not { } n || n.Rect.MinX - a.MaxX <= Epsilon) continue;
            // The moving box sits in this gap, so these two aren't neighbours any more.
            if (m.MinX < n.Rect.MinX - Epsilon && m.MaxX > a.MaxX + Epsilon) continue;
            var gap = new Gap(a.MaxX, n.Rect.MinX, n.Span.Mid);
            if (!result.Any(g => Math.Abs(g.Start - gap.Start) < Epsilon && Math.Abs(g.End - gap.End) < Epsilon &&
                                 Math.Abs(g.Position - gap.Position) < Epsilon))
            {
                result.Add(gap);
            }
        }
        return result;
    }

    static RectD? NearestBefore(RectD m, List<RectD> row)
    {
        RectD? best = null;
        foreach (var r in row)
        {
            if (r.MaxX <= m.MinX + Epsilon && (best is null || r.MaxX > best.Value.MaxX)) best = r;
        }
        return best;
    }

    static RectD? NearestAfter(RectD m, List<RectD> row)
    {
        RectD? best = null;
        foreach (var r in row)
        {
            if (r.MinX >= m.MaxX - Epsilon && (best is null || r.MinX < best.Value.MinX)) best = r;
        }
        return best;
    }

    /// Where two boxes overlap vertically. Boxes with no height (a horizontal line) count when they
    /// lie within the other's span.
    static Span? Across(RectD a, RectD b)
    {
        double lo = Math.Max(a.MinY, b.MinY), hi = Math.Min(a.MaxY, b.MaxY);
        bool flat = a.Height <= Epsilon || b.Height <= Epsilon;
        return hi - lo > Epsilon || (flat && hi >= lo - Epsilon) ? new Span(lo, hi) : null;
    }

    static bool Contains(RectD outer, RectD inner) =>
        outer.MinX <= inner.MinX + Epsilon && outer.MaxX >= inner.MaxX - Epsilon &&
        outer.MinY <= inner.MinY + Epsilon && outer.MaxY >= inner.MaxY - Epsilon;

    /// The box standardised, and turned so the measuring axis is x.
    static RectD Orient(RectD r, bool horizontal)
    {
        var s = r.Standardized;
        return horizontal ? s : new RectD(s.Y, s.X, s.Height, s.Width);
    }

    static IEnumerable<RectD> Oriented(IReadOnlyList<RectD> rects, bool horizontal) =>
        rects.Where(r => !r.IsNull).Select(r => Orient(r, horizontal));
}

namespace Wheelhouse.Core;

/// A glyph placed in an element's local space.
public sealed class PlacedGlyph
{
    internal PlacedGlyph(FaceData face, ushort glyph, AffineD transform, double advance, int line)
    {
        Face = face;
        Glyph = glyph;
        Transform = transform;
        Advance = advance;
        Line = line;
    }

    internal FaceData Face { get; }
    public ushort Glyph { get; }
    /// Glyph space (y down, as Skia's glyph outlines are; origin on the baseline at the pen
    /// position) to local space (y down). The Mac's glyph space is y-up, so its transforms carry a
    /// flip this one doesn't; the rotation and position are the same.
    public AffineD Transform { get; }
    public double Advance { get; }
    /// Which laid-out line the glyph is on.
    public int Line { get; }
}

/// How curved text bends. Points of the straight layout (unwrapped lines) map onto circles around
/// one centre: the first line's baseline has the signed <see cref="Radius"/> (positive arches up),
/// each line is centred on the arc, and <see cref="Offset"/> moves the result into the element's
/// box. The same maths as the Mac's TextLayout.Arc.
public sealed class TextArc
{
    internal TextArc(double radius, double firstBaseline, double[] lineCenters, double[] lineBaselines)
    {
        Radius = radius;
        FirstBaseline = firstBaseline;
        LineCenters = lineCenters;
        LineBaselines = lineBaselines;
    }

    public double Radius { get; }
    internal double FirstBaseline { get; }
    internal double[] LineCenters { get; }
    internal double[] LineBaselines { get; }
    /// Set once while laying out, before the layout is shared.
    public PointD Offset { get; internal set; }

    /// The circle's centre in local space.
    public PointD Center => new(Offset.X, FirstBaseline + Radius + Offset.Y);

    /// Where a point of the straight layout (on line <paramref name="line"/>) lands.
    public PointD Point(double x, double y, int line)
    {
        double rho = LineRadius(line);
        double u = x - LineCenters[line];
        double h = LineBaselines[line] - y;
        double angle = u / rho;
        var c = Center;
        return new PointD(c.X + (rho + h) * Math.Sin(angle), c.Y - (rho + h) * Math.Cos(angle));
    }

    /// The signed radius of line <paramref name="line"/>'s baseline, kept clear of the centre.
    public double LineRadius(int line)
    {
        double r = Radius + (FirstBaseline - LineBaselines[line]);
        double least = Math.Abs(Radius) * 0.1;
        return Radius > 0 ? Math.Max(r, least) : Math.Min(r, -least);
    }
}

using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using SkiaSharp;

namespace Wheelhouse.Core;

public enum PathCommandKind { Move, Line, Quad, Cubic, Close }

/// One absolute path segment. Arcs and shorthand SVG commands are normalised to these primitives
/// on import, so every path is easy to render, transform and re-export.
/// Points: Move/Line use P1. Quad: P1 = control, P2 = end. Cubic: P1, P2 = controls, P3 = end.
public readonly record struct PathCommand(PathCommandKind Kind, PointD P1, PointD P2, PointD P3)
{
    public static PathCommand Move(PointD p) => new(PathCommandKind.Move, p, default, default);
    public static PathCommand Line(PointD p) => new(PathCommandKind.Line, p, default, default);
    public static PathCommand Quad(PointD control, PointD end) => new(PathCommandKind.Quad, control, end, default);
    public static PathCommand Cubic(PointD c1, PointD c2, PointD end) => new(PathCommandKind.Cubic, c1, c2, end);
    public static readonly PathCommand Close = new(PathCommandKind.Close, default, default, default);

    /// The point the segment ends at (unused for Close).
    public PointD End => Kind switch
    {
        PathCommandKind.Quad => P2,
        PathCommandKind.Cubic => P3,
        _ => P1,
    };

    public PathCommand Applying(AffineD t) => Kind switch
    {
        PathCommandKind.Move or PathCommandKind.Line => this with { P1 = t.Transform(P1) },
        PathCommandKind.Quad => this with { P1 = t.Transform(P1), P2 = t.Transform(P2) },
        PathCommandKind.Cubic => this with { P1 = t.Transform(P1), P2 = t.Transform(P2), P3 = t.Transform(P3) },
        _ => this,
    };
}

/// An immutable sequence of path commands. Stored in documents as compact SVG path data.
public sealed class PathData : IEquatable<PathData>
{
    public static readonly PathData Empty = new([]);

    public ImmutableArray<PathCommand> Commands { get; }

    public PathData(IEnumerable<PathCommand> commands) { Commands = [.. commands]; }
    public PathData(ImmutableArray<PathCommand> commands) { Commands = commands.IsDefault ? [] : commands; }

    public bool IsEmpty => Commands.Length == 0;

    /// Parses SVG path data (throws <see cref="SvgPathException"/> on malformed input).
    public static PathData Parse(string svgPathData) => SvgPathParser.Parse(svgPathData);

    /// The path as a new SkiaSharp path (caller owns and disposes it).
    public SKPath ToSKPath(FillRule fillRule = FillRule.NonZero)
    {
        using var path = new SKPathBuilder { FillType = fillRule == FillRule.EvenOdd ? SKPathFillType.EvenOdd : SKPathFillType.Winding };
        bool hasCurrentPoint = false;
        foreach (var c in Commands)
        {
            switch (c.Kind)
            {
                case PathCommandKind.Move:
                    path.MoveTo(c.P1.ToSKPoint()); hasCurrentPoint = true; break;
                case PathCommandKind.Line:
                    if (hasCurrentPoint) path.LineTo(c.P1.ToSKPoint());
                    else { path.MoveTo(c.P1.ToSKPoint()); hasCurrentPoint = true; }
                    break;
                case PathCommandKind.Quad:
                    if (!hasCurrentPoint) { path.MoveTo(c.P1.ToSKPoint()); hasCurrentPoint = true; }
                    path.QuadTo(c.P1.ToSKPoint(), c.P2.ToSKPoint());
                    break;
                case PathCommandKind.Cubic:
                    if (!hasCurrentPoint) { path.MoveTo(c.P1.ToSKPoint()); hasCurrentPoint = true; }
                    path.CubicTo(c.P1.ToSKPoint(), c.P2.ToSKPoint(), c.P3.ToSKPoint());
                    break;
                case PathCommandKind.Close:
                    if (hasCurrentPoint) path.Close();
                    break;
            }
        }
        return path.Detach();
    }

    /// Builds path data from a SkiaSharp path (glyph outlines, shapes). Conics become quads.
    public static PathData FromSKPath(SKPath path)
    {
        var result = ImmutableArray.CreateBuilder<PathCommand>();
        using var iterator = path.CreateRawIterator();
        var pts = new SKPoint[4];
        SKPathVerb verb;
        while ((verb = iterator.Next(pts)) != SKPathVerb.Done)
        {
            switch (verb)
            {
                case SKPathVerb.Move: result.Add(PathCommand.Move(pts[0].ToPointD())); break;
                case SKPathVerb.Line: result.Add(PathCommand.Line(pts[1].ToPointD())); break;
                case SKPathVerb.Quad: result.Add(PathCommand.Quad(pts[1].ToPointD(), pts[2].ToPointD())); break;
                case SKPathVerb.Conic:
                    {
                        var quads = SKPath.ConvertConicToQuads(pts[0], pts[1], pts[2], iterator.ConicWeight(), 2);
                        for (int i = 1; i + 1 < quads.Length; i += 2)
                            result.Add(PathCommand.Quad(quads[i].ToPointD(), quads[i + 1].ToPointD()));
                        break;
                    }
                case SKPathVerb.Cubic:
                    result.Add(PathCommand.Cubic(pts[1].ToPointD(), pts[2].ToPointD(), pts[3].ToPointD())); break;
                case SKPathVerb.Close: result.Add(PathCommand.Close); break;
            }
        }
        return new PathData(result.ToImmutable());
    }

    /// Tight bounds of the geometry (not the control points); <see cref="RectD.Null"/> when empty.
    public RectD Bounds
    {
        get
        {
            if (IsEmpty) return RectD.Null;
            using var path = ToSKPath();
            var b = path.TightBounds;
            return new RectD(b.Left, b.Top, b.Width, b.Height);
        }
    }

    public PathData Applying(AffineD t) => new(Commands.Select(c => c.Applying(t)));

    /// SVG <c>d</c> attribute text using absolute commands.
    /// <paramref name="precision"/> = decimal places; null writes the exact (shortest round-tripping) value.
    public string SvgString(int? precision = 3)
    {
        var sb = new StringBuilder(Commands.Length * 24);
        string N(double v) => precision is { } p ? NumberFormat.Format(v, p) : NumberFormat.Exact(v);
        void P(PointD pt) { sb.Append(N(pt.X)).Append(',').Append(N(pt.Y)); }
        foreach (var c in Commands)
        {
            switch (c.Kind)
            {
                case PathCommandKind.Move: sb.Append('M'); P(c.P1); break;
                case PathCommandKind.Line: sb.Append('L'); P(c.P1); break;
                case PathCommandKind.Quad: sb.Append('Q'); P(c.P1); sb.Append(' '); P(c.P2); break;
                case PathCommandKind.Cubic: sb.Append('C'); P(c.P1); sb.Append(' '); P(c.P2); sb.Append(' '); P(c.P3); break;
                case PathCommandKind.Close: sb.Append('Z'); break;
            }
        }
        return sb.ToString();
    }

    public bool Equals(PathData? other) =>
        other is not null && (ReferenceEquals(this, other) || Commands.AsSpan().SequenceEqual(other.Commands.AsSpan()));
    public override bool Equals(object? obj) => obj is PathData other && Equals(other);
    public override int GetHashCode() => Commands.Length == 0 ? 0 : HashCode.Combine(Commands.Length, Commands[0], Commands[^1]);
    public static bool operator ==(PathData? a, PathData? b) => a is null ? b is null : a.Equals(b);
    public static bool operator !=(PathData? a, PathData? b) => !(a == b);
    public override string ToString() => SvgString();
}

/// Number formatting shared by SVG export and the document format.
public static class NumberFormat
{
    /// Shortest text that parses back to exactly the same double (like Swift's description).
    public static string Exact(double value)
    {
        if (!double.IsFinite(value)) return "0";
        if (value == Math.Round(value) && Math.Abs(value) < 1e15) return ((long)value).ToString(CultureInfo.InvariantCulture);
        return value.ToString("R", CultureInfo.InvariantCulture).Replace('E', 'e');
    }

    /// Formats a number compactly for SVG/JSON output: no trailing zeros, no "-0".
    public static string Format(double value, int precision = 3)
    {
        if (!double.IsFinite(value)) return "0";
        double factor = Math.Pow(10, precision);
        double rounded = Math.Round(value * factor, MidpointRounding.AwayFromZero) / factor;
        if (rounded == 0) rounded = 0; // normalise -0
        if (rounded == Math.Round(rounded) && Math.Abs(rounded) < 1e15) return ((long)rounded).ToString(CultureInfo.InvariantCulture);
        var s = rounded.ToString("F" + precision, CultureInfo.InvariantCulture);
        s = s.TrimEnd('0');
        if (s.EndsWith('.')) s = s[..^1];
        return s;
    }
}

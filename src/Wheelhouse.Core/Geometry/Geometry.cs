using System.Globalization;

namespace Wheelhouse.Core;

// Double-precision geometry with the same semantics as Core Graphics (CGPoint, CGSize, CGRect,
// CGAffineTransform), so code ported from the Mac version behaves identically.
// Design space is CSS pixels (1/96 inch), origin top-left, y pointing down.

/// A point in design (or local) coordinates.
public struct PointD : IEquatable<PointD>
{
    public double X;
    public double Y;

    public PointD(double x, double y) { X = x; Y = y; }

    public static readonly PointD Zero = new(0, 0);

    public readonly PointD Applying(AffineD t) => t.Transform(this);

    public readonly double DistanceTo(PointD other) => Math.Sqrt((X - other.X) * (X - other.X) + (Y - other.Y) * (Y - other.Y));

    public static PointD operator +(PointD a, PointD b) => new(a.X + b.X, a.Y + b.Y);
    public static PointD operator -(PointD a, PointD b) => new(a.X - b.X, a.Y - b.Y);
    public static PointD operator *(PointD a, double s) => new(a.X * s, a.Y * s);
    public static bool operator ==(PointD a, PointD b) => a.X == b.X && a.Y == b.Y;
    public static bool operator !=(PointD a, PointD b) => !(a == b);

    public readonly bool Equals(PointD other) => this == other;
    public override readonly bool Equals(object? obj) => obj is PointD p && this == p;
    public override readonly int GetHashCode() => HashCode.Combine(X, Y);
    public override readonly string ToString() => string.Create(CultureInfo.InvariantCulture, $"({X}, {Y})");
}

/// A width and height.
public struct SizeD : IEquatable<SizeD>
{
    public double Width;
    public double Height;

    public SizeD(double width, double height) { Width = width; Height = height; }

    public static readonly SizeD Zero = new(0, 0);

    public static bool operator ==(SizeD a, SizeD b) => a.Width == b.Width && a.Height == b.Height;
    public static bool operator !=(SizeD a, SizeD b) => !(a == b);

    public readonly bool Equals(SizeD other) => this == other;
    public override readonly bool Equals(object? obj) => obj is SizeD s && this == s;
    public override readonly int GetHashCode() => HashCode.Combine(Width, Height);
    public override readonly string ToString() => string.Create(CultureInfo.InvariantCulture, $"({Width} x {Height})");
}

/// A rectangle with CGRect semantics: min/max accessors standardise negative sizes,
/// <see cref="Null"/> is the empty "no rectangle" value, and <see cref="Contains(PointD)"/> is half-open.
public struct RectD : IEquatable<RectD>
{
    public double X;
    public double Y;
    public double Width;
    public double Height;

    public RectD(double x, double y, double width, double height)
    {
        X = x; Y = y; Width = width; Height = height;
    }

    public RectD(PointD origin, SizeD size) : this(origin.X, origin.Y, size.Width, size.Height) { }

    public static readonly RectD Zero = new(0, 0, 0, 0);

    /// Core Graphics' null rectangle (result of intersecting disjoint rectangles, bounds of nothing).
    public static readonly RectD Null = new(double.PositiveInfinity, double.PositiveInfinity, 0, 0);

    /// The unit rectangle (0, 0, 1, 1), used for image crops.
    public static readonly RectD Unit = new(0, 0, 1, 1);

    public PointD Origin
    {
        readonly get => new(X, Y);
        set { X = value.X; Y = value.Y; }
    }

    public SizeD Size
    {
        readonly get => new(Width, Height);
        set { Width = value.Width; Height = value.Height; }
    }

    public readonly bool IsNull => double.IsInfinity(X) || double.IsInfinity(Y);
    public readonly bool IsEmpty => IsNull || Width == 0 || Height == 0;

    public readonly double MinX => Width >= 0 ? X : X + Width;
    public readonly double MaxX => Width >= 0 ? X + Width : X;
    public readonly double MidX => X + Width / 2;
    public readonly double MinY => Height >= 0 ? Y : Y + Height;
    public readonly double MaxY => Height >= 0 ? Y + Height : Y;
    public readonly double MidY => Y + Height / 2;

    public readonly PointD Center => new(MidX, MidY);

    public readonly RectD Standardized => new(MinX, MinY, Math.Abs(Width), Math.Abs(Height));

    /// Smallest rectangle with integer coordinates containing this one.
    public readonly RectD Integral
    {
        get
        {
            if (IsNull) return this;
            double minX = Math.Floor(MinX), minY = Math.Floor(MinY);
            double maxX = Math.Ceiling(MaxX), maxY = Math.Ceiling(MaxY);
            return new RectD(minX, minY, maxX - minX, maxY - minY);
        }
    }

    public readonly RectD InsetBy(double dx, double dy)
    {
        if (IsNull) return this;
        var r = Standardized;
        var result = new RectD(r.X + dx, r.Y + dy, r.Width - 2 * dx, r.Height - 2 * dy);
        return result.Width < 0 || result.Height < 0 ? Null : result;
    }

    public readonly RectD OffsetBy(double dx, double dy) => IsNull ? this : new RectD(X + dx, Y + dy, Width, Height);

    public readonly RectD Union(RectD other)
    {
        if (IsNull) return other;
        if (other.IsNull) return this;
        double minX = Math.Min(MinX, other.MinX), minY = Math.Min(MinY, other.MinY);
        double maxX = Math.Max(MaxX, other.MaxX), maxY = Math.Max(MaxY, other.MaxY);
        return new RectD(minX, minY, maxX - minX, maxY - minY);
    }

    public readonly RectD Intersection(RectD other)
    {
        if (IsNull || other.IsNull) return Null;
        double minX = Math.Max(MinX, other.MinX), minY = Math.Max(MinY, other.MinY);
        double maxX = Math.Min(MaxX, other.MaxX), maxY = Math.Min(MaxY, other.MaxY);
        if (maxX < minX || maxY < minY) return Null;
        return new RectD(minX, minY, maxX - minX, maxY - minY);
    }

    public readonly bool Intersects(RectD other) => !Intersection(other).IsNull;

    /// Half-open containment, like CGRect.contains(_:): min edges inclusive, max edges exclusive.
    public readonly bool Contains(PointD p) =>
        !IsNull && p.X >= MinX && p.X < MaxX && p.Y >= MinY && p.Y < MaxY;

    public readonly bool Contains(RectD other) =>
        !IsNull && !other.IsNull && other.MinX >= MinX && other.MaxX <= MaxX && other.MinY >= MinY && other.MaxY <= MaxY;

    /// Bounding box of the four transformed corners.
    public readonly RectD Applying(AffineD t)
    {
        if (IsNull) return this;
        return Enclosing([
            new PointD(MinX, MinY).Applying(t), new PointD(MaxX, MinY).Applying(t),
            new PointD(MaxX, MaxY).Applying(t), new PointD(MinX, MaxY).Applying(t),
        ]);
    }

    /// Smallest rectangle containing every point (Null for no points).
    public static RectD Enclosing(IEnumerable<PointD> points)
    {
        bool any = false;
        double minX = 0, minY = 0, maxX = 0, maxY = 0;
        foreach (var p in points)
        {
            if (!any) { minX = maxX = p.X; minY = maxY = p.Y; any = true; continue; }
            minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y);
        }
        return any ? new RectD(minX, minY, maxX - minX, maxY - minY) : Null;
    }

    public static bool operator ==(RectD a, RectD b) =>
        (a.IsNull && b.IsNull) || (a.X == b.X && a.Y == b.Y && a.Width == b.Width && a.Height == b.Height);
    public static bool operator !=(RectD a, RectD b) => !(a == b);

    public readonly bool Equals(RectD other) => this == other;
    public override readonly bool Equals(object? obj) => obj is RectD r && this == r;
    public override readonly int GetHashCode() => IsNull ? 0 : HashCode.Combine(X, Y, Width, Height);
    public override readonly string ToString() =>
        IsNull ? "Null" : string.Create(CultureInfo.InvariantCulture, $"({X}, {Y}, {Width} x {Height})");
}

/// An affine transform with CGAffineTransform's layout and semantics:
/// x' = A·x + C·y + Tx,  y' = B·x + D·y + Ty.
/// <see cref="Translated"/>, <see cref="Rotated"/> and <see cref="Scaled"/> prepend the new operation
/// (like CGAffineTransform.translatedBy etc.), so chains read in the same order as the Swift code.
public readonly struct AffineD : IEquatable<AffineD>
{
    public readonly double A, B, C, D, Tx, Ty;

    public AffineD(double a, double b, double c, double d, double tx, double ty)
    {
        A = a; B = b; C = c; D = d; Tx = tx; Ty = ty;
    }

    public static readonly AffineD Identity = new(1, 0, 0, 1, 0, 0);

    public static AffineD Translation(double tx, double ty) => new(1, 0, 0, 1, tx, ty);
    public static AffineD Scale(double sx, double sy) => new(sx, 0, 0, sy, 0, 0);
    /// Rotation by <paramref name="radians"/>; positive is clockwise on screen in y-down space.
    public static AffineD Rotation(double radians)
    {
        double cos = Math.Cos(radians), sin = Math.Sin(radians);
        return new AffineD(cos, sin, -sin, cos, 0, 0);
    }

    public bool IsIdentity => this == Identity;

    /// CGAffineTransform.translatedBy: translate first, then this transform.
    public AffineD Translated(double tx, double ty) => Translation(tx, ty).Concat(this);
    /// CGAffineTransform.rotated(by:): rotate first, then this transform.
    public AffineD Rotated(double radians) => Rotation(radians).Concat(this);
    /// CGAffineTransform.scaledBy: scale first, then this transform.
    public AffineD Scaled(double sx, double sy) => Scale(sx, sy).Concat(this);

    /// CGAffineTransform.concatenating: apply this transform, then <paramref name="other"/>.
    public AffineD Concat(AffineD other) => new(
        A * other.A + B * other.C,
        A * other.B + B * other.D,
        C * other.A + D * other.C,
        C * other.B + D * other.D,
        Tx * other.A + Ty * other.C + other.Tx,
        Tx * other.B + Ty * other.D + other.Ty);

    public double Determinant => A * D - B * C;

    /// The inverse, or the transform itself when it is not invertible (as Core Graphics does).
    public AffineD Inverted()
    {
        double det = Determinant;
        if (det == 0 || !double.IsFinite(det)) return this;
        return new AffineD(
            D / det, -B / det, -C / det, A / det,
            (C * Ty - D * Tx) / det,
            (B * Tx - A * Ty) / det);
    }

    public PointD Transform(PointD p) => new(A * p.X + C * p.Y + Tx, B * p.X + D * p.Y + Ty);

    /// Transforms a direction (ignores translation).
    public PointD TransformVector(PointD v) => new(A * v.X + C * v.Y, B * v.X + D * v.Y);

    public static bool operator ==(AffineD l, AffineD r) =>
        l.A == r.A && l.B == r.B && l.C == r.C && l.D == r.D && l.Tx == r.Tx && l.Ty == r.Ty;
    public static bool operator !=(AffineD l, AffineD r) => !(l == r);

    public bool Equals(AffineD other) => this == other;
    public override bool Equals(object? obj) => obj is AffineD t && this == t;
    public override int GetHashCode() => HashCode.Combine(A, B, C, D, Tx, Ty);
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"[{A} {B} {C} {D} {Tx} {Ty}]");
}

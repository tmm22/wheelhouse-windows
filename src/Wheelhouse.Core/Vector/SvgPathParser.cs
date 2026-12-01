using System.Globalization;
using System.Text;

namespace Wheelhouse.Core;

public sealed class SvgPathException : FormatException
{
    public SvgPathException(string message) : base(message) { }

    public static SvgPathException UnexpectedCharacter(char c, int offset) =>
        new($"Unexpected character '{c}' at offset {offset} in path data.");
    public static SvgPathException MissingNumber(char command) =>
        new($"Missing number for path command '{command}'.");
}

/// Parses SVG path data (<c>d</c> attributes) into absolute <see cref="PathCommand"/>s.
/// Supports the full SVG 1.1 grammar: M L H V C S Q T A Z in absolute and relative forms,
/// implicit command repetition, compact number syntax (<c>1.5.5</c>, <c>1e-3</c>, <c>-1-2</c>) and arc flags.
public static class SvgPathParser
{
    public static PathData Parse(string text)
    {
        var scanner = new NumberScanner(Encoding.UTF8.GetBytes(text));
        var commands = new List<PathCommand>();
        var current = PointD.Zero;
        var subpathStart = PointD.Zero;
        PointD? lastCubicControl = null;
        PointD? lastQuadControl = null;
        byte command = 0;

        while (true)
        {
            scanner.SkipSeparators();
            if (scanner.Peek() is not { } b) break;
            if (IsCommandLetter(b))
            {
                command = b;
                scanner.Advance();
            }
            else if (command == 0)
            {
                throw SvgPathException.UnexpectedCharacter((char)b, scanner.Index);
            }
            else if (command == (byte)'M') command = (byte)'L'; // implicit lineto after moveto
            else if (command == (byte)'m') command = (byte)'l';
            else if (command is (byte)'Z' or (byte)'z')
            {
                throw SvgPathException.UnexpectedCharacter((char)b, scanner.Index);
            }

            bool relative = command >= (byte)'a';
            byte upper = relative ? (byte)(command - 32) : command;
            char letter = (char)command;

            double Number() => scanner.Number() ?? throw SvgPathException.MissingNumber(letter);
            PointD Point()
            {
                double x = Number(), y = Number();
                return relative ? new PointD(current.X + x, current.Y + y) : new PointD(x, y);
            }

            switch ((char)upper)
            {
                case 'M':
                    {
                        var p = Point();
                        commands.Add(PathCommand.Move(p));
                        current = p; subpathStart = p;
                        lastCubicControl = null; lastQuadControl = null;
                        break;
                    }
                case 'L':
                    {
                        var p = Point();
                        commands.Add(PathCommand.Line(p));
                        current = p;
                        lastCubicControl = null; lastQuadControl = null;
                        break;
                    }
                case 'H':
                    {
                        double x = Number();
                        var p = new PointD(relative ? current.X + x : x, current.Y);
                        commands.Add(PathCommand.Line(p));
                        current = p;
                        lastCubicControl = null; lastQuadControl = null;
                        break;
                    }
                case 'V':
                    {
                        double y = Number();
                        var p = new PointD(current.X, relative ? current.Y + y : y);
                        commands.Add(PathCommand.Line(p));
                        current = p;
                        lastCubicControl = null; lastQuadControl = null;
                        break;
                    }
                case 'C':
                    {
                        var c1 = Point(); var c2 = Point(); var p = Point();
                        commands.Add(PathCommand.Cubic(c1, c2, p));
                        current = p; lastCubicControl = c2; lastQuadControl = null;
                        break;
                    }
                case 'S':
                    {
                        var c1 = Reflect(lastCubicControl, current);
                        var c2 = Point(); var p = Point();
                        commands.Add(PathCommand.Cubic(c1, c2, p));
                        current = p; lastCubicControl = c2; lastQuadControl = null;
                        break;
                    }
                case 'Q':
                    {
                        var c = Point(); var p = Point();
                        commands.Add(PathCommand.Quad(c, p));
                        current = p; lastQuadControl = c; lastCubicControl = null;
                        break;
                    }
                case 'T':
                    {
                        var c = Reflect(lastQuadControl, current);
                        var p = Point();
                        commands.Add(PathCommand.Quad(c, p));
                        current = p; lastQuadControl = c; lastCubicControl = null;
                        break;
                    }
                case 'A':
                    {
                        double rx = Number(), ry = Number(), rotation = Number();
                        if (scanner.Flag() is not { } large || scanner.Flag() is not { } sweep)
                            throw SvgPathException.MissingNumber(letter);
                        var p = Point();
                        commands.AddRange(ArcToCubics(current, p, rx, ry, rotation, large, sweep));
                        current = p;
                        lastCubicControl = null; lastQuadControl = null;
                        break;
                    }
                case 'Z':
                    commands.Add(PathCommand.Close);
                    current = subpathStart;
                    lastCubicControl = null; lastQuadControl = null;
                    break;
                default:
                    throw SvgPathException.UnexpectedCharacter(letter, scanner.Index);
            }
        }
        return new PathData(commands);
    }

    static bool IsCommandLetter(byte b) => (char)b is 'M' or 'm' or 'L' or 'l' or 'H' or 'h' or 'V' or 'v'
        or 'C' or 'c' or 'S' or 's' or 'Q' or 'q' or 'T' or 't' or 'A' or 'a' or 'Z' or 'z';

    static PointD Reflect(PointD? control, PointD p) =>
        control is { } c ? new PointD(2 * p.X - c.X, 2 * p.Y - c.Y) : p;

    /// Converts an SVG elliptical arc to cubic Béziers (SVG 1.1 implementation notes, F.6.5).
    public static List<PathCommand> ArcToCubics(PointD p0, PointD p1, double rxIn, double ryIn,
                                                double xAxisRotation, bool largeArc, bool sweep)
    {
        if (p0 == p1) return [];
        double rx = Math.Abs(rxIn), ry = Math.Abs(ryIn);
        if (rx == 0 || ry == 0) return [PathCommand.Line(p1)];

        double phi = xAxisRotation * Math.PI / 180;
        double cosPhi = Math.Cos(phi), sinPhi = Math.Sin(phi);
        double dx = (p0.X - p1.X) / 2, dy = (p0.Y - p1.Y) / 2;
        double x1p = cosPhi * dx + sinPhi * dy;
        double y1p = -sinPhi * dx + cosPhi * dy;

        double lambda = x1p * x1p / (rx * rx) + y1p * y1p / (ry * ry);
        if (lambda > 1)
        {
            double s = Math.Sqrt(lambda);
            rx *= s; ry *= s;
        }

        double num = rx * rx * ry * ry - rx * rx * y1p * y1p - ry * ry * x1p * x1p;
        double den = rx * rx * y1p * y1p + ry * ry * x1p * x1p;
        double coef = den == 0 ? 0 : Math.Sqrt(Math.Max(0, num / den));
        if (largeArc == sweep) coef = -coef;
        double cxp = coef * (rx * y1p / ry);
        double cyp = coef * -(ry * x1p / rx);
        double cx = cosPhi * cxp - sinPhi * cyp + (p0.X + p1.X) / 2;
        double cy = sinPhi * cxp + cosPhi * cyp + (p0.Y + p1.Y) / 2;

        static double Angle(double ux, double uy, double vx, double vy)
        {
            double dot = ux * vx + uy * vy;
            double len = Math.Sqrt(ux * ux + uy * uy) * Math.Sqrt(vx * vx + vy * vy);
            double a = Math.Acos(Math.Max(-1, Math.Min(1, dot / len)));
            if (ux * vy - uy * vx < 0) a = -a;
            return a;
        }
        double theta1 = Angle(1, 0, (x1p - cxp) / rx, (y1p - cyp) / ry);
        double delta = Angle((x1p - cxp) / rx, (y1p - cyp) / ry, (-x1p - cxp) / rx, (-y1p - cyp) / ry);
        if (!sweep && delta > 0) delta -= 2 * Math.PI;
        if (sweep && delta < 0) delta += 2 * Math.PI;

        int segments = Math.Max(1, (int)Math.Ceiling(Math.Abs(delta) / (Math.PI / 2)));
        double step = delta / segments;
        double k = 4.0 / 3.0 * Math.Tan(step / 4);
        var result = new List<PathCommand>(segments);
        double t = theta1;

        PointD PointOnEllipse(double a) => new(
            cx + rx * Math.Cos(a) * cosPhi - ry * Math.Sin(a) * sinPhi,
            cy + rx * Math.Cos(a) * sinPhi + ry * Math.Sin(a) * cosPhi);
        PointD Derivative(double a) => new(
            -rx * Math.Sin(a) * cosPhi - ry * Math.Cos(a) * sinPhi,
            -rx * Math.Sin(a) * sinPhi + ry * Math.Cos(a) * cosPhi);

        for (int i = 0; i < segments; i++)
        {
            double t2 = t + step;
            PointD a = PointOnEllipse(t), b = PointOnEllipse(t2);
            PointD da = Derivative(t), db = Derivative(t2);
            var c1 = new PointD(a.X + k * da.X, a.Y + k * da.Y);
            var c2 = new PointD(b.X - k * db.X, b.Y - k * db.Y);
            result.Add(PathCommand.Cubic(c1, c2, i == segments - 1 ? p1 : b));
            t = t2;
        }
        return result;
    }
}

/// Fast scanner for SVG number lists (shared by path data, transforms and point lists).
public struct NumberScanner
{
    readonly byte[] bytes;
    public int Index;

    public NumberScanner(byte[] bytes) { this.bytes = bytes; Index = 0; }
    public NumberScanner(string text) : this(Encoding.UTF8.GetBytes(text)) { }

    public readonly byte? Peek() => Index < bytes.Length ? bytes[Index] : null;
    public void Advance() => Index++;

    public void SkipSeparators()
    {
        while (Index < bytes.Length)
        {
            switch (bytes[Index])
            {
                case 0x20 or 0x09 or 0x0A or 0x0D or 0x0C or (byte)',': Index++; break;
                default: return;
            }
        }
    }

    /// Arc flags may be written without separators ("a1 1 0 00 1 1").
    public bool? Flag()
    {
        SkipSeparators();
        if (Peek() is not { } b) return null;
        if (b == (byte)'0') { Index++; return false; }
        if (b == (byte)'1') { Index++; return true; }
        return null;
    }

    public double? Number()
    {
        SkipSeparators();
        int start = Index;
        int i = Index;
        if (i < bytes.Length && (bytes[i] == (byte)'+' || bytes[i] == (byte)'-')) i++;
        bool sawDigit = false;
        while (i < bytes.Length && IsDigit(bytes[i])) { i++; sawDigit = true; }
        if (i < bytes.Length && bytes[i] == (byte)'.')
        {
            i++;
            while (i < bytes.Length && IsDigit(bytes[i])) { i++; sawDigit = true; }
        }
        if (!sawDigit) { Index = start; return null; }
        if (i < bytes.Length && (bytes[i] == (byte)'e' || bytes[i] == (byte)'E'))
        {
            int j = i + 1;
            if (j < bytes.Length && (bytes[j] == (byte)'+' || bytes[j] == (byte)'-')) j++;
            if (j < bytes.Length && IsDigit(bytes[j]))
            {
                while (j < bytes.Length && IsDigit(bytes[j])) j++;
                i = j;
            }
        }
        Index = i;
        var text = Encoding.ASCII.GetString(bytes, start, i - start);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    static bool IsDigit(byte b) => b >= 0x30 && b <= 0x39;

    /// Parses every number in a string, e.g. a <c>points</c> or <c>viewBox</c> attribute.
    public static List<double> Numbers(string text)
    {
        var scanner = new NumberScanner(text);
        var values = new List<double>();
        while (true)
        {
            scanner.SkipSeparators();
            if (scanner.Peek() is null) break;
            if (scanner.Number() is { } v) values.Add(v); else scanner.Advance();
        }
        return values;
    }
}

using System.Globalization;
using System.Text;
using SkiaSharp;
using HB = HarfBuzzSharp;

namespace Wheelhouse.Core;

/// Lays out a text element (wrapping, alignment, letter spacing, line height). Coordinates are local
/// to the element box, origin top-left, y down — the same space the renderer and SVG exporter use.
///
/// The Mac version uses Core Text; this is a re-implementation on HarfBuzz (shaping: kerning,
/// ligatures, complex scripts) and SkiaSharp (drawing) that reproduces Core Text's framesetter
/// numerically, so a document lays out the same on both platforms:
/// • lines wrap at the box width — after spaces, after hyphens/dashes/slashes, between ideographs,
///   and inside a word that alone is too wide; trailing spaces hang past the margin;
/// • explicit breaks: \n, \r\n, \r, U+2028, U+2029 (text ending in a newline gets an empty line);
/// • line spacing: each line is (round(ascent) + round(descent)) × lineHeight + round(leading) tall,
///   with its baseline round(descent) above its bottom, using the largest metrics of the fonts on
///   the line — exactly what Core Text does with a line-height multiple;
/// • letter spacing adds its value after every character (Core Text's kern attribute);
/// • justified lines (all but each paragraph's last) stretch spaces, then letters, like Core Text;
/// • characters the font lacks use the system's fallback fonts (emoji, CJK, symbols…);
/// • right-to-left scripts are ordered with a simplified Unicode bidi algorithm.
///
/// Curved text (<see cref="TextContent.Curve"/>) is laid out on one line per paragraph without
/// wrapping, then each glyph is turned to sit on an arc (<see cref="TextArc"/>); its box is the
/// arc's own size, whatever the width is. Drawing, with text effects and gradients, is in
/// TextDrawing.cs.
///
/// Layouts are cached by content and width, so constructing one for every frame is cheap.
public sealed partial class TextLayout
{
    /// The width curved text is laid out in (unwrapped: one line per paragraph).
    const double CurvedLayoutWidth = 100_000;

    public TextContent Content { get; }
    /// Wrapping width (at least 1). Curved text: the arc's width.
    public double Width { get; }
    /// Width × height actually used by the laid-out lines (curved text: the arc's box).
    public SizeD Size => data.Size;
    /// The resolved font (see <see cref="FontResolver.Font"/>). Owned by this layout.
    public SKFont Font => font.Value;
    public int LineCount => data.Lines.Length;
    /// Baseline origin of each line in local (y-down) coordinates (before any curve).
    public IReadOnlyList<PointD> LineOrigins => data.Origins;
    /// The text of each laid-out line (for SVG &lt;tspan&gt; export), without line breaks.
    public IReadOnlyList<string> LineStrings => data.Strings;
    /// Where each line's text sits in <see cref="TextContent.DisplayText"/> (UTF-16 offset and length,
    /// line breaks excluded).
    public IReadOnlyList<(int Start, int Length)> LineRanges => data.Ranges;
    /// Every glyph, where it is drawn.
    public IReadOnlyList<PlacedGlyph> Glyphs => data.Placed.Value;
    /// For curved text: the arc's geometry (null when straight).
    public TextArc? Arc => data.Arc;

    readonly LayoutData data;
    /// The computed layout (shared between equal layouts); exposed to the tests.
    internal LayoutData Data => data;
    readonly Lazy<SKFont> font;

    public TextLayout(TextContent content, double width)
    {
        // A snapshot, like the Swift struct: later edits to the element don't change this layout.
        Content = (TextContent)content.Copy();
        // At least 1; an unbounded width lays out like NaturalSize does. Curved text ignores the
        // width, so all its widths share one layout.
        double layoutWidth = Content.IsCurved ? CurvedLayoutWidth : double.IsNaN(width) ? 1 : Math.Clamp(width, 1, 100_000);
        data = LayoutCache.Get(Content, layoutWidth);
        Width = data.Arc is not null ? data.Size.Width : layoutWidth;
        font = new Lazy<SKFont>(() => FontResolver.Font(Content));
    }

    /// Bounds of everything <see cref="Draw(SKCanvas)"/> paints, in local coordinates: glyphs
    /// (which may overflow the box), their outline stroke, underline/strikethrough, and how far a
    /// text effect reaches past them.
    public RectD InkBounds
    {
        get
        {
            var glyphs = data.Glyphs.Value;
            var bounds = glyphs.Outlines.IsEmpty ? SKRect.Empty : glyphs.Outlines.Bounds;
            if (glyphs.ColorGlyphs is { } color) bounds = Union(bounds, color.Bounds);
            foreach (var polygon in data.Decorations) bounds = Union(bounds, RectD.Enclosing(polygon).ToSKRect());
            if (bounds.IsEmpty) return RectD.Null;
            float outset = Content.Outline is { Width: > 0 } outline ? (float)(outline.Width * 5) : 0;
            double reach = TextEffectRecipe.Outset(Content);
            if (reach > 0)
            {
                // Effects reach from the letters' typographic box (a background starts at the
                // line's full height, not at the tops of the letters).
                bounds = Union(bounds, TypographicBounds().ToSKRect());
                outset += (float)reach;
            }
            bounds.Inflate(outset, outset);
            return bounds.ToRectD();
        }
    }

    static SKRect Union(SKRect a, SKRect b)
    {
        if (a.IsEmpty) return b;
        if (b.IsEmpty) return a;
        a.Union(b);
        return a;
    }

    /// Every line's box from ascent to descent (curved text: the arc's box, which holds them all).
    RectD TypographicBounds()
    {
        if (data.Arc is not null) return new RectD(0, 0, Size.Width, Size.Height);
        double ascent = data.BaseFace.Ascent * data.FontSize, descent = data.BaseFace.Descent * data.FontSize;
        var bounds = RectD.Null;
        foreach (var line in data.Lines)
        {
            if (line.Width <= 0) continue;
            bounds = bounds.Union(new RectD(line.Origin.X, line.Origin.Y - ascent, line.Width, ascent + descent));
        }
        return bounds;
    }

    /// Width of a laid-out line excluding trailing whitespace.
    public double LineWidth(int index) => data.Lines[index].Width;

    /// Glyph outlines (plus underline/strikethrough shapes) in local coordinates, for text-to-outlines
    /// export and effects. Uses exactly the glyphs and positions <see cref="Draw(SKCanvas)"/> uses.
    /// Caller disposes.
    public SKPath OutlinePath() => new(data.Outline.Value);

    /// Underline and strikethrough shapes in local coordinates (bent along the arc for curved text).
    /// Caller disposes.
    public SKPath DecorationPath()
    {
        using var builder = new SKPathBuilder();
        AddDecorations(builder, data.Decorations);
        return builder.Detach();
    }

    static void AddDecorations(SKPathBuilder builder, PointD[][] polygons)
    {
        foreach (var polygon in polygons) builder.AddPoly(polygon.Select(p => p.ToSKPoint()).ToArray(), true);
    }

    /// Each line's box of letters (baseline − ascent to baseline + descent, line start to end),
    /// grown by <paramref name="padX"/> and <paramref name="padY"/> and with corners rounded by
    /// <paramref name="roundness"/> (0…1). Bent along the arc for curved text. Used by the
    /// Background effect. Caller disposes.
    public SKPath BackgroundPath(double padX, double padY, double roundness)
    {
        double ascent = data.BaseFace.Ascent * data.FontSize, descent = data.BaseFace.Descent * data.FontSize;
        SKPath? result = null;
        for (int i = 0; i < data.Lines.Length; i++)
        {
            var line = data.Lines[i];
            double w = line.Width;
            if (w <= 0) continue;
            var origin = line.Origin;
            var box = new RectD(origin.X - padX, origin.Y - ascent - padY, w + 2 * padX, ascent + descent + 2 * padY);
            // Rounded corners: shrink by the radius, then grow back with a round stroke.
            double radius = Math.Clamp(roundness, 0, 1) * Math.Min(box.Width, box.Height) / 2 * 0.999;
            var inner = box.InsetBy(radius, radius);
            PointD[] polygon = data.Arc is { } arc
                ? Bend(inner, i, arc, data.FontSize * 0.1)
                : [new(inner.MinX, inner.MinY), new(inner.MaxX, inner.MinY), new(inner.MaxX, inner.MaxY), new(inner.MinX, inner.MaxY)];
            using var builder = new SKPathBuilder();
            builder.AddPoly(polygon.Select(p => p.ToSKPoint()).ToArray(), true);
            var shape = builder.Detach();
            if (radius > 0)
            {
                using var stroke = RoundStroke(radius * 2);
                using var grown = stroke.GetFillPath(shape);
                var rounded = grown is null ? null : shape.Op(grown, SKPathOp.Union);
                if (rounded is not null)
                {
                    shape.Dispose();
                    shape = rounded;
                }
            }
            if (result is null)
            {
                result = shape;
                continue;
            }
            var merged = result.Op(shape, SKPathOp.Union);
            shape.Dispose();
            if (merged is not null)
            {
                result.Dispose();
                result = merged;
            }
        }
        return result ?? new SKPath();
    }

    /// A paint that strokes outlines with round caps and joins (effects' strokes and grown boxes).
    internal static SKPaint RoundStroke(double width) => new()
    {
        IsAntialias = true,
        Style = SKPaintStyle.Stroke,
        StrokeWidth = (float)width,
        StrokeCap = SKStrokeCap.Round,
        StrokeJoin = SKStrokeJoin.Round,
        StrokeMiter = 10,
    };

    /// A straight-layout rectangle bent along the arc, as a polygon.
    static PointD[] Bend(RectD r, int line, TextArc arc, double step)
    {
        int n = Math.Max(2, (int)Math.Ceiling(r.Width / Math.Max(step, 0.5)) + 1);
        var points = new PointD[n * 2];
        for (int k = 0; k < n; k++)
        {
            double x = r.MinX + r.Width * k / (n - 1);
            points[k] = arc.Point(x, r.MinY, line);
            points[2 * n - 1 - k] = arc.Point(x, r.MaxY, line);
        }
        return points;
    }

    /// The signed radius for a curve setting: at 100 the arc is twice the font size across, and
    /// long text bends at most into (nearly) a full circle.
    public static double CurveRadius(double curve, double fontSize, double longestLine)
    {
        double c = Math.Clamp(curve, -100, 100) / 100;
        if (!(Math.Abs(c) > 0.001)) return double.PositiveInfinity;
        double r = Math.Max(Math.Max(2 * fontSize / Math.Abs(c), longestLine / (2 * Math.PI * 0.94)), 1);
        return c > 0 ? r : -r;
    }

    /// Size of the text without wrapping (longest line × total height). Curved text: its arc's box.
    public static SizeD NaturalSize(TextContent content)
    {
        var layout = new TextLayout(content, 100_000);
        if (layout.Arc is not null) return layout.Size;
        double maxWidth = 0;
        for (int i = 0; i < layout.LineCount; i++) maxWidth = Math.Max(maxWidth, layout.LineWidth(i));
        return new SizeD(Math.Max(maxWidth, content.FontSize * 0.6), layout.Size.Height);
    }

    /// How lines of the content's own font are spaced, in points: <c>Advance</c> is the distance
    /// from one baseline to the next ((round(ascent) + round(descent)) × line height + round(leading)),
    /// <c>FirstBaseline</c> the distance from the top of the box to the first baseline (the extra
    /// line height goes above each line, as in Core Text). Lines that need taller fallback fonts
    /// (emoji, other scripts) are spaced further apart. The in-place text editor uses this to put
    /// its lines exactly where the canvas draws them.
    public static (double Advance, double FirstBaseline) LineSpacing(TextContent content)
    {
        double size = double.IsFinite(content.FontSize) ? Math.Max(0, content.FontSize) : 0;
        double multiple = double.IsFinite(content.LineHeight) ? content.LineHeight : 1;
        var (ascent, descent, leading) = FaceData.For(FontResolver.Typeface(content)).RoundedLineMetrics(size);
        return ((ascent + descent) * multiple + leading, (ascent + descent) * multiple - descent);
    }

    /// Whether any glyph comes from a colour font (emoji), which is drawn as text rather than outlines.
    internal bool HasColorGlyphs => data.Glyphs.Value.ColorGlyphs is not null;

    /// Drops cached layouts (FontResolver.Refresh calls this after fonts change).
    public static void ClearCache() => LayoutCache.Clear();

    // MARK: - Curves

    /// Underline/strikethrough bands per line (from the base font's metrics): rectangles, or bent
    /// along the arc.
    static PointD[][] DecorationPolygons(TextContent content, FaceData face, double size, IReadOnlyList<Line> lines, TextArc? arc)
    {
        if (!(content.Underline || content.Strikethrough) || content.DisplayText.Length == 0) return [];
        double thickness = Math.Max(1, face.UnderlineThickness * size);
        double underlineY = -face.UnderlinePosition * size;
        double strikeY = -face.XHeight * size / 2 - thickness / 2;
        var result = new List<PointD[]>();
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Width <= 0) continue;
            if (content.Underline) result.Add(Band(new RectD(line.Origin.X, line.Origin.Y + underlineY, line.Width, thickness), i));
            if (content.Strikethrough) result.Add(Band(new RectD(line.Origin.X, line.Origin.Y + strikeY, line.Width, thickness), i));
        }
        return result.ToArray();

        PointD[] Band(RectD r, int line) => arc is null
            ? [new(r.MinX, r.MinY), new(r.MaxX, r.MinY), new(r.MaxX, r.MaxY), new(r.MinX, r.MaxY)]
            : Bend(r, line, arc, size * 0.1);
    }

    /// Turns each glyph of the straight, unwrapped lines to sit on an arc around one centre, every
    /// line centred on it, and moves the result into a box of its own size. Sets each run's glyph
    /// transforms; returns the arc, the box size and the (bent) underline/strikethrough bands.
    static (TextArc Arc, SizeD Size, PointD[][] Decorations) Curve(TextContent content, FaceData baseFace, double size, IReadOnlyList<Line> lines)
    {
        double longest = lines.Count == 0 ? 0 : lines.Max(l => l.Width);
        double radius = CurveRadius(content.Curve, size, longest);
        var arc = new TextArc(radius, lines[0].Origin.Y, lines.Select(l => l.Origin.X + l.Width / 2).ToArray(),
                              lines.Select(l => l.Origin.Y).ToArray());
        var points = new List<PointD>();
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            foreach (var run in line.Runs)
            {
                var transforms = new AffineD[run.Glyphs.Length];
                double ascent = run.Face.Ascent * size, descent = run.Face.Descent * size;
                for (int g = 0; g < run.Glyphs.Length; g++)
                {
                    // A straight glyph's pen position on the baseline, and its advance.
                    double advance = run.Advances[g];
                    double mid = line.Origin.X + run.Positions[g].X + advance / 2;
                    double angle = (mid - arc.LineCenters[i]) / arc.LineRadius(i);
                    var anchor = arc.Point(mid, arc.LineBaselines[i], i);
                    var t = AffineD.Translation(anchor.X, anchor.Y)
                        .Rotated(angle)
                        .Translated(-advance / 2, run.Positions[g].Y);
                    transforms[g] = t;
                    points.Add(new PointD(0, descent).Applying(t));
                    points.Add(new PointD(advance, descent).Applying(t));
                    points.Add(new PointD(advance, -ascent).Applying(t));
                    points.Add(new PointD(0, -ascent).Applying(t));
                }
                run.Transforms = transforms;
            }
        }
        // Underline/strikethrough bands count toward the box too.
        foreach (var polygon in DecorationPolygons(content, baseFace, size, lines, arc)) points.AddRange(polygon);
        var bounds = points.Count == 0 ? new RectD(0, 0, size, size) : RectD.Enclosing(points);
        var shift = AffineD.Translation(-bounds.MinX, -bounds.MinY);
        foreach (var line in lines)
        {
            foreach (var run in line.Runs)
            {
                var transforms = run.Transforms!;
                for (int g = 0; g < transforms.Length; g++) transforms[g] = transforms[g].Concat(shift);
            }
        }
        // Lines keep their straight positions; the arc maps them (shifted into the box).
        arc.Offset = new PointD(-bounds.MinX, -bounds.MinY);
        var box = new SizeD(Math.Max(1, Math.Ceiling(bounds.Width)), Math.Max(1, Math.Ceiling(bounds.Height)));
        return (arc, box, DecorationPolygons(content, baseFace, size, lines, arc));
    }

    // MARK: - Layout data

    /// A run of glyphs from one font on one line, in visual order. Positions are relative to the
    /// line's origin (x along the baseline, y down).
    internal sealed class GlyphRun
    {
        public required FaceData Face { get; init; }
        public required ushort[] Glyphs { get; init; }
        public required SKPoint[] Positions { get; init; }
        /// The run's characters as UTF-8 and each glyph's byte offset into them (lets PDF text be
        /// copied and searched even for ligatures).
        public required byte[] Utf8 { get; init; }
        public required uint[] Clusters { get; init; }
        /// Each glyph's advance along the line.
        public required float[] Advances { get; init; }
        /// Curved text: each glyph's transform from glyph space (y down, origin on the baseline at
        /// the pen position) to local space. Null for straight text, whose glyphs sit at the line's
        /// origin plus their position. Set once while laying out, before the layout is shared.
        public AffineD[]? Transforms { get; set; }

        /// Glyph space to local space for glyph <paramref name="g"/> on a line starting at <paramref name="origin"/>.
        public AffineD Transform(int g, PointD origin) =>
            Transforms is { } t ? t[g] : AffineD.Translation(origin.X + Positions[g].X, origin.Y + Positions[g].Y);
    }

    internal sealed class Line
    {
        public required int Start { get; init; }
        public required int End { get; init; }
        public required PointD Origin { get; init; }
        public required double Width { get; init; }
        public required GlyphRun[] Runs { get; init; }
    }

    internal sealed class Blobs(SKTextBlob? fill, SKTextBlob? outlined)
    {
        /// Every glyph run.
        public SKTextBlob? Fill { get; } = fill;
        /// Runs that can be outlined (colour emoji are filled only).
        public SKTextBlob? Outlined { get; } = outlined;
    }

    /// The glyphs as one outline path (local coordinates), plus colour glyphs (emoji), which have no
    /// outlines and are drawn as text.
    internal sealed class GlyphGeometry(SKPath outlines, SKTextBlob? colorGlyphs)
    {
        public SKPath Outlines { get; } = outlines;
        public SKTextBlob? ColorGlyphs { get; } = colorGlyphs;
    }

    internal sealed class LayoutData
    {
        public required Line[] Lines { get; init; }
        public required SizeD Size { get; init; }
        public required FaceData BaseFace { get; init; }
        public required double FontSize { get; init; }
        public required PointD[] Origins { get; init; }
        public required string[] Strings { get; init; }
        public required (int, int)[] Ranges { get; init; }
        /// Underline/strikethrough bands (local coordinates, bent for curved text).
        public required PointD[][] Decorations { get; init; }
        /// Curved text's arc (null when straight).
        public TextArc? Arc { get; init; }
        public Lazy<Blobs> Blobs { get; }
        public Lazy<GlyphGeometry> Glyphs { get; }
        public Lazy<PlacedGlyph[]> Placed { get; }
        /// Glyph outlines plus underline/strikethrough: what effects and outline export use.
        public Lazy<SKPath> Outline { get; }

        /// Each effect layer's outline (letters or background boxes, any stroke merged in), made once.
        readonly Dictionary<(TextLayerShape Shape, double StrokeWidth, bool Fill), SKPath> _shapes = [];

        public LayoutData()
        {
            Blobs = new Lazy<Blobs>(BuildBlobs, LazyThreadSafetyMode.ExecutionAndPublication);
            Glyphs = new Lazy<GlyphGeometry>(BuildGlyphs, LazyThreadSafetyMode.ExecutionAndPublication);
            Placed = new Lazy<PlacedGlyph[]>(BuildPlaced, LazyThreadSafetyMode.ExecutionAndPublication);
            Outline = new Lazy<SKPath>(BuildOutline, LazyThreadSafetyMode.ExecutionAndPublication);
        }

        /// The shared outline for a layer shape; <paramref name="make"/> builds it the first time.
        /// Callers must not change or dispose it.
        public SKPath Shape((TextLayerShape, double, bool) key, Func<SKPath> make)
        {
            lock (_shapes)
            {
                if (_shapes.TryGetValue(key, out var cached)) return cached;
            }
            var path = make();
            _ = path.Bounds; // computed once here, so concurrent readers never race to fill it in
            _ = path.TightBounds;
            lock (_shapes)
            {
                if (_shapes.TryGetValue(key, out var existing))
                {
                    path.Dispose();
                    return existing;
                }
                _shapes[key] = path;
                return path;
            }
        }

        PlacedGlyph[] BuildPlaced()
        {
            var result = new List<PlacedGlyph>();
            for (int li = 0; li < Lines.Length; li++)
            {
                var line = Lines[li];
                foreach (var run in line.Runs)
                {
                    for (int g = 0; g < run.Glyphs.Length; g++)
                        result.Add(new PlacedGlyph(run.Face, run.Glyphs[g], run.Transform(g, line.Origin), run.Advances[g], li));
                }
            }
            return result.ToArray();
        }

        SKPath BuildOutline()
        {
            using var builder = new SKPathBuilder(Glyphs.Value.Outlines);
            AddDecorations(builder, Decorations);
            var path = builder.Detach();
            _ = path.Bounds;
            _ = path.TightBounds;
            return path;
        }

        /// Runs every glyph run through <paramref name="action"/> with an SKFont for its face.
        void ForEachRun(Action<Line, GlyphRun, SKFont> action)
        {
            if (!(FontSize > 0)) return; // nothing visible at size 0
            var fonts = new Dictionary<FaceData, SKFont>();
            try
            {
                foreach (var line in Lines)
                {
                    foreach (var run in line.Runs)
                    {
                        if (run.Glyphs.Length == 0) continue;
                        if (!fonts.TryGetValue(run.Face, out var runFont))
                            fonts[run.Face] = runFont = FontResolver.MakeFont(run.Face.Typeface, FontSize);
                        action(line, run, runFont);
                    }
                }
            }
            finally
            {
                foreach (var f in fonts.Values) f.Dispose();
            }
        }

        Blobs BuildBlobs()
        {
            using var fill = new SKTextBlobBuilder();
            using var outlined = new SKTextBlobBuilder();
            bool anyFill = false, anyOutlined = false;
            ForEachRun((line, run, font) =>
            {
                Add(fill, run, font, line.Origin);
                anyFill = true;
                if (!run.Face.HasColorGlyphs) { Add(outlined, run, font, line.Origin); anyOutlined = true; }
            });
            return new Blobs(anyFill ? fill.Build() : null, anyOutlined ? outlined.Build() : null);
        }

        GlyphGeometry BuildGlyphs()
        {
            using var outlines = new SKPathBuilder();
            using var color = new SKTextBlobBuilder();
            bool anyColor = false;
            ForEachRun((line, run, font) =>
            {
                if (run.Face.HasColorGlyphs)
                {
                    Add(color, run, font, line.Origin);
                    anyColor = true;
                    return;
                }
                for (int i = 0; i < run.Glyphs.Length; i++)
                {
                    using var glyph = font.GetGlyphPath(run.Glyphs[i]);
                    if (glyph is null || glyph.IsEmpty) continue;
                    if (run.Transforms is { } transforms)
                    {
                        var matrix = transforms[i].ToSKMatrix();
                        outlines.AddPath(glyph, in matrix, SKPathAddMode.Append);
                    }
                    else
                    {
                        outlines.AddPath(glyph, (float)line.Origin.X + run.Positions[i].X, (float)line.Origin.Y + run.Positions[i].Y,
                                         SKPathAddMode.Append);
                    }
                }
            });
            var path = outlines.Detach();
            _ = path.Bounds; // computed once here, so concurrent readers never race to fill it in
            _ = path.TightBounds;
            return new GlyphGeometry(path, anyColor ? color.Build() : null);
        }

        static void Add(SKTextBlobBuilder builder, GlyphRun run, SKFont font, PointD origin)
        {
            if (run.Transforms is { } transforms)
            {
                // Curved: each glyph turned onto the arc (rotation and translation only).
                var turned = builder.AllocateRotationScaleTextRun(font, run.Glyphs.Length, run.Utf8.Length);
                turned.SetGlyphs(run.Glyphs);
                var xforms = new SKRotationScaleMatrix[run.Glyphs.Length];
                for (int i = 0; i < xforms.Length; i++)
                {
                    var t = transforms[i];
                    xforms[i] = new SKRotationScaleMatrix((float)t.A, (float)t.B, (float)t.Tx, (float)t.Ty);
                }
                turned.SetPositions(xforms);
                turned.SetText(run.Utf8);
                turned.SetClusters(run.Clusters);
                return;
            }
            var buffer = builder.AllocatePositionedTextRun(font, run.Glyphs.Length, run.Utf8.Length);
            buffer.SetGlyphs(run.Glyphs);
            var positions = new SKPoint[run.Positions.Length];
            for (int i = 0; i < positions.Length; i++)
                positions[i] = new SKPoint((float)origin.X + run.Positions[i].X, (float)origin.Y + run.Positions[i].Y);
            buffer.SetPositions(positions);
            buffer.SetText(run.Utf8);
            buffer.SetClusters(run.Clusters);
        }
    }

    // MARK: - Cache

    /// Small thread-safe LRU of computed layouts, keyed by a snapshot of the content and the width.
    static class LayoutCache
    {
        const int Capacity = 512;
        static readonly object gate = new();
        static readonly Dictionary<(TextContent, double), LinkedListNode<((TextContent, double) Key, LayoutData Value)>> map = new();
        static readonly LinkedList<((TextContent, double) Key, LayoutData Value)> order = new();

        public static LayoutData Get(TextContent content, double width)
        {
            // Effects and gradients don't move a glyph: leaving them out of the key lets a text
            // with any effect, or an effect slider being dragged, reuse the plain text's layout.
            var plain = (TextContent)content.Copy();
            plain.Effect = null;
            plain.Gradient = null;
            var key = (plain, width);
            lock (gate)
            {
                if (map.TryGetValue(key, out var node))
                {
                    order.Remove(node);
                    order.AddFirst(node);
                    return node.Value.Value;
                }
            }
            var data = TextEngine.Layout(key.Item1, width);
            lock (gate)
            {
                if (map.TryGetValue(key, out var existing)) return existing.Value.Value;
                map[key] = order.AddFirst((key, data));
                while (map.Count > Capacity)
                {
                    var last = order.Last!;
                    order.RemoveLast();
                    map.Remove(last.Value.Key);
                }
            }
            return data;
        }

        public static void Clear()
        {
            lock (gate) { map.Clear(); order.Clear(); }
        }
    }

    // MARK: - Engine

    static class TextEngine
    {
        /// Core Text's default tab interval, in points.
        const double TabInterval = 28;
        /// Justification: spaces absorb up to half an em each before letters start to spread, and
        /// letters spread by at most this many ems (measured from Core Text).
        const double SpaceJustifyLimit = 0.5;
        const double LetterJustifyLimit = 0.2890625;

        sealed record Paragraph(int Start, int End, bool EndsWithLineSeparator, bool HasSeparator);

        /// One shaped glyph in a run's output order.
        struct ShapedGlyph
        {
            public ushort Glyph;
            public int Cluster;      // UTF-16 index in the display string
            public double Advance;
            public double XOffset;
            public double YOffset;   // y down
        }

        sealed class ShapedRun
        {
            public required int Start;      // UTF-16 range in the display string
            public required int End;
            public required int FaceIndex;
            public required byte Level;
            public required ShapedGlyph[] Glyphs;
        }

        public static LayoutData Layout(TextContent content, double width)
        {
            double size = double.IsFinite(content.FontSize) ? Math.Max(0, content.FontSize) : 0;
            var baseTypeface = FontResolver.Typeface(content);
            var baseFace = FaceData.For(baseTypeface);
            var text = content.DisplayText.Length == 0 ? " " : content.DisplayText;
            double multiple = double.IsFinite(content.LineHeight) ? content.LineHeight : 1;
            var faces = new List<FaceData> { baseFace };

            var lines = new List<Line>();
            double top = 0, lastBaseline = 0, lastDescent = 0;
            foreach (var paragraph in Paragraphs(text))
            {
                foreach (var (line, ascent, descent, leading, unroundedDescent) in
                         LayoutParagraph(text, paragraph, content, width, size, baseTypeface, faces))
                {
                    double baseline = top + (ascent + descent) * multiple - descent;
                    var origin = new PointD(line.X, baseline);
                    lines.Add(new Line { Start = line.Start, End = line.End, Origin = origin, Width = line.Width, Runs = line.Runs });
                    lastBaseline = baseline;
                    lastDescent = unroundedDescent;
                    top += (ascent + descent) * multiple + leading;
                }
            }

            double lineHeight = multiple * (baseFace.Ascent + baseFace.Descent + baseFace.Leading) * size;
            double used = Math.Max(lineHeight, Math.Ceiling(lastBaseline + lastDescent));
            // An empty trailing line (text ending in a newline) still takes up a line.
            if (content.DisplayText.Length > 0 && TextUnicode.IsLineSeparator(content.DisplayText[^1])) used += lineHeight;

            var box = new SizeD(width, used);
            TextArc? arc = null;
            PointD[][] decorations;
            if (content.IsCurved && lines.Count > 0)
            {
                (arc, box, decorations) = Curve(content, baseFace, size, lines);
            }
            else
            {
                decorations = DecorationPolygons(content, baseFace, size, lines, null);
            }

            return new LayoutData
            {
                Lines = lines.ToArray(),
                Size = box,
                Arc = arc,
                Decorations = decorations,
                BaseFace = baseFace,
                FontSize = size,
                Origins = lines.Select(l => l.Origin).ToArray(),
                // Empty text is laid out as one space (like the Mac) but has no characters to report.
                Strings = lines.Select(l => content.DisplayText.Length == 0 ? "" : text[l.Start..l.End]).ToArray(),
                Ranges = lines.Select(l => content.DisplayText.Length == 0 ? (0, 0) : (l.Start, l.End - l.Start)).ToArray(),
            };
        }

        /// Splits at line separators. A trailing separator doesn't start another paragraph (Core Text
        /// makes no line for it; the caller adds its height instead).
        static List<Paragraph> Paragraphs(string text)
        {
            var result = new List<Paragraph>();
            int start = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (!TextUnicode.IsLineSeparator(c)) continue;
                result.Add(new Paragraph(start, i, c == '\u2028', true));
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                start = i + 1;
            }
            if (start < text.Length || result.Count == 0) result.Add(new Paragraph(start, text.Length, false, false));
            return result;
        }

        readonly record struct PlacedLine(int Start, int End, double X, double Width, GlyphRun[] Runs);

        static IEnumerable<(PlacedLine Line, double Ascent, double Descent, double Leading, double UnroundedDescent)> LayoutParagraph(
            string text, Paragraph paragraph, TextContent content, double width, double size, SKTypeface baseTypeface,
            List<FaceData> faces)
        {
            var baseFace = faces[0];
            int ps = paragraph.Start, pe = paragraph.End, n = pe - ps;
            if (n == 0)
            {
                var (a, d, l) = baseFace.RoundedLineMetrics(size);
                double x = content.Alignment switch
                {
                    TextAlignment.Center => width / 2,
                    TextAlignment.Right => width,
                    _ => 0,
                };
                yield return (new PlacedLine(ps, pe, x, 0, []), a, d, l, baseFace.Descent * size);
                yield break;
            }

            // Itemize: font (with fallback), script and bidi level of every UTF-16 unit.
            var faceOf = AssignFaces(text, ps, pe, baseTypeface, faces);
            var levels = TextUnicode.BidiLevels(text, ps, pe, out byte paragraphLevel);
            var scripts = Scripts(text, ps, pe, levels);
            var shapingText = ShapingText(text, ps, pe);
            bool ligatures = content.LetterSpacing == 0;

            // Shape the whole paragraph once to measure, then break greedily.
            var shaped = Shape(shapingText, ps, ps, pe, faceOf, scripts, levels, null, faces, size, content.LetterSpacing, ligatures);
            var advanceAt = new double[n];
            var boundary = new bool[n + 1];
            MeasureUnits(text, ps, pe, shaped, advanceAt, boundary);
            var opportunities = TextUnicode.BreakOpportunities(text, ps, pe);

            var breaks = new List<(int Start, int End)>();
            int lineStart = 0;
            while (lineStart < n)
            {
                int end = FindBreak(text, ps, lineStart, n, width, advanceAt, boundary, opportunities);
                breaks.Add((lineStart, end));
                lineStart = end;
            }

            for (int li = 0; li < breaks.Count; li++)
            {
                var (ls, le) = breaks[li];
                bool lastOfParagraph = li == breaks.Count - 1 && !paragraph.EndsWithLineSeparator;
                bool justify = content.Alignment == TextAlignment.Justified && !lastOfParagraph;
                var line = BuildLine(text, shapingText, ps, ps + ls, ps + le, faceOf, scripts, levels, paragraphLevel, faces, size,
                                     content.LetterSpacing, ligatures, width, justify, content.Alignment);

                // Line metrics: the largest of the fonts on the line (and the base font for the
                // paragraph's line break character, which belongs to the last line).
                double a = 0, d = 0, l = 0, unrounded = 0;
                var used = new HashSet<FaceData>(line.Runs.Select(r => r.Face));
                if (used.Count == 0 || (li == breaks.Count - 1 && paragraph.HasSeparator)) used.Add(baseFace);
                foreach (var face in used)
                {
                    var (fa, fd, fl) = face.RoundedLineMetrics(size);
                    a = Math.Max(a, fa); d = Math.Max(d, fd); l = Math.Max(l, fl);
                    unrounded = Math.Max(unrounded, face.Descent * size);
                }
                yield return (line, a, d, l, unrounded);
            }
        }

        // MARK: Itemization

        /// Index into <paramref name="faces"/> for every UTF-16 unit of text[start..end): the base font
        /// where it has the glyph, otherwise a fallback font chosen per character cluster.
        static int[] AssignFaces(string text, int start, int end, SKTypeface baseTypeface, List<FaceData> faces)
        {
            var result = new int[end - start];
            var baseFace = faces[0];
            int lastFallback = -1;
            int i = start;
            while (i < end)
            {
                int length = StringInfo.GetNextTextElementLength(text.AsSpan(i, end - i));
                if (length <= 0) length = 1;
                int faceIndex = ChooseFace(text, i, i + length, baseTypeface, faces, ref lastFallback);
                for (int k = i; k < i + length; k++) result[k - start] = faceIndex;
                i += length;
            }
            return result;
        }

        static int ChooseFace(string text, int start, int end, SKTypeface baseTypeface, List<FaceData> faces, ref int lastFallback)
        {
            int first = TextUnicode.CodePointAt(text, start);
            if (first < 0x20 || first == 0x7F || TextUnicode.IsBreakingSpace(first) || CharUnicodeInfo.GetUnicodeCategory(first) == UnicodeCategory.Format)
                return 0;
            bool emoji = TextUnicode.IsEmoji(first);
            for (int i = start; i < end;)
            {
                int cp = TextUnicode.CodePointAt(text, i);
                if (cp is 0xFE0F or 0x20E3) emoji = true;
                i += cp > 0xFFFF ? 2 : 1;
            }
            if (!emoji && faces[0].Covers(first)) return 0;
            if (lastFallback >= 0 && faces[lastFallback].Covers(first) && (!emoji || faces[lastFallback].HasColorGlyphs))
                return lastFallback;
            if (emoji && faces[0].HasColorGlyphs && faces[0].Covers(first)) return 0;
            var fallback = FontResolver.FallbackTypeface(baseTypeface, first, emoji);
            if (fallback is null) return 0;
            var face = FaceData.For(fallback);
            int index = faces.IndexOf(face);
            if (index < 0) { faces.Add(face); index = faces.Count - 1; }
            if (index != 0) lastFallback = index;
            return index;
        }

        /// HarfBuzz script of every unit. Common characters (spaces, punctuation, digits) join a
        /// neighbouring script at their own bidi level — the preceding one if it matches, else the
        /// following one — so "mixed שלום world" shapes as three runs, like Core Text; inherited
        /// characters (combining marks) always join the preceding character.
        static HB.Script[] Scripts(string text, int start, int end, byte[]? levels)
        {
            int n = end - start;
            var result = new HB.Script[n];
            var real = new bool[n];
            var unicode = HB.UnicodeFunctions.Default;
            for (int k = 0; k < n; k++)
            {
                int i = start + k;
                if (char.IsLowSurrogate(text[i]) && k > 0 && char.IsHighSurrogate(text[i - 1]))
                {
                    result[k] = result[k - 1];
                    real[k] = real[k - 1];
                    continue;
                }
                var script = unicode.GetScript(TextUnicode.CodePointAt(text, i));
                if (script.Equals(HB.Script.Inherited) && k > 0)
                {
                    result[k] = result[k - 1];
                    real[k] = real[k - 1];
                    continue;
                }
                if (script.Equals(HB.Script.Common) || script.Equals(HB.Script.Inherited) || script.Equals(HB.Script.Unknown)) continue;
                result[k] = script;
                real[k] = true;
            }
            byte Level(int k) => levels is null ? (byte)0 : levels[k];
            for (int k = 0; k < n; k++)
            {
                if (real[k]) continue;
                int e = k;
                while (e < n && !real[e]) e++;
                for (int j = k; j < e; j++)
                {
                    bool previous = k > 0 && (Level(k - 1) == Level(j) || e == n);
                    bool next = e < n && Level(e) == Level(j);
                    result[j] = previous ? result[k - 1] : next ? result[e] : k > 0 ? result[k - 1] : e < n ? result[e] : HB.Script.Latin;
                }
                k = e - 1;
            }
            return result;
        }

        /// The paragraph as HarfBuzz sees it: tabs become spaces (re-sized to tab stops later) and
        /// control characters become zero-width spaces, keeping UTF-16 offsets unchanged.
        static string ShapingText(string text, int start, int end) =>
            string.Create(end - start, (text, start), static (span, state) =>
            {
                for (int i = 0; i < span.Length; i++)
                {
                    char c = state.text[state.start + i];
                    span[i] = c == '\t' ? ' ' : (c < 0x20 || c is '\u007F' or '\u0085') ? '​' : c;
                }
            });

        // MARK: Shaping

        static readonly HB.Feature[] NoLigatures =
        [
            new(new HB.Tag('l', 'i', 'g', 'a'), 0), new(new HB.Tag('c', 'l', 'i', 'g'), 0),
            new(new HB.Tag('d', 'l', 'i', 'g'), 0), new(new HB.Tag('h', 'l', 'i', 'g'), 0),
        ];

        /// Shapes text[start..end) (a paragraph or one line of it) in logical run order. Letter spacing
        /// is added after every cluster. <paramref name="lineLevels"/> overrides the paragraph levels
        /// (trailing whitespace at the paragraph level, rule L1).
        static List<ShapedRun> Shape(string shapingText, int paragraphStart, int start, int end, int[] faceOf, HB.Script[] scripts,
                                     byte[]? levels, byte[]? lineLevels, List<FaceData> faces, double size, double letterSpacing,
                                     bool ligatures)
        {
            var runs = new List<ShapedRun>();
            int runStart = start;
            byte LevelAt(int i) => lineLevels is not null ? lineLevels[i - start] : levels is not null ? levels[i - paragraphStart] : (byte)0;
            using var buffer = new HB.Buffer();
            while (runStart < end)
            {
                int face = faceOf[runStart - paragraphStart];
                var script = scripts[runStart - paragraphStart];
                byte level = LevelAt(runStart);
                int runEnd = runStart + 1;
                while (runEnd < end && faceOf[runEnd - paragraphStart] == face && scripts[runEnd - paragraphStart].Equals(script) &&
                       LevelAt(runEnd) == level)
                    runEnd++;

                buffer.ClearContents();
                buffer.AddUtf16(shapingText.AsSpan(start - paragraphStart, end - start), runStart - start, runEnd - runStart);
                buffer.Direction = (level & 1) == 1 ? HB.Direction.RightToLeft : HB.Direction.LeftToRight;
                buffer.Script = script;
                buffer.GuessSegmentProperties();
                var faceData = faces[face];
                faceData.HarfBuzzFont.Shape(buffer, ligatures ? [] : NoLigatures);

                var infos = buffer.GetGlyphInfoSpan();
                var positions = buffer.GetGlyphPositionSpan();
                double scale = size / faceData.UnitsPerEm;
                var glyphs = new ShapedGlyph[infos.Length];
                for (int g = 0; g < infos.Length; g++)
                {
                    glyphs[g] = new ShapedGlyph
                    {
                        Glyph = (ushort)infos[g].Codepoint,
                        Cluster = (int)infos[g].Cluster + start,
                        Advance = positions[g].XAdvance * scale,
                        XOffset = positions[g].XOffset * scale,
                        YOffset = -positions[g].YOffset * scale,
                    };
                }
                if ((level & 1) == 0)
                {
                    // HarfBuzz applies legacy 'kern' tables half to each glyph of a pair (the second
                    // through its offset). Core Text puts the whole adjustment in the first glyph's
                    // advance, which matters for widths that exclude trailing spaces ("P " in Times
                    // New Roman). Fold the offset back: positions stay identical.
                    for (int g = 1; g < glyphs.Length; g++)
                    {
                        if (glyphs[g].XOffset == 0 || glyphs[g].Advance == 0) continue;
                        glyphs[g - 1].Advance += glyphs[g].XOffset;
                        glyphs[g].Advance -= glyphs[g].XOffset;
                        glyphs[g].XOffset = 0;
                    }
                }
                if (letterSpacing != 0)
                {
                    // Extra advance after each character cluster (the last glyph of each cluster group).
                    for (int g = 0; g < glyphs.Length; g++)
                    {
                        bool lastOfCluster = g + 1 == glyphs.Length || glyphs[g + 1].Cluster != glyphs[g].Cluster;
                        if (lastOfCluster && shapingText[glyphs[g].Cluster - paragraphStart] is not '​')
                            glyphs[g].Advance += letterSpacing;
                    }
                }
                runs.Add(new ShapedRun { Start = runStart, End = runEnd, FaceIndex = face, Level = level, Glyphs = glyphs });
                runStart = runEnd;
            }
            return runs;
        }

        /// Advance of every character cluster (stored at its first unit) and where clusters start.
        static void MeasureUnits(string text, int start, int end, List<ShapedRun> runs, double[] advanceAt, bool[] boundary)
        {
            int n = end - start;
            var clusterStart = new bool[n + 1];
            foreach (var run in runs)
            {
                clusterStart[run.Start - start] = true;
                foreach (var g in run.Glyphs)
                {
                    clusterStart[g.Cluster - start] = true;
                    advanceAt[g.Cluster - start] += g.Advance;
                }
            }
            clusterStart[n] = true;
            // A break may only fall where both a grapheme and a HarfBuzz cluster begin.
            int i = start;
            while (i < end)
            {
                if (clusterStart[i - start]) boundary[i - start] = true;
                int length = StringInfo.GetNextTextElementLength(text.AsSpan(i, end - i));
                i += Math.Max(1, length);
            }
            boundary[n] = true;
        }

        static double NextTabStop(double x) => (Math.Floor(x / TabInterval + 1e-9) + 1) * TabInterval;

        /// End (relative to the paragraph) of the line starting at <paramref name="lineStart"/>: as many
        /// clusters as fit (trailing whitespace hangs), backed up to the last break opportunity, or cut
        /// inside the word when it alone is too wide.
        static int FindBreak(string text, int paragraphStart, int lineStart, int n, double width, double[] advanceAt, bool[] boundary,
                             bool[] opportunities)
        {
            double x = 0;
            bool hasContent = false;
            int i = lineStart;
            while (i < n)
            {
                int j = i + 1;
                while (j < n && !boundary[j]) j++;
                double w = 0;
                for (int k = i; k < j; k++) w += advanceAt[k];
                int cp = TextUnicode.CodePointAt(text, paragraphStart + i);
                if (TextUnicode.IsBreakingSpace(cp))
                {
                    x += cp == '\t' ? NextTabStop(x) - x : w;
                    i = j;
                    continue;
                }
                if (hasContent && x + w > width + 1e-9)
                {
                    for (int b = i; b > lineStart; b--)
                    {
                        if (opportunities[b] && boundary[b]) return b;
                    }
                    return i;
                }
                x += w;
                hasContent = true;
                i = j;
            }
            return n;
        }

        // MARK: Lines

        static PlacedLine BuildLine(string text, string shapingText, int paragraphStart, int start, int end, int[] faceOf,
                                    HB.Script[] scripts, byte[]? levels, byte paragraphLevel, List<FaceData> faces, double size,
                                    double letterSpacing, bool ligatures, double width, bool justify, TextAlignment alignment)
        {
            // Trailing whitespace (the part that hangs).
            int trailingStart = end;
            while (trailingStart > start)
            {
                int prev = trailingStart - 1;
                if (char.IsLowSurrogate(text[prev]) && prev > start && char.IsHighSurrogate(text[prev - 1])) break;
                if (!TextUnicode.IsBreakingSpace(text[prev])) break;
                trailingStart = prev;
            }

            // Rule L1: trailing whitespace goes back to the paragraph level.
            byte[]? lineLevels = null;
            if (levels is not null)
            {
                lineLevels = new byte[end - start];
                Array.Copy(levels, start - paragraphStart, lineLevels, 0, end - start);
                for (int i = trailingStart; i < end; i++) lineLevels[i - start] = paragraphLevel;
            }

            var runs = Shape(shapingText, paragraphStart, start, end, faceOf, scripts, levels, lineLevels, faces, size,
                             letterSpacing, ligatures);
            var order = TextUnicode.VisualOrder(runs.Select(r => r.Level).ToArray());

            // Tabs advance to the next tab stop (measured along the line in visual order).
            double x = 0;
            foreach (var index in order)
            {
                var glyphs = runs[index].Glyphs;
                for (int g = 0; g < glyphs.Length; g++)
                {
                    if (text[glyphs[g].Cluster] == '\t') glyphs[g].Advance = NextTabStop(x) - x;
                    x += glyphs[g].Advance;
                }
            }
            double total = x, trailing = 0;
            foreach (var run in runs)
                foreach (var g in run.Glyphs)
                    if (g.Cluster >= trailingStart) trailing += g.Advance;
            double visible = total - trailing;

            if (justify && visible < width && trailingStart > start)
            {
                Justify(text, runs, start, trailingStart, width - visible, size);
                visible = width;
            }

            // Final positions in visual order.
            x = 0;
            var placed = new GlyphRun[runs.Count];
            int count = 0;
            foreach (var index in order)
            {
                var run = runs[index];
                var glyphs = new ushort[run.Glyphs.Length];
                var positions = new SKPoint[run.Glyphs.Length];
                var advances = new float[run.Glyphs.Length];
                for (int g = 0; g < run.Glyphs.Length; g++)
                {
                    var sg = run.Glyphs[g];
                    glyphs[g] = sg.Glyph;
                    positions[g] = new SKPoint((float)(x + sg.XOffset), (float)sg.YOffset);
                    advances[g] = (float)sg.Advance;
                    x += sg.Advance;
                }
                var (utf8, clusters) = Utf8Clusters(text, run);
                placed[count++] = new GlyphRun
                {
                    Face = faces[run.FaceIndex], Glyphs = glyphs, Positions = positions, Utf8 = utf8, Clusters = clusters, Advances = advances,
                };
            }

            double originX = alignment switch
            {
                TextAlignment.Center => (width - visible) / 2,
                TextAlignment.Right => width - visible,
                _ => 0,
            };
            return new PlacedLine(start, end, originX, visible, placed);
        }

        /// Core Text's full justification: the extra space goes to the spaces between words, up to half
        /// an em each; beyond that letters spread too (spaces taking half as much again as letters),
        /// letters by at most ~0.29 em; whatever is left goes to the spaces. Lines without spaces spread
        /// their letters. Trailing spaces collapse to nothing.
        static void Justify(string text, List<ShapedRun> runs, int start, int visibleEnd, double extra, double size)
        {
            // Last glyph (in output order) of each cluster, by cluster, in logical order.
            var lastGlyph = new SortedDictionary<int, (int Run, int Glyph)>();
            for (int r = 0; r < runs.Count; r++)
            {
                var glyphs = runs[r].Glyphs;
                for (int g = 0; g < glyphs.Length; g++)
                {
                    if (glyphs[g].Cluster >= visibleEnd) { glyphs[g].Advance = 0; continue; }
                    lastGlyph[glyphs[g].Cluster] = (r, g);
                }
            }
            var clusters = lastGlyph.Keys.ToList();
            var spaces = new List<(int, int)>();
            var letters = new List<(int, int)>();
            for (int c = 0; c < clusters.Count; c++)
            {
                bool isSpace = TextUnicode.IsBreakingSpace(TextUnicode.CodePointAt(text, clusters[c]));
                if (isSpace) spaces.Add(lastGlyph[clusters[c]]);
                else if (c + 1 < clusters.Count && !TextUnicode.IsBreakingSpace(TextUnicode.CodePointAt(text, clusters[c + 1])))
                    letters.Add(lastGlyph[clusters[c]]);
            }
            double spaceExtra, letterExtra;
            int s = spaces.Count, l = letters.Count;
            double half = SpaceJustifyLimit * size, letterLimit = LetterJustifyLimit * size;
            if (s == 0)
            {
                spaceExtra = 0;
                letterExtra = l > 0 ? extra / l : 0;
            }
            else if (extra <= s * half || l == 0)
            {
                spaceExtra = extra / s;
                letterExtra = 0;
            }
            else
            {
                letterExtra = (extra - s * half) / (0.5 * s + l);
                if (letterExtra <= letterLimit)
                {
                    spaceExtra = half + 0.5 * letterExtra;
                }
                else
                {
                    letterExtra = letterLimit;
                    spaceExtra = (extra - l * letterLimit) / s;
                }
            }
            foreach (var (r, g) in spaces) runs[r].Glyphs[g].Advance += spaceExtra;
            foreach (var (r, g) in letters) runs[r].Glyphs[g].Advance += letterExtra;
        }

        /// The run's characters as UTF-8, with each glyph's cluster as a byte offset into them.
        static (byte[] Utf8, uint[] Clusters) Utf8Clusters(string text, ShapedRun run)
        {
            var slice = text.AsSpan(run.Start, run.End - run.Start);
            var utf8 = Encoding.UTF8.GetBytes(slice.ToArray());
            var byteOffset = new int[slice.Length + 1];
            int offset = 0;
            for (int i = 0; i < slice.Length; i++)
            {
                byteOffset[i] = offset;
                char c = slice[i];
                if (char.IsHighSurrogate(c) && i + 1 < slice.Length && char.IsLowSurrogate(slice[i + 1]))
                {
                    offset += 4;
                    byteOffset[++i] = offset;
                    continue;
                }
                offset += c < 0x80 ? 1 : c < 0x800 ? 2 : 3;
            }
            byteOffset[slice.Length] = offset;
            var clusters = new uint[run.Glyphs.Length];
            for (int g = 0; g < clusters.Length; g++) clusters[g] = (uint)byteOffset[run.Glyphs[g].Cluster - run.Start];
            return (utf8, clusters);
        }
    }
}

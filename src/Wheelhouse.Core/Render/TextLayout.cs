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
/// Layouts are cached by content and width, so constructing one for every frame is cheap.
public sealed class TextLayout
{
    public TextContent Content { get; }
    /// Wrapping width (at least 1).
    public double Width { get; }
    /// Width × height actually used by the laid-out lines.
    public SizeD Size => data.Size;
    /// The resolved font (see <see cref="FontResolver.Font"/>). Owned by this layout.
    public SKFont Font => font.Value;
    public int LineCount => data.Lines.Length;
    /// Baseline origin of each line in local (y-down) coordinates.
    public IReadOnlyList<PointD> LineOrigins => data.Origins;
    /// The text of each laid-out line (for SVG &lt;tspan&gt; export), without line breaks.
    public IReadOnlyList<string> LineStrings => data.Strings;
    /// Where each line's text sits in <see cref="TextContent.DisplayText"/> (UTF-16 offset and length,
    /// line breaks excluded).
    public IReadOnlyList<(int Start, int Length)> LineRanges => data.Ranges;

    readonly LayoutData data;
    /// The computed layout (shared between equal layouts); exposed to the tests.
    internal LayoutData Data => data;
    readonly Lazy<SKFont> font;

    public TextLayout(TextContent content, double width)
    {
        // A snapshot, like the Swift struct: later edits to the element don't change this layout.
        Content = (TextContent)content.Copy();
        // At least 1; an unbounded width lays out like NaturalSize does.
        Width = double.IsNaN(width) ? 1 : Math.Clamp(width, 1, 100_000);
        data = LayoutCache.Get(Content, Width);
        font = new Lazy<SKFont>(() => FontResolver.Font(Content));
    }

    /// Bounds of everything <see cref="Draw(SKCanvas)"/> paints, in local coordinates: glyphs
    /// (which may overflow the box), their outline stroke and underline/strikethrough.
    public RectD InkBounds
    {
        get
        {
            var glyphs = data.Glyphs.Value;
            var bounds = glyphs.Outlines.IsEmpty ? SKRect.Empty : glyphs.Outlines.Bounds;
            if (glyphs.ColorGlyphs is { } color) bounds = Union(bounds, color.Bounds);
            foreach (var rect in DecorationRects()) bounds = Union(bounds, rect.ToSKRect());
            if (bounds.IsEmpty) return RectD.Null;
            float outset = Content.Outline is { Width: > 0 } outline ? (float)(outline.Width * 5) : 0;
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

    /// Width of a laid-out line excluding trailing whitespace.
    public double LineWidth(int index) => data.Lines[index].Width;

    /// Draws into a canvas whose coordinates are the element's local box (y down).
    /// Glyphs are filled as outlines, like Core Graphics renders them on the Mac: the coverage is
    /// exact and identical on every OS (platform glyph rasterisers each thin or thicken text in their
    /// own way). Use <see cref="Draw(SKCanvas, bool)"/> with selectableText for PDF and other vector
    /// output, where text must stay text.
    public void Draw(SKCanvas canvas) => Draw(canvas, selectableText: false);

    /// Draws into a canvas whose coordinates are the element's local box (y down). With
    /// <paramref name="selectableText"/> the glyphs are drawn as text runs (PDF: real, searchable text
    /// with the font embedded); otherwise as filled outlines (see <see cref="Draw(SKCanvas)"/>).
    public void Draw(SKCanvas canvas, bool selectableText)
    {
        if (Content.DisplayText.Length == 0) return;
        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, ColorF = Content.Color.ToSKColorF() };
        // Core Text's negative stroke width: fill, then stroke the outlines (width in points).
        using var stroke = Content.Outline is { Width: > 0 } outline && Content.FontSize > 0
            ? new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = (float)outline.Width,
                StrokeJoin = SKStrokeJoin.Miter,
                StrokeCap = SKStrokeCap.Butt,
                StrokeMiter = 10,
                ColorF = outline.Color.ToSKColorF(),
            }
            : null;
        if (selectableText)
        {
            // Real text for the fill; the outline is drawn as a path so the text isn't emitted twice
            // (copying or searching a PDF would otherwise find every word doubled).
            var blobs = data.Blobs.Value;
            if (blobs.Fill is { } fillBlob) canvas.DrawText(fillBlob, 0, 0, fill);
            if (stroke is not null && data.Glyphs.Value.Outlines is { IsEmpty: false } outlines) canvas.DrawPath(outlines, stroke);
        }
        else
        {
            var glyphs = data.Glyphs.Value;
            if (!glyphs.Outlines.IsEmpty) canvas.DrawPath(glyphs.Outlines, fill);
            if (glyphs.ColorGlyphs is { } colorBlob) canvas.DrawText(colorBlob, 0, 0, fill);
            if (stroke is not null && !glyphs.Outlines.IsEmpty) canvas.DrawPath(glyphs.Outlines, stroke);
        }
        DrawDecorations(canvas);
    }

    /// Underline and strikethrough, in the text colour.
    void DrawDecorations(SKCanvas canvas)
    {
        if (!(Content.Underline || Content.Strikethrough)) return;
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, ColorF = Content.Color.ToSKColorF() };
        foreach (var rect in DecorationRects()) canvas.DrawRect(rect.ToSKRect(), paint);
    }

    /// Underline / strikethrough rectangles in local coordinates (from the base font's metrics).
    IEnumerable<RectD> DecorationRects()
    {
        if (!(Content.Underline || Content.Strikethrough) || Content.DisplayText.Length == 0) yield break;
        var face = data.BaseFace;
        double size = Content.FontSize;
        double thickness = Math.Max(1, face.UnderlineThickness * size);
        double underlineY = -face.UnderlinePosition * size;
        double strikeY = -face.XHeight * size / 2 - thickness / 2;
        foreach (var line in data.Lines)
        {
            if (line.Width <= 0) continue;
            if (Content.Underline)
                yield return new RectD(line.Origin.X, line.Origin.Y + underlineY, line.Width, thickness);
            if (Content.Strikethrough)
                yield return new RectD(line.Origin.X, line.Origin.Y + strikeY, line.Width, thickness);
        }
    }

    /// Glyph outlines (plus underline/strikethrough rectangles) in local coordinates, for
    /// text-to-outlines export. Uses exactly the glyphs and positions <see cref="Draw"/> uses.
    /// Caller disposes.
    public SKPath OutlinePath()
    {
        using var builder = new SKPathBuilder(data.Glyphs.Value.Outlines);
        foreach (var rect in DecorationRects()) builder.AddRect(rect.ToSKRect(), SKPathDirection.Clockwise);
        return builder.Detach();
    }

    /// Size of the text without wrapping (longest line × total height).
    public static SizeD NaturalSize(TextContent content)
    {
        var layout = new TextLayout(content, 100_000);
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
        public Lazy<Blobs> Blobs { get; }
        public Lazy<GlyphGeometry> Glyphs { get; }

        public LayoutData()
        {
            Blobs = new Lazy<Blobs>(BuildBlobs, LazyThreadSafetyMode.ExecutionAndPublication);
            Glyphs = new Lazy<GlyphGeometry>(BuildGlyphs, LazyThreadSafetyMode.ExecutionAndPublication);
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
                    outlines.AddPath(glyph, (float)line.Origin.X + run.Positions[i].X, (float)line.Origin.Y + run.Positions[i].Y,
                                     SKPathAddMode.Append);
                }
            });
            var path = outlines.Detach();
            _ = path.Bounds; // computed once here, so concurrent readers never race to fill it in
            _ = path.TightBounds;
            return new GlyphGeometry(path, anyColor ? color.Build() : null);
        }

        static void Add(SKTextBlobBuilder builder, GlyphRun run, SKFont font, PointD origin)
        {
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
            var key = ((TextContent)content.Copy(), width);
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

            return new LayoutData
            {
                Lines = lines.ToArray(),
                Size = new SizeD(width, used),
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
                for (int g = 0; g < run.Glyphs.Length; g++)
                {
                    var sg = run.Glyphs[g];
                    glyphs[g] = sg.Glyph;
                    positions[g] = new SKPoint((float)(x + sg.XOffset), (float)sg.YOffset);
                    x += sg.Advance;
                }
                var (utf8, clusters) = Utf8Clusters(text, run);
                placed[count++] = new GlyphRun { Face = faces[run.FaceIndex], Glyphs = glyphs, Positions = positions, Utf8 = utf8, Clusters = clusters };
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

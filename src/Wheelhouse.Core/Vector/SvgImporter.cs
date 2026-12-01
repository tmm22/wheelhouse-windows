using System.Text;

namespace Wheelhouse.Core;

/// Why an SVG couldn't be imported.
public enum SvgImportErrorKind
{
    /// Thrown with a custom message rather than one of the cases below.
    Other,
    /// The file isn't well-formed XML.
    MalformedXml,
    /// The root element isn't <c>&lt;svg&gt;</c>.
    NotSvg,
    /// Nothing visible was found.
    Empty,
}

/// Why an SVG import failed. Messages are ready to show to the user (the Mac version's wording).
public sealed class SvgImportException : Exception
{
    public SvgImportErrorKind Kind { get; }

    public SvgImportException(string message) : base(message) { Kind = SvgImportErrorKind.Other; }

    SvgImportException(SvgImportErrorKind kind, string message) : base(message) { Kind = kind; }

    public static SvgImportException MalformedXml(string detail) =>
        new(SvgImportErrorKind.MalformedXml, $"The SVG file could not be read ({detail}).");
    public static SvgImportException NotSvg() =>
        new(SvgImportErrorKind.NotSvg, "The file is not an SVG document.");
    public static SvgImportException Empty() =>
        new(SvgImportErrorKind.Empty, "The SVG file doesn't contain anything Wheelhouse can show.");
}

public sealed record SvgImportResult
{
    /// The SVG's own size in design units (CSS px).
    public SizeD Size { get; init; }
    /// Elements positioned in the SVG's own coordinate space (origin = top-left of the viewport).
    public List<Element> Elements { get; init; } = [];
    /// Image assets referenced by imported image elements.
    public AssetMap Assets { get; init; } = [];
    /// Union of the elements' bounding boxes.
    public RectD ContentBounds => Elements.Count == 0 ? RectD.Null : Elements.Select(e => e.BoundingBox).Aggregate((a, b) => a.Union(b));
}

/// Converts SVG documents into editable Wheelhouse elements.
///
/// Paths, basic shapes, groups, <c>use</c>, transforms, CSS <c>&lt;style&gt;</c> rules, inline styles,
/// presentation attributes, opacity, gradients (approximated by their average colour), text and embedded
/// images are supported. Consecutive vector shapes are merged into a single vector element so a logo
/// stays one piece.
public static class SvgImporter
{
    /// Imports SVG data. <paramref name="baseDirectory"/> resolves relative image references (images
    /// are only loaded from disk when it is given); <paramref name="source"/> is recorded on vectors.
    /// Throws <see cref="SvgImportException"/>.
    public static SvgImportResult ImportSvg(byte[] data, string? baseDirectory = null, LinkedSource? source = null)
    {
        var root = XmlTreeNode.Parse(data);
        if (root.Name != "svg") throw SvgImportException.NotSvg();

        var context = new Context(root, baseDirectory);
        var viewport = context.ViewportOf(root);
        var state = new State { Ctm = viewport.Transform };
        context.Process(root, state, isRoot: true);

        var elements = new List<Element>();
        var assets = new AssetMap();
        var pendingPaths = new List<VectorPath>();

        void FlushPaths()
        {
            if (pendingPaths.Count == 0) return;
            var bounds = pendingPaths.Aggregate(RectD.Null, (r, p) => r.Union(PathGeometry.TightBounds(p.Data)));
            if (bounds.IsNull) { pendingPaths.Clear(); return; }
            if (bounds.Width < 1) bounds = bounds.InsetBy(-(1 - bounds.Width) / 2, 0);
            if (bounds.Height < 1) bounds = bounds.InsetBy(0, -(1 - bounds.Height) / 2);
            var vector = new VectorContent(pendingPaths, bounds, source?.Copy());
            elements.Add(new Element(bounds, vector));
            pendingPaths.Clear();
        }

        foreach (var item in context.Items)
        {
            switch (item)
            {
                case PathItem path:
                    pendingPaths.Add(path.Path);
                    break;
                case TextItem text:
                    FlushPaths();
                    elements.Add(text.MakeElement());
                    break;
                case ImageItem image:
                    {
                        FlushPaths();
                        ImageImport.Prepared prepared;
                        try { prepared = ImageImport.Prepare(image.Data); }
                        catch (ImageImportException) { continue; }
                        var id = Guid.NewGuid();
                        assets[id] = prepared.Data;
                        elements.Add(new Element(image.Frame, new ImageContent(id, prepared.PixelSize))
                        {
                            Rotation = image.Rotation,
                            Opacity = image.Opacity,
                        });
                        break;
                    }
            }
        }
        FlushPaths();

        if (elements.Count == 0) throw SvgImportException.Empty();
        return new SvgImportResult { Size = viewport.Size, Elements = elements, Assets = assets };
    }

    /// Imports a file; <paramref name="linked"/> records it as the vector's source (logo library) together
    /// with its last-write time, so the element can be refreshed when the file changes.
    /// File errors (missing file, no access) are thrown as the usual I/O exceptions.
    public static SvgImportResult ImportSvg(string path, bool linked = false)
    {
        var fullPath = Path.GetFullPath(path);
        var data = File.ReadAllBytes(fullPath);
        LinkedSource? source = null;
        if (linked)
        {
            DateTimeOffset? modified;
            try { modified = new DateTimeOffset(File.GetLastWriteTimeUtc(fullPath), TimeSpan.Zero); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { modified = null; }
            source = new LinkedSource(fullPath, modified);
        }
        return ImportSvg(data, Path.GetDirectoryName(fullPath), source);
    }

    /// Quick check used by drag-and-drop and paste.
    public static bool LooksLikeSvg(byte[] data)
    {
        var head = Encoding.UTF8.GetString(data, 0, Math.Min(data.Length, 4096));
        return head.Contains("<svg", StringComparison.Ordinal);
    }

    // MARK: - Internals

    internal abstract record Item;

    internal sealed record PathItem(VectorPath Path) : Item;

    internal sealed record ImageItem(byte[] Data, RectD Frame, double Rotation, double Opacity) : Item;

    internal sealed record TextItem(
        IReadOnlyList<string> Lines, PointD BaselineOrigin, IReadOnlyList<string> FontFamilies, double FontSize,
        int Weight, bool Italic, string Anchor, RGBAColor Color, double LetterSpacing, double Rotation,
        double? LineSpacing) : Item
    {
        public Element MakeElement()
        {
            var family = FontResolver.FirstInstalledFamily(FontFamilies) ?? TextContent.DefaultFontFamily;
            var psName = FontResolver.PostScriptName(family, Weight, Italic) ?? TextContent.DefaultPostScriptName;
            var content = new TextContent(string.Join('\n', Lines))
            {
                FontFamily = family,
                PostScriptName = psName,
                FontSize = Math.Max(1, FontSize),
                Color = Color,
                LetterSpacing = LetterSpacing,
                Alignment = Anchor switch
                {
                    "middle" => TextAlignment.Center,
                    "end" => TextAlignment.Right,
                    _ => TextAlignment.Left,
                },
            };
            if (LineSpacing is { } lineSpacing && FontSize > 0)
            {
                double natural = FontResolver.NaturalLineHeight(content);
                if (natural > 0) content.LineHeight = Math.Clamp(lineSpacing / natural, 0.5, 4);
            }
            // Measure unconstrained to get a width that holds the longest line without wrapping.
            var measured = TextLayout.NaturalSize(content);
            double width = Math.Ceiling(measured.Width) + 2;
            var layout = new TextLayout(content, width);
            double firstBaseline = layout.LineOrigins.Count > 0 ? layout.LineOrigins[0].Y : FontSize;
            double x = BaselineOrigin.X;
            switch (content.Alignment)
            {
                case TextAlignment.Center: x -= width / 2; break;
                case TextAlignment.Right: x -= width; break;
                default: x -= 1; break;
            }
            // Rotation pivots around the box centre; compensate so the baseline origin stays put.
            var frame = new RectD(x, BaselineOrigin.Y - firstBaseline, width, layout.Size.Height);
            if (Rotation != 0)
            {
                var anchorLocal = new PointD(BaselineOrigin.X - frame.MinX, firstBaseline);
                var center = new PointD(frame.Width / 2, frame.Height / 2);
                var rotated = new PointD(anchorLocal.X - center.X, anchorLocal.Y - center.Y)
                    .Applying(AffineD.Rotation(Rotation * Math.PI / 180));
                var newCenter = new PointD(BaselineOrigin.X - rotated.X, BaselineOrigin.Y - rotated.Y);
                frame.Origin = new PointD(newCenter.X - frame.Width / 2, newCenter.Y - frame.Height / 2);
            }
            return new Element(frame, content) { Rotation = Rotation };
        }
    }

    /// Inherited presentation state while walking the tree.
    internal struct State
    {
        public AffineD Ctm = AffineD.Identity;
        public SvgPaint Fill = new SvgPaint.Color(RGBAColor.Black);
        public double FillOpacity = 1;
        public FillRule FillRule = FillRule.NonZero;
        public SvgPaint Stroke = SvgPaint.None;
        public double StrokeWidth = 1;
        public double StrokeOpacity = 1;
        public StrokeJoin LineJoin = StrokeJoin.Miter;
        public StrokeCap LineCap = StrokeCap.Butt;
        public StrokeDash Dash = StrokeDash.Solid;
        public double Opacity = 1;
        public RGBAColor Color = RGBAColor.Black;
        public IReadOnlyList<string> FontFamilies = ["Helvetica"];
        public double FontSize = 16;
        public int FontWeight = 400;
        public bool Italic = false;
        public string TextAnchor = "start";
        public double LetterSpacing = 0;
        public bool Visible = true;

        public State() { }
    }

    internal readonly record struct Viewport(SizeD Size, AffineD Transform);

    internal sealed class Context
    {
        /// Nested <c>use</c> references are followed at most this deep, which also breaks reference cycles.
        public const int MaxUseDepth = 16;
        /// Gradient <c>href</c> chains are followed at most this deep.
        public const int MaxGradientDepth = 8;

        readonly string? baseDirectory;
        readonly SvgStyleSheet stylesheet;
        readonly Dictionary<string, XmlTreeNode> ids = new(StringComparer.Ordinal);
        public List<Item> Items { get; } = [];

        public Context(XmlTreeNode root, string? baseDirectory)
        {
            this.baseDirectory = baseDirectory;
            var css = new StringBuilder();
            root.Walk(node =>
            {
                if (node.Name == "style") css.Append(node.AllText).Append('\n');
            });
            stylesheet = new SvgStyleSheet(css.ToString());
            root.Walk(node =>
            {
                if (node["id"] is { } id) ids[id] = node;
            });
        }

        public Viewport ViewportOf(XmlTreeNode node)
        {
            var vb = NumberScanner.Numbers(node["viewBox"] ?? "");
            RectD? viewBox = vb.Count == 4 && vb[2] > 0 && vb[3] > 0 ? new RectD(vb[0], vb[1], vb[2], vb[3]) : null;
            double? width = SvgValues.Length(node["width"], reference: viewBox?.Width ?? 300);
            double? height = SvgValues.Length(node["height"], reference: viewBox?.Height ?? 150);
            if (viewBox is { } box)
            {
                if (width is null && height is null)
                {
                    width = box.Width; height = box.Height;
                }
                else if (width is null && height is { } h)
                {
                    width = h * box.Width / box.Height;
                }
                else if (height is null && width is { } w)
                {
                    height = w * box.Height / box.Width;
                }
            }
            var size = new SizeD(width ?? 300, height ?? 150);
            if (viewBox is not { } vbox) return new Viewport(size, AffineD.Identity);

            var par = (node["preserveAspectRatio"] ?? "xMidYMid meet").TrimSpaces();
            double sx = size.Width / vbox.Width, sy = size.Height / vbox.Height;
            double tx = 0, ty = 0;
            if (!par.StartsWith("none", StringComparison.Ordinal))
            {
                double s = par.Contains("slice", StringComparison.Ordinal) ? Math.Max(sx, sy) : Math.Min(sx, sy);
                sx = s; sy = s;
                double extraX = size.Width - vbox.Width * s, extraY = size.Height - vbox.Height * s;
                if (par.Contains("xMid", StringComparison.Ordinal) || par.Length == 0) tx = extraX / 2;
                else if (par.Contains("xMax", StringComparison.Ordinal)) tx = extraX;
                if (par.Contains("YMid", StringComparison.Ordinal) || par.Length == 0) ty = extraY / 2;
                else if (par.Contains("YMax", StringComparison.Ordinal)) ty = extraY;
            }
            var t = AffineD.Translation(-vbox.MinX, -vbox.MinY)
                .Concat(AffineD.Scale(sx, sy))
                .Concat(AffineD.Translation(tx, ty));
            return new Viewport(size, t);
        }

        /// Presentation attributes, overridden by matching CSS rules, overridden by the inline <c>style</c>.
        public Dictionary<string, string> PropertiesOf(XmlTreeNode node)
        {
            var props = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var key in PresentationAttributes)
            {
                if (node[key] is { } v) props[key] = v;
            }
            foreach (var (key, value) in stylesheet.DeclarationsFor(node)) props[key] = value;
            if (node["style"] is { } inline)
            {
                foreach (var (key, value) in SvgStyleSheet.Declarations(inline)) props[key] = value;
            }
            return props;
        }

        static readonly string[] PresentationAttributes =
        [
            "fill", "fill-opacity", "fill-rule", "stroke", "stroke-width", "stroke-opacity", "stroke-linejoin",
            "stroke-linecap", "stroke-dasharray", "opacity", "display", "visibility", "color", "font-family",
            "font-size", "font-weight", "font-style", "text-anchor", "letter-spacing", "font",
        ];

        static string? Get(Dictionary<string, string> props, string key) => props.TryGetValue(key, out var v) ? v : null;

        public void Apply(Dictionary<string, string> props, ref State state)
        {
            if (Get(props, "color") is { } colorText && SvgValues.Color(colorText) is { } color) state.Color = color;
            if (SvgValues.Paint(Get(props, "fill")) is { } fill) state.Fill = fill;
            if (SvgValues.Paint(Get(props, "stroke")) is { } stroke) state.Stroke = stroke;
            if (SvgValues.Number(Get(props, "fill-opacity")) is { } fillOpacity) state.FillOpacity = Clamp01(fillOpacity);
            if (SvgValues.Number(Get(props, "stroke-opacity")) is { } strokeOpacity) state.StrokeOpacity = Clamp01(strokeOpacity);
            if (Get(props, "fill-rule") is { } rule) state.FillRule = rule.TrimSpaces() == "evenodd" ? FillRule.EvenOdd : FillRule.NonZero;
            if (SvgValues.Length(Get(props, "stroke-width"), reference: 100, fontSize: state.FontSize) is { } strokeWidth)
            {
                state.StrokeWidth = Math.Max(0, strokeWidth);
            }
            if (Get(props, "stroke-linejoin") is { } join)
            {
                state.LineJoin = join.Contains("round", StringComparison.Ordinal) ? StrokeJoin.Round
                    : join.Contains("bevel", StringComparison.Ordinal) ? StrokeJoin.Bevel : StrokeJoin.Miter;
            }
            if (Get(props, "stroke-linecap") is { } cap)
            {
                state.LineCap = cap.Contains("round", StringComparison.Ordinal) ? StrokeCap.Round
                    : cap.Contains("square", StringComparison.Ordinal) ? StrokeCap.Square : StrokeCap.Butt;
            }
            if (Get(props, "stroke-dasharray") is { } dash)
            {
                var values = NumberScanner.Numbers(dash);
                if (dash.TrimSpaces() == "none" || values.All(v => v == 0))
                {
                    state.Dash = StrokeDash.Solid;
                }
                else
                {
                    state.Dash = (values.Count > 0 ? values[0] : 0) <= state.StrokeWidth ? StrokeDash.Dotted : StrokeDash.Dashed;
                }
            }
            if (Get(props, "visibility") is { } visibility)
            {
                state.Visible = !(visibility.Contains("hidden", StringComparison.Ordinal) || visibility.Contains("collapse", StringComparison.Ordinal));
            }
            if (Get(props, "font-size") is { } fontSizeText
                && SvgValues.Length(fontSizeText, reference: state.FontSize, fontSize: state.FontSize) is { } fontSize)
            {
                state.FontSize = fontSize;
            }
            if (Get(props, "font-family") is { } families)
            {
                state.FontFamilies = families.Split(',')
                    .Select(f => f.Trim(' ', '\'', '"', '\t', '\n'))
                    .Where(f => f.Length > 0)
                    .ToArray();
            }
            if (Get(props, "font-weight")?.TrimSpaces() is { } weight)
            {
                switch (weight)
                {
                    case "normal": state.FontWeight = 400; break;
                    case "bold": state.FontWeight = 700; break;
                    case "bolder": state.FontWeight = Math.Min(900, state.FontWeight + 300); break;
                    case "lighter": state.FontWeight = Math.Max(100, state.FontWeight - 300); break;
                    default:
                        if (ParseInt(weight) is { } w) state.FontWeight = w;
                        break;
                }
            }
            if (Get(props, "font-style") is { } style)
            {
                state.Italic = style.Contains("italic", StringComparison.Ordinal) || style.Contains("oblique", StringComparison.Ordinal);
            }
            if (Get(props, "text-anchor") is { } anchor) state.TextAnchor = anchor.TrimSpaces();
            if (Get(props, "letter-spacing") is { } spacingText
                && SvgValues.Length(spacingText, reference: 0, fontSize: state.FontSize) is { } spacing)
            {
                state.LetterSpacing = spacing;
            }
        }

        /// A node waiting to be processed, with the state it inherits and the number of <c>use</c>
        /// references followed to reach it.
        readonly record struct Pending(XmlTreeNode Node, State State, bool IsRoot, int UseDepth);

        /// Walks the tree in document order, collecting <see cref="Items"/>. The walk keeps its own stack
        /// (children are visited exactly as a recursive walk would visit them), so even absurdly deep
        /// nesting can't overflow the thread's stack.
        public void Process(XmlTreeNode root, State rootState, bool isRoot = false)
        {
            var pending = new Stack<Pending>();
            pending.Push(new Pending(root, rootState, isRoot, 0));
            while (pending.TryPop(out var next)) Process(next, pending);
        }

        void Process(Pending item, Stack<Pending> pending)
        {
            var node = item.Node;
            var props = PropertiesOf(node);
            if (Get(props, "display")?.TrimSpaces() == "none") return;
            var state = item.State;
            Apply(props, ref state);
            if (SvgValues.Number(Get(props, "opacity")) is { } opacity) state.Opacity *= Clamp01(opacity);
            if (!item.IsRoot)
            {
                state.Ctm = SvgValues.Transform(node["transform"]).Concat(state.Ctm);
            }

            // Children are pushed last-first so the first child is processed next, together with its subtree.
            void PushChildren(XmlTreeNode parent, State childState, int useDepth)
            {
                var children = parent.ElementChildren.ToList();
                for (int i = children.Count - 1; i >= 0; i--) pending.Push(new Pending(children[i], childState, false, useDepth));
            }

            switch (node.Name)
            {
                case "svg" when !item.IsRoot:
                    {
                        var nested = state;
                        double x = SvgValues.Length(node["x"]) ?? 0, y = SvgValues.Length(node["y"]) ?? 0;
                        nested.Ctm = ViewportOf(node).Transform
                            .Concat(AffineD.Translation(x, y))
                            .Concat(state.Ctm);
                        PushChildren(node, nested, item.UseDepth);
                        break;
                    }
                case "svg" or "g" or "a" or "switch":
                    PushChildren(node, state, item.UseDepth);
                    break;
                case "use":
                    {
                        if (item.UseDepth >= MaxUseDepth) return;
                        var href = node["href"] ?? node["xlink:href"] ?? "";
                        if (!href.StartsWith('#') || !ids.TryGetValue(href[1..], out var target)) return;
                        var useState = state;
                        double x = SvgValues.Length(node["x"]) ?? 0, y = SvgValues.Length(node["y"]) ?? 0;
                        useState.Ctm = AffineD.Translation(x, y).Concat(state.Ctm);
                        if (target.Name == "symbol")
                        {
                            PushChildren(target, useState, item.UseDepth + 1);
                        }
                        else
                        {
                            pending.Push(new Pending(target, useState, false, item.UseDepth + 1));
                        }
                        break;
                    }
                case "path" or "rect" or "circle" or "ellipse" or "line" or "polyline" or "polygon":
                    {
                        if (!state.Visible || GeometryOf(node, state) is not { IsEmpty: false } data) return;
                        AddPath(data.Applying(state.Ctm), node, state);
                        break;
                    }
                case "text":
                    if (!state.Visible) return;
                    AddText(node, state);
                    break;
                case "image":
                    if (!state.Visible) return;
                    AddImage(node, state);
                    break;
                default:
                    break; // defs, symbol, style, metadata, gradients, clipPath, mask, etc.
            }
        }

        public PathData? GeometryOf(XmlTreeNode node, State state)
        {
            double Len(string key, double reference = 0) =>
                SvgValues.Length(node[key], reference, state.FontSize) ?? 0;
            switch (node.Name)
            {
                case "path":
                    try { return SvgPathParser.Parse(node["d"] ?? ""); }
                    catch (SvgPathException) { return null; }
                case "rect":
                    {
                        double w = Len("width"), h = Len("height");
                        if (!(w > 0 && h > 0)) return null;
                        double? rx = SvgValues.Length(node["rx"]);
                        double? ry = SvgValues.Length(node["ry"]);
                        rx ??= ry;
                        ry ??= rx;
                        var rect = new RectD(Len("x"), Len("y"), w, h);
                        double crx = Math.Min(rx ?? 0, w / 2), cry = Math.Min(ry ?? 0, h / 2);
                        return crx > 0 && cry > 0 ? PathGeometry.RoundedRect(rect, crx, cry) : PathGeometry.Rect(rect);
                    }
                case "circle":
                    {
                        double r = Len("r");
                        if (!(r > 0)) return null;
                        return PathGeometry.Ellipse(new RectD(Len("cx") - r, Len("cy") - r, 2 * r, 2 * r));
                    }
                case "ellipse":
                    {
                        double rx = Len("rx"), ry = Len("ry");
                        if (!(rx > 0 && ry > 0)) return null;
                        return PathGeometry.Ellipse(new RectD(Len("cx") - rx, Len("cy") - ry, 2 * rx, 2 * ry));
                    }
                case "line":
                    return new PathData([
                        PathCommand.Move(new PointD(Len("x1"), Len("y1"))),
                        PathCommand.Line(new PointD(Len("x2"), Len("y2"))),
                    ]);
                case "polyline" or "polygon":
                    {
                        var values = NumberScanner.Numbers(node["points"] ?? "");
                        if (values.Count < 4) return null;
                        var commands = new List<PathCommand>();
                        for (int i = 0; i < values.Count - 1; i += 2)
                        {
                            var p = new PointD(values[i], values[i + 1]);
                            commands.Add(commands.Count == 0 ? PathCommand.Move(p) : PathCommand.Line(p));
                        }
                        if (node.Name == "polygon") commands.Add(PathCommand.Close);
                        return new PathData(commands);
                    }
                default:
                    return null;
            }
        }

        RGBAColor? Resolve(SvgPaint paint, double opacity, State state) => paint switch
        {
            SvgPaint.Color c => c.Value.WithAlpha(c.Value.Alpha * opacity),
            SvgPaint.CurrentColor => state.Color.WithAlpha(state.Color.Alpha * opacity),
            SvgPaint.Reference r => GradientColor(r.Id, 0) is { } g
                ? g.WithAlpha(g.Alpha * opacity)
                : r.Fallback is { } f ? f.WithAlpha(f.Alpha * opacity) : null,
            _ => null,
        };

        /// Gradients are approximated by the average of their stop colours.
        RGBAColor? GradientColor(string id, int depth)
        {
            if (depth >= MaxGradientDepth || !ids.TryGetValue(id, out var node)) return null;
            var stops = node.ElementChildren.Where(c => c.Name == "stop").ToList();
            if (stops.Count == 0)
            {
                var href = node["href"] ?? node["xlink:href"] ?? "";
                return href.StartsWith('#') ? GradientColor(href[1..], depth + 1) : null;
            }
            double r = 0, g = 0, b = 0, a = 0;
            foreach (var stop in stops)
            {
                var props = PropertiesOf(stop);
                var color = SvgValues.Color(Get(props, "stop-color") ?? stop["stop-color"]) ?? RGBAColor.Black;
                double alpha = SvgValues.Number(Get(props, "stop-opacity") ?? stop["stop-opacity"]) ?? 1;
                r += color.Red; g += color.Green; b += color.Blue; a += color.Alpha * alpha;
            }
            double n = stops.Count;
            return new RGBAColor(r / n, g / n, b / n, a / n);
        }

        void AddPath(PathData data, XmlTreeNode node, State state)
        {
            RGBAColor? fill = node.Name == "line" ? null : Resolve(state.Fill, state.FillOpacity, state);
            Stroke? stroke = null;
            if (Resolve(state.Stroke, state.StrokeOpacity, state) is { } strokeColor && state.StrokeWidth > 0)
            {
                double scale = Math.Sqrt(Math.Abs(state.Ctm.A * state.Ctm.D - state.Ctm.B * state.Ctm.C));
                stroke = new Stroke(strokeColor, state.StrokeWidth * scale, state.Dash, state.LineJoin, state.LineCap);
            }
            if (fill is null && stroke is null) return;
            Items.Add(new PathItem(new VectorPath(data, fill, stroke) { FillRule = state.FillRule, Opacity = state.Opacity }));
        }

        void AddText(XmlTreeNode node, State state)
        {
            // Collect lines: each tspan with its own y (or dy) starts a new line.
            var lines = new List<string>();
            var current = new StringBuilder();
            double firstX = SvgValues.Length(FirstValue(node["x"])) ?? 0;
            double firstY = SvgValues.Length(FirstValue(node["y"])) ?? 0;
            var lineYs = new List<double>();
            bool sawPositionedSpan = false;

            void Visit(XmlTreeNode n)
            {
                // Spans nested deeper than the stack allows (never seen in real files) are ignored.
                if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack()) return;
                foreach (var child in n.Children)
                {
                    if (child.Name == "#text")
                    {
                        current.Append(child.Text);
                    }
                    else if (child.Name == "tspan")
                    {
                        bool hasY = child["y"] is not null;
                        bool hasDy = (SvgValues.Length(FirstValue(child["dy"])) ?? 0) != 0;
                        if (hasY || hasDy)
                        {
                            if (current.ToString().Trim().Length > 0 || sawPositionedSpan)
                            {
                                lines.Add(current.ToString());
                                current.Clear();
                            }
                            if (!sawPositionedSpan && lines.Count == 0)
                            {
                                if (SvgValues.Length(FirstValue(child["x"])) is { } x) firstX = x;
                                if (SvgValues.Length(FirstValue(child["y"])) is { } y) firstY = y;
                            }
                            if (SvgValues.Length(FirstValue(child["y"])) is { } lineY) lineYs.Add(lineY);
                            sawPositionedSpan = true;
                        }
                        Visit(child);
                    }
                }
            }
            Visit(node);
            lines.Add(current.ToString());
            lines = lines.Select(l => l.Replace("\n", " ", StringComparison.Ordinal).TrimSpaces()).ToList();
            while (lines.Count > 1 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
            if (!lines.Any(l => l.Length > 0)) return;

            // Use style from the first tspan if the text element itself has none.
            var textState = state;
            if (node.Descendants("tspan").FirstOrDefault() is { } span)
            {
                Apply(PropertiesOf(span), ref textState);
            }
            var ctm = textState.Ctm;
            double scale = Math.Sqrt(Math.Abs(ctm.A * ctm.D - ctm.B * ctm.C));
            double rotation = Math.Atan2(ctm.B, ctm.A) * 180 / Math.PI;
            var origin = new PointD(firstX, firstY).Applying(ctm);
            var color = Resolve(textState.Fill, textState.FillOpacity * textState.Opacity, textState) ?? RGBAColor.Black;
            double? spacing = lineYs.Count >= 2 ? (lineYs[1] - lineYs[0]) * scale : null;
            Items.Add(new TextItem(lines, origin, textState.FontFamilies, textState.FontSize * scale, textState.FontWeight,
                                   textState.Italic, textState.TextAnchor, color, textState.LetterSpacing * scale,
                                   rotation, spacing));
        }

        /// The first entry of a list attribute such as <c>x="10 20 30"</c>.
        static string? FirstValue(string? s) =>
            s?.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

        void AddImage(XmlTreeNode node, State state)
        {
            var href = node["href"] ?? node["xlink:href"] ?? "";
            byte[]? data = null;
            if (href.StartsWith("data:", StringComparison.Ordinal))
            {
                data = DecodeDataUrl(href);
            }
            else if (href.Length > 0 && baseDirectory is not null)
            {
                data = ReadLocalImage(href, baseDirectory);
            }
            if (data is null) return;
            double x = SvgValues.Length(node["x"]) ?? 0, y = SvgValues.Length(node["y"]) ?? 0;
            double w = SvgValues.Length(node["width"]) ?? 0, h = SvgValues.Length(node["height"]) ?? 0;
            if ((w == 0 || h == 0) && ImageImport.PixelSize(data) is { } size)
            {
                if (w == 0 && h == 0) { w = size.Width; h = size.Height; }
                else if (w == 0) w = h * size.Width / size.Height;
                else h = w * size.Height / size.Width;
            }
            if (!(w > 0 && h > 0)) return;
            // Decompose the CTM into scale + rotation; skew is ignored.
            var ctm = state.Ctm;
            double sx = Hypot(ctm.A, ctm.B), sy = Hypot(ctm.C, ctm.D);
            double rotation = Math.Atan2(ctm.B, ctm.A) * 180 / Math.PI;
            var centre = new PointD(x + w / 2, y + h / 2).Applying(ctm);
            var scaled = new SizeD(w * sx, h * sy);
            var frame = new RectD(centre.X - scaled.Width / 2, centre.Y - scaled.Height / 2, scaled.Width, scaled.Height);
            Items.Add(new ImageItem(data, frame, rotation, state.Opacity));
        }

        static double Hypot(double a, double b) => Math.Sqrt(a * a + b * b);

        static double Clamp01(double v) => Math.Min(Math.Max(v, 0), 1);

        /// Integer as Swift's <c>Int(_:)</c> reads it: optional sign and digits only.
        static int? ParseInt(string s) =>
            int.TryParse(s, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var v)
                ? v : null;
    }

    // MARK: - Image references

    /// Decodes a <c>data:</c> URL: base64 payloads, or percent-encoded UTF-8 text otherwise.
    internal static byte[]? DecodeDataUrl(string href)
    {
        int comma = href.IndexOf(',');
        if (comma < 0) return null;
        var header = href[..comma];
        var payload = href[(comma + 1)..];
        if (header.Contains(";base64", StringComparison.Ordinal))
        {
            var compact = string.Concat(payload.Where(c => !char.IsWhiteSpace(c)));
            if (compact.Length % 4 != 0) return null;
            var buffer = new byte[compact.Length / 4 * 3];
            return Convert.TryFromBase64String(compact, buffer, out int written) ? buffer[..written] : null;
        }
        return PercentDecode(payload);
    }

    /// Strict percent-decoding: null for malformed escapes or bytes that aren't valid UTF-8.
    static byte[]? PercentDecode(string text)
    {
        var bytes = new List<byte>(text.Length);
        var utf8 = Encoding.UTF8;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '%')
            {
                if (i + 2 >= text.Length || !Uri.IsHexDigit(text[i + 1]) || !Uri.IsHexDigit(text[i + 2])) return null;
                bytes.Add((byte)Convert.ToInt32(text.Substring(i + 1, 2), 16));
                i += 2;
            }
            else
            {
                bytes.AddRange(utf8.GetBytes(c.ToString()));
            }
        }
        var array = bytes.ToArray();
        try
        {
            _ = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(array);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
        return array;
    }

    /// Reads an image referenced by a relative path, an absolute path or a <c>file:</c> URL. Network
    /// locations (UNC paths such as <c>\\server\share</c>, <c>file://server/…</c>) and other URL schemes
    /// are never opened. Any failure means "no image".
    internal static byte[]? ReadLocalImage(string href, string baseDirectory)
    {
        try
        {
            string path;
            if (href.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                if (!Uri.TryCreate(href, UriKind.Absolute, out var uri) || !uri.IsFile || uri.IsUnc) return null;
                path = uri.LocalPath;
            }
            else
            {
                if (LooksLikeUrl(href)) return null;
                var relative = href.Replace('/', Path.DirectorySeparatorChar);
                path = Path.GetFullPath(Path.Combine(baseDirectory, relative));
            }
            if (IsNetworkPath(path)) return null;
            return File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                                      or NotSupportedException or System.Security.SecurityException or UriFormatException)
        {
            return null;
        }
    }

    /// "http://…", "https:…", "ftp:…" — but not a Windows drive path such as "C:\…" or "C:/…".
    static bool LooksLikeUrl(string href)
    {
        int colon = href.IndexOf(':');
        if (colon <= 1) return false;
        var scheme = href.AsSpan(0, colon);
        foreach (char ch in scheme)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '+' or '-' or '.')) return false;
        }
        return char.IsAsciiLetter(scheme[0]);
    }

    static bool IsNetworkPath(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal);
}

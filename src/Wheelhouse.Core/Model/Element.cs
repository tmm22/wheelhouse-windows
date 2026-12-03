namespace Wheelhouse.Core;

// The document model. These are mutable records: `==` compares contents (like Swift's Equatable
// structs) and Copy() makes an independent deep copy. Editing code follows the Mac version's
// pattern: clone the design, change the copy, compare, then commit as one undo step.

/// Anything placed on the artboard.
public sealed record Element
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    /// The unrotated box, in design coordinates.
    public RectD Frame { get; set; }
    /// Clockwise rotation in degrees around the frame's centre.
    public double Rotation { get; set; }
    public bool FlipX { get; set; }
    public bool FlipY { get; set; }
    public double Opacity { get; set; } = 1;
    public bool IsLocked { get; set; }
    public bool IsHidden { get; set; }
    public Shadow? Shadow { get; set; }
    public ElementContent Content { get; set; }

    public Element(RectD frame, ElementContent content, string? name = null, Guid? id = null)
    {
        Id = id ?? Guid.NewGuid();
        Frame = frame;
        Content = content;
        Name = name ?? content.DefaultName;
    }

    public Element Copy() => this with { Content = Content.Copy(), Shadow = Shadow?.Copy() };

    // MARK: Geometry

    public PointD Center
    {
        get => new(Frame.MidX, Frame.MidY);
        set
        {
            var f = Frame;
            f.X = value.X - f.Width / 2;
            f.Y = value.Y - f.Height / 2;
            Frame = f;
        }
    }

    /// Maps the element's local box (origin top-left, size Frame.Size) into design coordinates,
    /// including rotation and flips.
    public AffineD Transform =>
        AffineD.Translation(Frame.MidX, Frame.MidY)
            .Rotated(Rotation * Math.PI / 180)
            .Scaled(FlipX ? -1 : 1, FlipY ? -1 : 1)
            .Translated(-Frame.Width / 2, -Frame.Height / 2);

    /// The four corners in design coordinates: top-left, top-right, bottom-right, bottom-left
    /// (of the unflipped local box).
    public PointD[] Corners
    {
        get
        {
            var rot = AffineD.Translation(Frame.MidX, Frame.MidY)
                .Rotated(Rotation * Math.PI / 180)
                .Translated(-Frame.Width / 2, -Frame.Height / 2);
            double w = Frame.Width, h = Frame.Height;
            return [new PointD(0, 0).Applying(rot), new PointD(w, 0).Applying(rot),
                    new PointD(w, h).Applying(rot), new PointD(0, h).Applying(rot)];
        }
    }

    /// Axis-aligned bounds of the rotated element.
    public RectD BoundingBox => RectD.Enclosing(Corners);

    /// Whether a design-space point lies within the element's (rotated) box.
    public bool Contains(PointD point, double tolerance = 0)
    {
        var local = point.Applying(Transform.Inverted());
        return new RectD(0, 0, Frame.Width, Frame.Height).InsetBy(-tolerance, -tolerance).Contains(local);
    }

    public ElementKind Kind => Content.Kind;
}

public enum ElementKind { Text, Shape, Image, Vector, Frame }

/// What an element shows. Exactly one of <see cref="TextContent"/>, <see cref="ShapeContent"/>,
/// <see cref="ImageContent"/>, <see cref="VectorContent"/> or <see cref="FrameContent"/>.
public abstract record ElementContent
{
    public abstract ElementKind Kind { get; }
    public abstract string DefaultName { get; }
    public abstract ElementContent Copy();
}

// MARK: - Styles

public enum StrokeDash { Solid, Dashed, Dotted }
public enum StrokeJoin { Miter, Round, Bevel }
public enum StrokeCap { Butt, Round, Square }

public sealed record Stroke
{
    public RGBAColor Color { get; set; } = RGBAColor.Black;
    public double Width { get; set; } = 2;
    public StrokeDash Dash { get; set; } = StrokeDash.Solid;
    public StrokeJoin Join { get; set; } = StrokeJoin.Miter;
    public StrokeCap Cap { get; set; } = StrokeCap.Butt;

    public Stroke() { }
    public Stroke(RGBAColor color, double width = 2, StrokeDash dash = StrokeDash.Solid,
                  StrokeJoin join = StrokeJoin.Miter, StrokeCap cap = StrokeCap.Butt)
    {
        Color = color; Width = width; Dash = dash; Join = join; Cap = cap;
    }

    public double[] DashPattern => Dash switch
    {
        StrokeDash.Dashed => [Width * 3, Width * 2],
        StrokeDash.Dotted => [0, Width * 2],
        _ => [],
    };

    /// Dots need round caps to be visible.
    public StrokeCap EffectiveCap => Dash == StrokeDash.Dotted ? StrokeCap.Round : Cap;

    public Stroke Copy() => this with { };
}

public sealed record Shadow
{
    public RGBAColor Color { get; set; } = RGBAColor.FromWhite(0, 0.35);
    public double Blur { get; set; } = 12;
    public double OffsetX { get; set; }
    public double OffsetY { get; set; } = 6;

    public Shadow Copy() => this with { };
}

// MARK: - Text

public enum TextAlignment { Left, Center, Right, Justified }

public sealed record TextContent : ElementContent
{
    /// Family used when a document doesn't name one (the Mac default, kept for file compatibility).
    public const string DefaultFontFamily = "Helvetica Neue";
    public const string DefaultPostScriptName = "HelveticaNeue";

    public string Text { get; set; } = "";
    public string FontFamily { get; set; } = DefaultFontFamily;
    /// Exact face to use. Falls back to FontFamily if the face is not installed.
    public string PostScriptName { get; set; } = DefaultPostScriptName;
    public double FontSize { get; set; } = 48;
    public RGBAColor Color { get; set; } = RGBAColor.Black;
    public TextAlignment Alignment { get; set; } = TextAlignment.Left;
    /// Extra space between characters, in points.
    public double LetterSpacing { get; set; }
    /// Multiple of the font's natural line height.
    public double LineHeight { get; set; } = 1.15;
    public bool Uppercase { get; set; }
    public bool Underline { get; set; }
    public bool Strikethrough { get; set; }
    /// Outline drawn over the edge of the glyphs (the older, exact-width outline; the Outline text
    /// effect draws around the letters instead).
    public Stroke? Outline { get; set; }
    /// A text effect such as Shadow, Outline or Neon (one at a time, as in Canva).
    public TextEffect? Effect { get; set; }
    /// Fills the letters with a gradient instead of <see cref="Color"/>.
    public TextGradient? Gradient { get; set; }
    /// Bends the text into an arc: −100…100, 0 is straight, positive arches up, negative curves down.
    public double Curve { get; set; }

    public TextContent() { }
    public TextContent(string text) { Text = text; }

    /// The string as it is drawn (after text transforms).
    public string DisplayText => Uppercase ? Text.ToUpperInvariant() : Text;

    /// Whether the text is bent into an arc.
    public bool IsCurved => Math.Abs(Curve) >= 0.5;

    public override ElementKind Kind => ElementKind.Text;

    public override string DefaultName
    {
        get
        {
            var firstLine = Text.Split(['\n', '\r', (char)0x2028, (char)0x2029], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            return firstLine.Length == 0 ? "Text" : (firstLine.Length > 40 ? firstLine[..40] : firstLine);
        }
    }

    public override ElementContent Copy() =>
        this with { Outline = Outline?.Copy(), Effect = Effect?.Copy(), Gradient = Gradient?.Copy() };
}

// MARK: - Shapes

public enum ShapeKind { Rectangle, Ellipse, Triangle, Polygon, Star, Line, Arrow, Heart, SpeechBubble }

public static class ShapeKindExtensions
{
    public static string DisplayName(this ShapeKind kind) => kind switch
    {
        ShapeKind.Rectangle => "Rectangle",
        ShapeKind.Ellipse => "Ellipse",
        ShapeKind.Triangle => "Triangle",
        ShapeKind.Polygon => "Polygon",
        ShapeKind.Star => "Star",
        ShapeKind.Line => "Line",
        ShapeKind.Arrow => "Arrow",
        ShapeKind.Heart => "Heart",
        ShapeKind.SpeechBubble => "Speech Bubble",
        _ => kind.ToString(),
    };

    /// Lines and arrows are stroked only.
    public static bool IsOpen(this ShapeKind kind) => kind is ShapeKind.Line or ShapeKind.Arrow;
}

public sealed record ShapeContent : ElementContent
{
    public ShapeKind ShapeKind { get; set; }
    public RGBAColor? Fill { get; set; } = RGBAColor.BrandBlue;
    public Stroke? Stroke { get; set; }
    public double CornerRadius { get; set; }
    /// Number of sides (polygon) or points (star).
    public int Sides { get; set; } = 6;
    /// Inner radius of a star, as a fraction of the outer radius.
    public double InnerRadius { get; set; } = 0.45;

    public ShapeContent() { }
    public ShapeContent(ShapeKind kind) { ShapeKind = kind; }

    public override ElementKind Kind => ElementKind.Shape;
    public override string DefaultName => ShapeKind.DisplayName();
    public override ElementContent Copy() => this with { Stroke = Stroke?.Copy() };
}

// MARK: - Images

public sealed record ImageContent : ElementContent
{
    /// Encoded image (PNG/JPEG…) in Design.Assets.
    public Guid AssetId { get; set; }
    /// Optional 8-bit greyscale cut-out mask (white = keep) at the image's pixel size.
    public Guid? MaskAssetId { get; set; }
    public SizeD PixelSize { get; set; }
    /// Visible part of the image in unit coordinates (0…1), origin top-left.
    public RectD Crop { get; set; } = RectD.Unit;
    public double CornerRadius { get; set; }

    public ImageContent() { }
    public ImageContent(Guid assetId, SizeD pixelSize, Guid? maskAssetId = null)
    {
        AssetId = assetId; PixelSize = pixelSize; MaskAssetId = maskAssetId;
    }

    public bool IsCropped => Crop != RectD.Unit;

    public override ElementKind Kind => ElementKind.Image;
    public override string DefaultName => "Image";
    public override ElementContent Copy() => this with { };
}

// MARK: - Vectors

public enum FillRule { NonZero, EvenOdd }

public sealed record VectorPath
{
    public PathData Data { get; set; } = PathData.Empty;
    public RGBAColor? Fill { get; set; } = RGBAColor.Black;
    public FillRule FillRule { get; set; } = FillRule.NonZero;
    public Stroke? Stroke { get; set; }
    public double Opacity { get; set; } = 1;

    public VectorPath() { }
    public VectorPath(PathData data, RGBAColor? fill = null, Stroke? stroke = null)
    {
        Data = data; Fill = fill; Stroke = stroke;
    }

    /// PathData is immutable, so it is shared rather than copied.
    public VectorPath Copy() => this with { Stroke = Stroke?.Copy() };
}

/// Where a vector graphic came from, so it can be refreshed when the source file changes.
public sealed record LinkedSource
{
    /// Absolute path of the source file. Documents made on a Mac hold Mac paths; LogoLibrary
    /// re-resolves those by file name inside the Windows logo folder.
    public string Path { get; set; } = "";

    /// When the file was last saved, kept to whole milliseconds (in UTC). Documents store it as
    /// seconds since 2001 in a double, like the Mac; at full 100 ns precision that doesn't always
    /// survive saving, and a file only counts as changed when it is a second newer anyway.
    public DateTimeOffset? Modified
    {
        get => _modified;
        set => _modified = value is { } v ? new DateTimeOffset((v.UtcTicks + TimeSpan.TicksPerMillisecond / 2) / TimeSpan.TicksPerMillisecond * TimeSpan.TicksPerMillisecond, TimeSpan.Zero) : null;
    }
    DateTimeOffset? _modified;

    public LinkedSource() { }
    public LinkedSource(string path, DateTimeOffset? modified) { Path = path; Modified = modified; }

    /// File name with extension, working for both Windows and Mac (forward slash) paths.
    public string FileName
    {
        get
        {
            int i = Path.LastIndexOfAny(['/', '\\']);
            return i >= 0 ? Path[(i + 1)..] : Path;
        }
    }

    public LinkedSource Copy() => this with { };
}

/// Editable vector artwork (typically an imported SVG or a brand logo).
public sealed record VectorContent : ElementContent
{
    public ValueList<VectorPath> Paths { get; set; } = [];
    /// The artwork's own coordinate box, mapped onto the element frame.
    public RectD ViewBox { get; set; }
    public LinkedSource? Source { get; set; }

    public VectorContent() { }
    public VectorContent(IEnumerable<VectorPath> paths, RectD viewBox, LinkedSource? source = null)
    {
        Paths = new ValueList<VectorPath>(paths);
        ViewBox = viewBox;
        Source = source;
    }

    /// Distinct colours used by fills and strokes, in first-use order.
    public List<RGBAColor> Colors
    {
        get
        {
            var seen = new HashSet<uint>();
            var result = new List<RGBAColor>();
            foreach (var path in Paths)
            {
                foreach (var c in new[] { path.Fill, path.Stroke?.Color })
                {
                    if (c is { } color && seen.Add(color.SwatchKey)) result.Add(color);
                }
            }
            return result;
        }
    }

    /// Replaces every fill/stroke matching <paramref name="old"/> (by 8-bit value) with <paramref name="replacement"/>.
    public void ReplaceColor(RGBAColor old, RGBAColor replacement)
    {
        var key = old.SwatchKey;
        foreach (var path in Paths)
        {
            if (path.Fill?.SwatchKey == key) path.Fill = replacement;
            if (path.Stroke is { } stroke && stroke.Color.SwatchKey == key) stroke.Color = replacement;
        }
    }

    public bool HasStrokes => Paths.Any(p => p.Stroke is not null);

    public override ElementKind Kind => ElementKind.Vector;
    public override string DefaultName => Source is { } s ? LogoLibrary.DisplayName(s.FileName) : "Vector";
    public override ElementContent Copy() =>
        this with { Paths = new ValueList<VectorPath>(Paths.Select(p => p.Copy())), Source = Source?.Copy() };
}

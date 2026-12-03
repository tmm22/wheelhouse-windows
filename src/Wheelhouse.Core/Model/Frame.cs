namespace Wheelhouse.Core;

// Frames: shapes that hold a photo (the Mac's Frame.swift). Like the rest of the model these are
// mutable records; the constructors and the file reader clamp every setting to its range, as the
// Mac's initialisers and decoders do.

/// A frame: a shape that a photo fills. The photo keeps filling the frame when the frame is resized
/// or reshaped; double-click it to move or zoom the photo inside. Frames can also have a border, a
/// mat (the card around a print's window, or a device's bezel), a fill colour, a vignette and
/// accents such as photo corners or tape.
public sealed record FrameContent : ElementContent
{
    public FrameShape Shape { get; set; }
    /// The photo inside, if any (an empty frame shows a placeholder on the canvas only).
    public FramePhoto? Photo { get; set; }
    /// Colour behind the photo, and the whole window when the frame is empty. null = see-through.
    public RGBAColor? Fill { get; set; }
    public FrameBorder? Border { get; set; }
    public FrameMat? Mat { get; set; }
    /// Darkens the photo towards the window's edges, 0…100.
    public double Vignette { get; set; }
    public FrameAccent? Accent { get; set; }

    public FrameContent(FrameShape shape, FramePhoto? photo = null, RGBAColor? fill = null, FrameBorder? border = null,
                        FrameMat? mat = null, double vignette = 0, FrameAccent? accent = null)
    {
        Shape = shape;
        Photo = photo;
        Fill = fill;
        Border = border;
        Mat = mat;
        Vignette = Math.Clamp(vignette, 0, 100);
        Accent = accent;
    }

    public bool IsEmpty => Photo is null;

    public override ElementKind Kind => ElementKind.Frame;
    public override string DefaultName => $"{Shape.Kind.DisplayName()} Frame";

    public override ElementContent Copy() => this with
    {
        Shape = Shape.Copy(), Photo = Photo?.Copy(), Border = Border?.Copy(), Mat = Mat?.Copy(), Accent = Accent?.Copy(),
    };
}

// MARK: - Shape

/// The outlines a frame (or a mat's window) can take, in the Mac's order.
public enum FrameShapeKind
{
    // Basic
    Rectangle, Circle, Squircle, Triangle, Diamond, Polygon, Star, Parallelogram, Trapezoid, Cross,
    Heart, SpeechBubble, Teardrop, Leaf,
    // Arches and windows
    Arch, GothicArch, Keyhole, Panes,
    // Badges and labels
    Scallop, ScallopedEdges, Stamp, Flower, Gear, Cloud, Shield, Ribbon, Tag,
    WavyCircle, WavyEdges, ZigzagEdges,
    // Organic
    Blob, Splash, TornEdges,
    // Prints and screens
    Film, Phone, Tablet, Laptop, Monitor, Browser,
    // Your own
    Text, Custom,
}

/// Corner styles for rectangles.
public enum FrameCorners { Round, Cut, Notch, Scoop }

/// A setting of a frame's shape, as the inspector shows it.
public enum FrameControl { Corners, Roundness, Count, Rows, Depth, Angle, Shuffle }

public static class FrameShapeKindExtensions
{
    /// Every shape, in the Mac's order.
    public static readonly IReadOnlyList<FrameShapeKind> AllCases = Enum.GetValues<FrameShapeKind>();

    public static string DisplayName(this FrameShapeKind kind) => kind switch
    {
        FrameShapeKind.Rectangle => "Rectangle",
        FrameShapeKind.Circle => "Circle",
        FrameShapeKind.Squircle => "Squircle",
        FrameShapeKind.Triangle => "Triangle",
        FrameShapeKind.Diamond => "Diamond",
        FrameShapeKind.Polygon => "Polygon",
        FrameShapeKind.Star => "Star",
        FrameShapeKind.Parallelogram => "Slanted",
        FrameShapeKind.Trapezoid => "Trapezoid",
        FrameShapeKind.Cross => "Cross",
        FrameShapeKind.Heart => "Heart",
        FrameShapeKind.SpeechBubble => "Speech Bubble",
        FrameShapeKind.Teardrop => "Teardrop",
        FrameShapeKind.Leaf => "Leaf",
        FrameShapeKind.Arch => "Arch",
        FrameShapeKind.GothicArch => "Pointed Arch",
        FrameShapeKind.Keyhole => "Keyhole",
        FrameShapeKind.Panes => "Panes",
        FrameShapeKind.Scallop => "Scalloped Circle",
        FrameShapeKind.ScallopedEdges => "Scalloped Edges",
        FrameShapeKind.Stamp => "Stamp",
        FrameShapeKind.Flower => "Flower",
        FrameShapeKind.Gear => "Gear",
        FrameShapeKind.Cloud => "Cloud",
        FrameShapeKind.Shield => "Shield",
        FrameShapeKind.Ribbon => "Ribbon",
        FrameShapeKind.Tag => "Tag",
        FrameShapeKind.WavyCircle => "Wavy Circle",
        FrameShapeKind.WavyEdges => "Wavy Edges",
        FrameShapeKind.ZigzagEdges => "Pinked Edges",
        FrameShapeKind.Blob => "Blob",
        FrameShapeKind.Splash => "Splash",
        FrameShapeKind.TornEdges => "Torn Paper",
        FrameShapeKind.Film => "Film",
        FrameShapeKind.Phone => "Phone",
        FrameShapeKind.Tablet => "Tablet",
        FrameShapeKind.Laptop => "Laptop",
        FrameShapeKind.Monitor => "Monitor",
        FrameShapeKind.Browser => "Browser",
        FrameShapeKind.Text => "Letters",
        FrameShapeKind.Custom => "Custom Shape",
        _ => kind.ToString(),
    };

    /// The settings this shape uses, in the order the inspector shows them.
    public static IReadOnlyList<FrameControl> Controls(this FrameShapeKind kind) => kind switch
    {
        FrameShapeKind.Rectangle => [FrameControl.Corners, FrameControl.Roundness],
        FrameShapeKind.Triangle or FrameShapeKind.Diamond or FrameShapeKind.Shield or FrameShapeKind.SpeechBubble
            or FrameShapeKind.Teardrop or FrameShapeKind.Leaf or FrameShapeKind.Arch => [FrameControl.Roundness],
        FrameShapeKind.Circle or FrameShapeKind.Heart or FrameShapeKind.Keyhole or FrameShapeKind.Text or FrameShapeKind.Custom => [],
        FrameShapeKind.Squircle => [FrameControl.Depth],
        FrameShapeKind.Polygon => [FrameControl.Count, FrameControl.Roundness, FrameControl.Angle],
        FrameShapeKind.Parallelogram or FrameShapeKind.Trapezoid or FrameShapeKind.Cross or FrameShapeKind.Ribbon
            or FrameShapeKind.Tag => [FrameControl.Depth, FrameControl.Roundness],
        FrameShapeKind.GothicArch => [FrameControl.Depth],
        FrameShapeKind.Panes => [FrameControl.Count, FrameControl.Rows, FrameControl.Depth, FrameControl.Roundness],
        FrameShapeKind.Star => [FrameControl.Count, FrameControl.Depth, FrameControl.Roundness, FrameControl.Angle],
        FrameShapeKind.Scallop or FrameShapeKind.Flower or FrameShapeKind.WavyCircle => [FrameControl.Count, FrameControl.Depth, FrameControl.Angle],
        FrameShapeKind.Cloud => [FrameControl.Count, FrameControl.Depth],
        FrameShapeKind.Gear => [FrameControl.Count, FrameControl.Depth, FrameControl.Roundness, FrameControl.Angle],
        FrameShapeKind.ScallopedEdges or FrameShapeKind.WavyEdges or FrameShapeKind.ZigzagEdges => [FrameControl.Count, FrameControl.Depth],
        FrameShapeKind.Stamp => [FrameControl.Count, FrameControl.Depth],
        FrameShapeKind.Blob or FrameShapeKind.Splash or FrameShapeKind.TornEdges => [FrameControl.Count, FrameControl.Depth, FrameControl.Shuffle],
        FrameShapeKind.Film => [FrameControl.Count],
        FrameShapeKind.Phone or FrameShapeKind.Tablet or FrameShapeKind.Laptop or FrameShapeKind.Monitor
            or FrameShapeKind.Browser => [FrameControl.Roundness],
        _ => [],
    };

    /// What Count means for this shape.
    public static string CountName(this FrameShapeKind kind) => kind switch
    {
        FrameShapeKind.Polygon => "Sides",
        FrameShapeKind.Star => "Points",
        FrameShapeKind.Flower => "Petals",
        FrameShapeKind.Scallop or FrameShapeKind.ScallopedEdges or FrameShapeKind.Cloud => "Bumps",
        FrameShapeKind.WavyCircle or FrameShapeKind.WavyEdges => "Waves",
        FrameShapeKind.ZigzagEdges or FrameShapeKind.Gear => "Teeth",
        FrameShapeKind.Blob => "Lobes",
        FrameShapeKind.Splash => "Splashes",
        FrameShapeKind.TornEdges => "Tears",
        FrameShapeKind.Stamp => "Perforations",
        FrameShapeKind.Film => "Holes",
        FrameShapeKind.Panes => "Columns",
        _ => "Count",
    };

    public static (int Min, int Max) CountRange(this FrameShapeKind kind) => kind switch
    {
        FrameShapeKind.Polygon => (3, 16),
        FrameShapeKind.Star => (3, 60),
        FrameShapeKind.Flower => (3, 16),
        FrameShapeKind.Scallop => (6, 48),
        FrameShapeKind.ScallopedEdges => (3, 40),
        FrameShapeKind.Cloud => (5, 16),
        FrameShapeKind.WavyCircle => (3, 40),
        FrameShapeKind.Gear => (6, 40),
        FrameShapeKind.Blob => (3, 9),
        FrameShapeKind.Splash => (5, 24),
        FrameShapeKind.WavyEdges or FrameShapeKind.ZigzagEdges => (2, 40),
        FrameShapeKind.TornEdges => (4, 60),
        FrameShapeKind.Stamp => (4, 40),
        FrameShapeKind.Film => (3, 24),
        FrameShapeKind.Panes => (1, 8),
        _ => (1, 1),
    };

    /// What Depth means for this shape.
    public static string DepthName(this FrameShapeKind kind) => kind switch
    {
        FrameShapeKind.Squircle => "Squareness",
        FrameShapeKind.Parallelogram => "Slant",
        FrameShapeKind.Trapezoid => "Taper",
        FrameShapeKind.Cross => "Arm width",
        FrameShapeKind.Star => "Spikiness",
        FrameShapeKind.GothicArch => "Point",
        FrameShapeKind.Panes => "Bar width",
        FrameShapeKind.Ribbon => "Notch",
        FrameShapeKind.Tag => "Hole size",
        FrameShapeKind.Blob => "Wobble",
        FrameShapeKind.Splash => "Spikiness",
        FrameShapeKind.TornEdges => "Roughness",
        FrameShapeKind.Stamp => "Hole size",
        _ => "Depth",
    };

    /// Shapes that picture a thing (a print or a screen) and come with their own window.
    public static bool IsDevice(this FrameShapeKind kind) =>
        kind is FrameShapeKind.Film or FrameShapeKind.Phone or FrameShapeKind.Tablet or FrameShapeKind.Laptop
            or FrameShapeKind.Monitor or FrameShapeKind.Browser;

    /// Shapes drawn from random variations (Shuffle picks another).
    public static bool IsSeeded(this FrameShapeKind kind) => kind.Controls().Contains(FrameControl.Shuffle);

    /// The shapes in groups, as shape menus list them (Custom Shape is only made by Turn into Frame).
    public static readonly IReadOnlyList<(string Name, IReadOnlyList<FrameShapeKind> Kinds)> Groups =
    [
        ("Basic", [FrameShapeKind.Rectangle, FrameShapeKind.Circle, FrameShapeKind.Squircle, FrameShapeKind.Triangle,
                   FrameShapeKind.Diamond, FrameShapeKind.Polygon, FrameShapeKind.Star, FrameShapeKind.Parallelogram,
                   FrameShapeKind.Trapezoid, FrameShapeKind.Cross, FrameShapeKind.Heart, FrameShapeKind.SpeechBubble,
                   FrameShapeKind.Teardrop, FrameShapeKind.Leaf]),
        ("Arches & windows", [FrameShapeKind.Arch, FrameShapeKind.GothicArch, FrameShapeKind.Keyhole, FrameShapeKind.Panes]),
        ("Badges & edges", [FrameShapeKind.Scallop, FrameShapeKind.ScallopedEdges, FrameShapeKind.Stamp, FrameShapeKind.Flower,
                            FrameShapeKind.Gear, FrameShapeKind.Cloud, FrameShapeKind.Shield, FrameShapeKind.Ribbon,
                            FrameShapeKind.Tag, FrameShapeKind.WavyCircle, FrameShapeKind.WavyEdges, FrameShapeKind.ZigzagEdges]),
        ("Organic", [FrameShapeKind.Blob, FrameShapeKind.Splash, FrameShapeKind.TornEdges]),
        ("Screens & film", [FrameShapeKind.Phone, FrameShapeKind.Tablet, FrameShapeKind.Laptop, FrameShapeKind.Monitor,
                            FrameShapeKind.Browser, FrameShapeKind.Film]),
        ("Letters", [FrameShapeKind.Text]),
    ];

    /// Shapes a mat's window can take.
    public static bool CanBeWindow(this FrameShapeKind kind) =>
        !kind.IsDevice() && kind != FrameShapeKind.Text && kind != FrameShapeKind.Custom;

    /// Proportions (width ÷ height) a new frame of this shape starts with.
    public static double NaturalAspect(this FrameShapeKind kind) => kind switch
    {
        FrameShapeKind.Phone => 0.49,
        FrameShapeKind.Tablet => 0.75,
        FrameShapeKind.Laptop => 1.55,
        FrameShapeKind.Monitor => 1.3,
        FrameShapeKind.Browser => 1.4,
        FrameShapeKind.Film => 1.35,
        FrameShapeKind.SpeechBubble => 1.25,
        FrameShapeKind.Stamp => 0.82,
        FrameShapeKind.Shield => 0.84,
        FrameShapeKind.Arch or FrameShapeKind.GothicArch => 0.72,
        FrameShapeKind.Keyhole => 0.62,
        FrameShapeKind.Parallelogram or FrameShapeKind.Trapezoid => 1.3,
        FrameShapeKind.Ribbon => 2.4,
        FrameShapeKind.Tag => 1.7,
        _ => 1,
    };

    /// The name in .wheelhouse files ("speechBubble", "gothicArch"…).
    public static string Raw(this FrameShapeKind kind) => FrameRaw.Of(kind);

    public static FrameShapeKind? FromRaw(string raw) => FrameRaw.Parse<FrameShapeKind>(raw);

    public static string DisplayName(this FrameCorners corners) => corners switch
    {
        FrameCorners.Round => "Round",
        FrameCorners.Cut => "Cut",
        FrameCorners.Notch => "Notched",
        FrameCorners.Scoop => "Scooped",
        _ => corners.ToString(),
    };

    public static (double Min, double Max) Range(this FrameControl control) => control switch
    {
        FrameControl.Angle => (-180, 180),
        FrameControl.Rows => (1, 8),
        _ => (0, 100),
    };
}

/// The names enums have in .wheelhouse files: the Swift case names ("photoCorners", "center").
static class FrameRaw
{
    public static string Of<T>(T value) where T : struct, Enum
    {
        var name = value.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    public static T? Parse<T>(string raw) where T : struct, Enum
    {
        foreach (var value in Enum.GetValues<T>())
        {
            if (Of(value) == raw) return value;
        }
        return null;
    }
}

/// The outline of a frame (or of a mat's window). Every shape is drawn by code from a few settings,
/// so each can be adjusted; the settings a kind uses are listed by <see cref="FrameShapeKindExtensions.Controls"/>.
public sealed record FrameShape
{
    public FrameShapeKind Kind { get; set; }
    /// Corner rounding (or the size of cut, notched and scooped corners), 0…100.
    public double Roundness { get; set; }
    /// Sides, points, petals, waves… (see <see cref="FrameShapeKindExtensions.CountName"/>).
    public int Count { get; set; }
    /// Rows of panes.
    public int Rows { get; set; }
    /// How pronounced the shape's feature is, 0…100 (see <see cref="FrameShapeKindExtensions.DepthName"/>).
    public double Depth { get; set; }
    /// Turns the shape inside its box, −180…180 degrees.
    public double Angle { get; set; }
    /// Picks one of many random variations (blobs, splashes, torn edges).
    public long Seed { get; set; }
    public FrameCorners Corners { get; set; }
    /// Letters frames: the text and its font.
    public string? Text { get; set; }
    public string? FontFamily { get; set; }
    public string? PostScriptName { get; set; }
    /// Custom shapes: the outline, in a 0…1 box (it is stretched to the frame).
    public PathData? Path { get; set; }
    public FillRule FillRule { get; set; }

    public const string DefaultText = "WHEEL";
    public const string DefaultTextFamily = "Helvetica Neue";
    public const string DefaultTextFace = "HelveticaNeue-CondensedBlack";

    public FrameShape(FrameShapeKind kind, double? roundness = null, int? count = null, int? rows = null, double? depth = null,
                      double angle = 0, long seed = 1, FrameCorners corners = FrameCorners.Round, string? text = null,
                      string? fontFamily = null, string? postScriptName = null, PathData? path = null,
                      FillRule fillRule = FillRule.NonZero)
    {
        var d = Defaults(kind);
        var range = kind.CountRange();
        Kind = kind;
        Roundness = Math.Clamp(roundness ?? d.Roundness, 0, 100);
        Count = Math.Clamp(count ?? d.Count, range.Min, range.Max);
        Rows = Math.Clamp(rows ?? d.Rows, 1, 8);
        Depth = Math.Clamp(depth ?? d.Depth, 0, 100);
        Angle = Math.Clamp(angle, -180, 180);
        Seed = seed;
        Corners = corners;
        Text = text;
        FontFamily = fontFamily;
        PostScriptName = postScriptName;
        Path = path;
        FillRule = fillRule;
    }

    /// Starting settings for each shape.
    public static (double Roundness, int Count, int Rows, double Depth) Defaults(FrameShapeKind kind) => kind switch
    {
        FrameShapeKind.Rectangle => (0, 4, 1, 50),
        FrameShapeKind.Squircle => (0, 4, 1, 45),
        FrameShapeKind.Triangle or FrameShapeKind.Diamond => (8, 3, 1, 50),
        FrameShapeKind.Polygon => (8, 6, 1, 50),
        FrameShapeKind.Star => (10, 5, 1, 55),
        FrameShapeKind.Parallelogram => (0, 4, 1, 40),
        FrameShapeKind.Trapezoid => (0, 4, 1, 40),
        FrameShapeKind.Cross => (10, 4, 1, 40),
        FrameShapeKind.SpeechBubble => (40, 1, 1, 50),
        FrameShapeKind.Teardrop or FrameShapeKind.Leaf => (100, 1, 1, 50),
        FrameShapeKind.Arch => (0, 1, 1, 50),
        FrameShapeKind.GothicArch => (0, 1, 1, 50),
        FrameShapeKind.Panes => (10, 2, 2, 30),
        FrameShapeKind.Scallop => (0, 18, 1, 45),
        FrameShapeKind.ScallopedEdges => (0, 9, 1, 60),
        FrameShapeKind.Stamp => (0, 10, 1, 45),
        FrameShapeKind.Flower => (0, 6, 1, 60),
        FrameShapeKind.Gear => (20, 12, 1, 30),
        FrameShapeKind.Cloud => (0, 9, 1, 50),
        FrameShapeKind.Shield => (10, 1, 1, 50),
        FrameShapeKind.Ribbon => (0, 1, 1, 50),
        FrameShapeKind.Tag => (10, 1, 1, 40),
        FrameShapeKind.WavyCircle => (0, 12, 1, 40),
        FrameShapeKind.WavyEdges => (0, 8, 1, 40),
        FrameShapeKind.ZigzagEdges => (0, 16, 1, 30),
        FrameShapeKind.Blob => (0, 5, 1, 45),
        FrameShapeKind.Splash => (0, 12, 1, 55),
        FrameShapeKind.TornEdges => (0, 24, 1, 45),
        FrameShapeKind.Film => (0, 8, 1, 50),
        FrameShapeKind.Phone => (60, 1, 1, 50),
        FrameShapeKind.Tablet => (40, 1, 1, 50),
        FrameShapeKind.Laptop or FrameShapeKind.Monitor => (40, 1, 1, 50),
        FrameShapeKind.Browser => (30, 1, 1, 50),
        _ => (0, 1, 1, 50), // circle, heart, keyhole, letters, custom
    };

    public double Value(FrameControl control) => control switch
    {
        FrameControl.Roundness => Roundness,
        FrameControl.Count => Count,
        FrameControl.Rows => Rows,
        FrameControl.Depth => Depth,
        FrameControl.Angle => Angle,
        FrameControl.Shuffle => Seed,
        FrameControl.Corners => (int)Corners,
        _ => 0,
    };

    public void SetValue(double value, FrameControl control)
    {
        switch (control)
        {
            case FrameControl.Roundness: Roundness = Math.Clamp(value, 0, 100); break;
            case FrameControl.Count:
                var range = Kind.CountRange();
                Count = Math.Clamp(RoundToInt(value), range.Min, range.Max);
                break;
            case FrameControl.Rows: Rows = Math.Clamp(RoundToInt(value), 1, 8); break;
            case FrameControl.Depth: Depth = Math.Clamp(value, 0, 100); break;
            case FrameControl.Angle: Angle = Math.Clamp(value, -180, 180); break;
            case FrameControl.Shuffle: Seed = (long)value; break;
            case FrameControl.Corners: Corners = (FrameCorners)Math.Clamp(RoundToInt(value), 0, Enum.GetValues<FrameCorners>().Length - 1); break;
        }
    }

    static int RoundToInt(double value) => (int)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue);

    /// The same shape with another kind's starting settings (text and outlines are kept).
    public FrameShape ChangingKind(FrameShapeKind kind)
    {
        var shape = new FrameShape(kind, seed: Seed, text: Text, fontFamily: FontFamily, postScriptName: PostScriptName,
                                   path: Path, fillRule: FillRule);
        if (kind == FrameShapeKind.Text && shape.Text is null) shape.Text = DefaultText;
        return shape;
    }

    /// PathData is immutable, so it is shared rather than copied.
    public FrameShape Copy() => this with { };
}

// MARK: - Photo

public enum FramePhotoFit
{
    /// Covers the whole window (some of the photo may be hidden).
    Fill,
    /// The whole photo shows (the fill colour shows around it).
    Fit,
}

/// A photo inside a frame. Its placement is kept as a zoom and a focus point rather than a crop, so
/// it keeps filling the frame however the frame is resized or reshaped.
public sealed record FramePhoto
{
    public const double MinZoom = 1, MaxZoom = 8;

    public Guid AssetId { get; set; }
    /// Optional cut-out mask, as for images.
    public Guid? MaskAssetId { get; set; }
    public SizeD PixelSize { get; set; }
    public FramePhotoFit Fit { get; set; }
    /// 1 = just fills (or fits) the window; up to 8.
    public double Zoom { get; set; }
    /// The point of the photo (0…1 across and down, as shown) that sits at the window's centre.
    /// The photo never leaves a gap, so the point used can differ near the photo's edges.
    public double FocusX { get; set; }
    public double FocusY { get; set; }
    /// Mirrors the photo inside the frame (the frame's shape doesn't flip).
    public bool FlipX { get; set; }
    public bool FlipY { get; set; }
    /// Clockwise quarter turns of the photo inside the frame, 0…3.
    public int QuarterTurns { get; set; }

    public FramePhoto(Guid assetId, SizeD pixelSize, Guid? maskAssetId = null, FramePhotoFit fit = FramePhotoFit.Fill,
                      double zoom = 1, double focusX = 0.5, double focusY = 0.5, bool flipX = false, bool flipY = false,
                      int quarterTurns = 0)
    {
        AssetId = assetId;
        MaskAssetId = maskAssetId;
        PixelSize = pixelSize;
        Fit = fit;
        Zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        FocusX = Math.Clamp(focusX, 0, 1);
        FocusY = Math.Clamp(focusY, 0, 1);
        FlipX = flipX;
        FlipY = flipY;
        QuarterTurns = NormalizedTurns(quarterTurns);
    }

    /// 0…3 for any number of clockwise quarter turns (negative ones count anticlockwise).
    public static int NormalizedTurns(long turns) => (int)(((turns % 4) + 4) % 4);

    /// The photo as an image (for decoding through <see cref="ImageStore"/>).
    public ImageContent ImageContent => new(AssetId, PixelSize, MaskAssetId);

    /// The photo's size as shown (width and height swap after a quarter turn).
    public SizeD ShownSize => QuarterTurns % 2 == 0 ? PixelSize : new SizeD(PixelSize.Height, PixelSize.Width);

    public FramePhoto Copy() => this with { };
}

// MARK: - Border, mat and accents

public enum FrameBorderPosition { Inside, Center, Outside }

public enum FrameBorderStyle { Solid, Dashed, Dotted, Double }

/// A line around the frame's edge.
public sealed record FrameBorder
{
    public RGBAColor Color { get; set; }
    /// Line width in design units.
    public double Width { get; set; }
    public FrameBorderPosition Position { get; set; }
    public FrameBorderStyle Style { get; set; }

    public FrameBorder(RGBAColor? color = null, double width = 8, FrameBorderPosition position = FrameBorderPosition.Inside,
                       FrameBorderStyle style = FrameBorderStyle.Solid)
    {
        Color = color ?? RGBAColor.White;
        Width = Math.Max(0, width);
        Position = position;
        Style = style;
    }

    public FrameBorder Copy() => this with { };
}

/// The card around a print's window (a passe-partout or an instant print's border), or a device's
/// bezel: the frame's shape is filled with <see cref="Color"/> and the photo shows through a window
/// inset by <see cref="Margin"/> (and <see cref="Bottom"/> more at the bottom, where a caption can go).
public sealed record FrameMat
{
    public const double MaxMargin = 40, MaxBottom = 60;

    public RGBAColor Color { get; set; }
    /// Inset on every side, as a percentage of the frame's shorter side (0…40).
    public double Margin { get; set; }
    /// Extra inset at the bottom, as a percentage of the shorter side (0…60).
    public double Bottom { get; set; }
    /// The window's shape; null means the same as the frame.
    public FrameShape? Window { get; set; }
    /// A second, inner mat showing as a thin band around the window (a double mat).
    public RGBAColor? Liner { get; set; }
    /// Text in the band at the bottom (needs <see cref="Bottom"/> above 0).
    public FrameCaption? Caption { get; set; }

    public FrameMat(RGBAColor? color = null, double margin = 6, double bottom = 0, FrameShape? window = null,
                    RGBAColor? liner = null, FrameCaption? caption = null)
    {
        Color = color ?? RGBAColor.White;
        Margin = Math.Clamp(margin, 0, MaxMargin);
        Bottom = Math.Clamp(bottom, 0, MaxBottom);
        Window = window;
        Liner = liner;
        Caption = caption;
    }

    public FrameMat Copy() => this with { Window = Window?.Copy(), Caption = Caption?.Copy() };
}

/// A handwritten-style note on an instant print's bottom band.
public sealed record FrameCaption
{
    public const string DefaultFontFamily = "Marker Felt";
    public const string DefaultPostScriptName = "MarkerFelt-Thin";
    public static readonly RGBAColor DefaultColor = RGBAColor.FromHex("#1d1d1f")!.Value;
    public const double MinSize = 10, MaxSize = 90;

    public string Text { get; set; }
    public string FontFamily { get; set; }
    public string PostScriptName { get; set; }
    public RGBAColor Color { get; set; }
    /// Text height as a percentage of the band's height (10…90).
    public double Size { get; set; }

    public FrameCaption(string text, string fontFamily = DefaultFontFamily, string postScriptName = DefaultPostScriptName,
                        RGBAColor? color = null, double size = 45)
    {
        Text = text;
        FontFamily = fontFamily;
        PostScriptName = postScriptName;
        Color = color ?? DefaultColor;
        Size = Math.Clamp(size, MinSize, MaxSize);
    }

    public FrameCaption Copy() => this with { };
}

public enum FrameAccentStyle { PhotoCorners, Tape }

/// Little extras on top of a frame: photo corners holding it, or strips of tape.
public sealed record FrameAccent
{
    public FrameAccentStyle Style { get; set; }
    public RGBAColor Color { get; set; }

    public FrameAccent(FrameAccentStyle style, RGBAColor? color = null)
    {
        Style = style;
        Color = color ?? DefaultColor(style);
    }

    public static RGBAColor DefaultColor(FrameAccentStyle style) =>
        style == FrameAccentStyle.PhotoCorners ? RGBAColor.FromHex("#1d1d1f")!.Value : new RGBAColor(0.96, 0.93, 0.82, 0.78);

    public FrameAccent Copy() => this with { };
}

public static class FrameEnumExtensions
{
    public static string DisplayName(this FramePhotoFit fit) => fit == FramePhotoFit.Fill ? "Fill" : "Fit";

    public static string DisplayName(this FrameBorderPosition position) => position switch
    {
        FrameBorderPosition.Inside => "Inside",
        FrameBorderPosition.Center => "Centre",
        FrameBorderPosition.Outside => "Outside",
        _ => position.ToString(),
    };

    public static string DisplayName(this FrameBorderStyle style) => style switch
    {
        FrameBorderStyle.Solid => "Solid",
        FrameBorderStyle.Dashed => "Dashed",
        FrameBorderStyle.Dotted => "Dotted",
        FrameBorderStyle.Double => "Double",
        _ => style.ToString(),
    };

    public static string DisplayName(this FrameAccentStyle style) => style == FrameAccentStyle.PhotoCorners ? "Photo corners" : "Tape";
}

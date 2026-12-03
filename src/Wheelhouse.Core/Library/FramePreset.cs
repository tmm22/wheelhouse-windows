namespace Wheelhouse.Core;

public enum FramePresetCategory { Basic, Prints, Arches, Badges, Edges, Organic, Screens, Letters }

/// A border in a ready-made frame: its width is a share of the frame's shorter side.
public sealed record FramePresetBorder(RGBAColor Color, double Share, FrameBorderPosition Position, FrameBorderStyle Style);

/// A ready-made frame in the Frames panel: a shape with its starting border, mat, accent and so on.
/// Every setting can be changed afterwards in the inspector (the Mac's FramePreset).
public sealed class FramePreset
{
    public string Id { get; }
    public string Name { get; }
    public FramePresetCategory Category { get; }
    /// Extra words the search matches.
    public IReadOnlyList<string> Keywords { get; }
    readonly FrameShape _shape;
    /// Width ÷ height a new frame starts with.
    public double Aspect { get; }
    readonly RGBAColor? _fill;
    readonly FramePresetBorder? _border;
    readonly FrameMat? _mat;
    readonly double _vignette;
    readonly FrameAccent? _accent;

    FramePreset(string id, string name, FramePresetCategory category, FrameShape shape, double? aspect = null,
                IReadOnlyList<string>? keywords = null, RGBAColor? fill = null, FramePresetBorder? border = null,
                FrameMat? mat = null, double vignette = 0, FrameAccent? accent = null)
    {
        Id = id;
        Name = name;
        Category = category;
        _shape = shape;
        Aspect = aspect ?? shape.Kind.NaturalAspect();
        Keywords = keywords ?? [];
        _fill = fill;
        _border = border;
        _mat = mat;
        _vignette = vignette;
        _accent = accent;
    }

    /// The shape new frames start with.
    public FrameShapeKind Kind => _shape.Kind;

    /// The frame's settings for a frame of <paramref name="size"/> (border widths follow the size).
    public FrameContent Content(SizeD size)
    {
        double side = Math.Min(size.Width, size.Height);
        return new FrameContent(_shape.Copy(), fill: _fill,
                                border: _border is { } b
                                    ? new FrameBorder(b.Color, Math.Max(1, Math.Round(b.Share * side, MidpointRounding.AwayFromZero)), b.Position, b.Style)
                                    : null,
                                mat: _mat?.Copy(), vignette: _vignette, accent: _accent?.Copy());
    }

    /// A size for a new frame whose longer side is <paramref name="side"/>.
    public SizeD Size(double longerSide) => Aspect >= 1
        ? new SizeD(longerSide, Math.Round(longerSide / Aspect, MidpointRounding.AwayFromZero))
        : new SizeD(Math.Round(longerSide * Aspect, MidpointRounding.AwayFromZero), longerSide);

    /// Whether the preset's name, category, shape or keywords contain <paramref name="query"/>.
    public bool Matches(string query)
    {
        var q = query.Trim().ToLowerInvariant();
        if (q.Length == 0) return true;
        IEnumerable<string> words = [Name, Category.DisplayName(), _shape.Kind.DisplayName(), .. Keywords];
        return words.Any(w => w.ToLowerInvariant().Contains(q, StringComparison.Ordinal));
    }

    public static FramePreset? Preset(string id) => All.FirstOrDefault(p => p.Id == id);

    public override string ToString() => Name;

    static readonly RGBAColor white = RGBAColor.White;
    static readonly RGBAColor ink = Hex("#1d1d1f");
    static readonly RGBAColor cream = Hex("#f6f1e6");
    static readonly RGBAColor gold = Hex("#c9a227");
    static readonly RGBAColor walnut = Hex("#6b4423");
    static readonly RGBAColor slate = Hex("#2c3e50");
    static readonly RGBAColor device = Hex("#1c1c1e");
    static readonly RGBAColor silver = Hex("#d4d6da");

    static RGBAColor Hex(string hex) => RGBAColor.FromHex(hex)!.Value;

    static FrameShape S(FrameShapeKind kind, double? roundness = null, int? count = null, int? rows = null, double? depth = null,
                        double angle = 0, long seed = 1, FrameCorners corners = FrameCorners.Round, string? text = null) =>
        new(kind, roundness, count, rows, depth, angle, seed, corners,
            text ?? (kind == FrameShapeKind.Text ? FrameShape.DefaultText : null));

    /// Every ready-made frame, in the order the panel shows them.
    public static readonly IReadOnlyList<FramePreset> All =
    [
        // Basic shapes
        new("square", "Square", FramePresetCategory.Basic, S(FrameShapeKind.Rectangle), keywords: ["rectangle", "plain"]),
        new("landscape", "Landscape", FramePresetCategory.Basic, S(FrameShapeKind.Rectangle), aspect: 1.5, keywords: ["rectangle", "wide"]),
        new("portrait", "Portrait", FramePresetCategory.Basic, S(FrameShapeKind.Rectangle), aspect: 0.8, keywords: ["rectangle", "tall"]),
        new("rounded", "Rounded", FramePresetCategory.Basic, S(FrameShapeKind.Rectangle, roundness: 22), keywords: ["rounded square", "soft"]),
        new("circle", "Circle", FramePresetCategory.Basic, S(FrameShapeKind.Circle), keywords: ["round", "profile", "avatar"]),
        new("oval", "Oval", FramePresetCategory.Basic, S(FrameShapeKind.Circle), aspect: 0.78, keywords: ["ellipse", "cameo"]),
        new("squircle", "Squircle", FramePresetCategory.Basic, S(FrameShapeKind.Squircle), keywords: ["app icon", "superellipse"]),
        new("triangle", "Triangle", FramePresetCategory.Basic, S(FrameShapeKind.Triangle)),
        new("diamond", "Diamond", FramePresetCategory.Basic, S(FrameShapeKind.Diamond), keywords: ["rhombus"]),
        new("pentagon", "Pentagon", FramePresetCategory.Basic, S(FrameShapeKind.Polygon, count: 5)),
        new("hexagon", "Hexagon", FramePresetCategory.Basic, S(FrameShapeKind.Polygon, count: 6, angle: 30), keywords: ["honeycomb"]),
        new("octagon", "Octagon", FramePresetCategory.Basic, S(FrameShapeKind.Polygon, count: 8, angle: 22.5)),
        new("star", "Star", FramePresetCategory.Basic, S(FrameShapeKind.Star)),
        new("starburst", "Starburst", FramePresetCategory.Badges, S(FrameShapeKind.Star, roundness: 0, count: 20, depth: 22), keywords: ["burst", "sale", "sticker"]),
        new("heart", "Heart", FramePresetCategory.Basic, S(FrameShapeKind.Heart), keywords: ["love"]),
        new("speech", "Speech Bubble", FramePresetCategory.Basic, S(FrameShapeKind.SpeechBubble), keywords: ["quote", "chat"]),
        new("teardrop", "Teardrop", FramePresetCategory.Basic, S(FrameShapeKind.Teardrop), keywords: ["drop"]),
        new("leaf", "Leaf", FramePresetCategory.Basic, S(FrameShapeKind.Leaf), keywords: ["lens", "eye"]),
        new("slanted", "Slanted", FramePresetCategory.Basic, S(FrameShapeKind.Parallelogram), keywords: ["parallelogram", "italic", "dynamic"]),
        new("trapezoid", "Trapezoid", FramePresetCategory.Basic, S(FrameShapeKind.Trapezoid)),
        new("cross", "Cross", FramePresetCategory.Basic, S(FrameShapeKind.Cross), keywords: ["plus"]),
        new("cut-corners", "Cut Corners", FramePresetCategory.Basic, S(FrameShapeKind.Rectangle, roundness: 18, corners: FrameCorners.Cut), keywords: ["chamfer", "octagon", "label"]),
        new("ticket", "Ticket", FramePresetCategory.Basic, S(FrameShapeKind.Rectangle, roundness: 16, corners: FrameCorners.Scoop), aspect: 1.6, keywords: ["scooped", "coupon", "event"]),
        new("notched", "Notched", FramePresetCategory.Basic, S(FrameShapeKind.Rectangle, roundness: 14, corners: FrameCorners.Notch), keywords: ["corners"]),
        new("bordered-circle", "Ringed Circle", FramePresetCategory.Basic, S(FrameShapeKind.Circle), keywords: ["border", "outline", "profile"], border: new(white, 0.04, FrameBorderPosition.Inside, FrameBorderStyle.Solid)),
        new("soft-focus", "Soft Edges", FramePresetCategory.Basic, S(FrameShapeKind.Rectangle, roundness: 8), keywords: ["vignette", "dark edges", "moody"], vignette: 65),

        // Prints & mats
        new("instant", "Instant Print", FramePresetCategory.Prints, S(FrameShapeKind.Rectangle), aspect: 0.84, keywords: ["instant camera", "snapshot", "print", "white border"], mat: new FrameMat(white, margin: 6, bottom: 20)),
        new("instant-caption", "Captioned Print", FramePresetCategory.Prints, S(FrameShapeKind.Rectangle), aspect: 0.84, keywords: ["caption", "handwriting", "note", "instant"], mat: new FrameMat(white, margin: 6, bottom: 20, caption: new FrameCaption("Best day ever"))),
        new("square-print", "Square Print", FramePresetCategory.Prints, S(FrameShapeKind.Rectangle), keywords: ["white border", "print"], mat: new FrameMat(white, margin: 7)),
        new("taped", "Taped Print", FramePresetCategory.Prints, S(FrameShapeKind.Rectangle), aspect: 0.86, keywords: ["tape", "scrapbook", "washi"], mat: new FrameMat(white, margin: 5, bottom: 8), accent: new FrameAccent(FrameAccentStyle.Tape)),
        new("corners", "Photo Corners", FramePresetCategory.Prints, S(FrameShapeKind.Rectangle), aspect: 1.3, keywords: ["album", "mount", "scrapbook"], mat: new FrameMat(cream, margin: 4), accent: new FrameAccent(FrameAccentStyle.PhotoCorners)),
        new("gallery-mat", "Gallery Mat", FramePresetCategory.Prints, S(FrameShapeKind.Rectangle), aspect: 0.8, keywords: ["passe-partout", "museum", "art", "matted"], border: new(ink, 0.025, FrameBorderPosition.Inside, FrameBorderStyle.Solid), mat: new FrameMat(white, margin: 15)),
        new("double-mat", "Double Mat", FramePresetCategory.Prints, S(FrameShapeKind.Rectangle), aspect: 0.8, keywords: ["liner", "two tone", "matted"], border: new(ink, 0.025, FrameBorderPosition.Inside, FrameBorderStyle.Solid), mat: new FrameMat(cream, margin: 14, liner: slate)),
        new("oval-mat", "Oval Mat", FramePresetCategory.Prints, S(FrameShapeKind.Rectangle), aspect: 0.8, keywords: ["cameo", "vintage", "portrait"], border: new(gold, 0.03, FrameBorderPosition.Inside, FrameBorderStyle.Double), mat: new FrameMat(cream, margin: 11, window: S(FrameShapeKind.Circle))),
        new("arched-mat", "Arched Mat", FramePresetCategory.Prints, S(FrameShapeKind.Rectangle), aspect: 0.8, keywords: ["arch", "window"], mat: new FrameMat(Hex("#e9dfd3"), margin: 12, window: S(FrameShapeKind.Arch))),
        new("wood", "Wooden Frame", FramePresetCategory.Prints, S(FrameShapeKind.Rectangle), aspect: 1.25, keywords: ["wood", "brown", "classic"], mat: new FrameMat(walnut, margin: 7, liner: cream)),
        new("gilded", "Gilded Frame", FramePresetCategory.Prints, S(FrameShapeKind.Rectangle), aspect: 0.8, keywords: ["gold", "ornate", "fancy"], border: new(Hex("#8a6d12"), 0.02, FrameBorderPosition.Inside, FrameBorderStyle.Double), mat: new FrameMat(gold, margin: 8, liner: cream)),
        new("black-frame", "Black Frame", FramePresetCategory.Prints, S(FrameShapeKind.Rectangle), aspect: 1.25, keywords: ["modern", "dark"], mat: new FrameMat(ink, margin: 5, liner: white)),
        new("stamp", "Postage Stamp", FramePresetCategory.Prints, S(FrameShapeKind.Stamp), keywords: ["stamp", "perforated", "post"], mat: new FrameMat(white, margin: 10, window: S(FrameShapeKind.Rectangle))),
        new("torn-print", "Torn Print", FramePresetCategory.Prints, S(FrameShapeKind.TornEdges, count: 30, depth: 35, seed: 3), keywords: ["torn", "paper", "ripped", "scrapbook"], mat: new FrameMat(white, margin: 7, window: S(FrameShapeKind.Rectangle))),

        // Arches & windows
        new("arch", "Arch", FramePresetCategory.Arches, S(FrameShapeKind.Arch), keywords: ["doorway", "rounded top"]),
        new("arch-border", "Outlined Arch", FramePresetCategory.Arches, S(FrameShapeKind.Arch), keywords: ["border", "line"], border: new(ink, 0.02, FrameBorderPosition.Outside, FrameBorderStyle.Solid)),
        new("pointed-arch", "Pointed Arch", FramePresetCategory.Arches, S(FrameShapeKind.GothicArch), keywords: ["gothic", "church", "window"]),
        new("keyhole", "Keyhole", FramePresetCategory.Arches, S(FrameShapeKind.Keyhole), keywords: ["lock", "door"]),
        new("two-panes", "Two Panes", FramePresetCategory.Arches, S(FrameShapeKind.Panes, count: 2, rows: 1, depth: 25), aspect: 1.4, keywords: ["window", "split", "diptych"]),
        new("four-panes", "Window Panes", FramePresetCategory.Arches, S(FrameShapeKind.Panes, count: 2, rows: 2), keywords: ["window", "grid"]),
        new("six-panes", "Six Panes", FramePresetCategory.Arches, S(FrameShapeKind.Panes, count: 3, rows: 2, depth: 20), aspect: 1.4, keywords: ["window", "grid", "collage"]),
        new("window-frame", "Window Frame", FramePresetCategory.Arches, S(FrameShapeKind.Panes, count: 2, rows: 2, depth: 25), aspect: 0.8, keywords: ["window", "sash", "white"], mat: new FrameMat(white, margin: 6)),

        // Badges & labels
        new("scallop", "Scalloped Circle", FramePresetCategory.Badges, S(FrameShapeKind.Scallop), keywords: ["badge", "rosette"]),
        new("seal", "Seal", FramePresetCategory.Badges, S(FrameShapeKind.Scallop, count: 28, depth: 25), keywords: ["award", "badge", "certificate"], mat: new FrameMat(gold, margin: 9, window: S(FrameShapeKind.Circle))),
        new("flower", "Flower", FramePresetCategory.Badges, S(FrameShapeKind.Flower), keywords: ["petals", "daisy"]),
        new("gear", "Gear", FramePresetCategory.Badges, S(FrameShapeKind.Gear), keywords: ["cog", "mechanical", "workshop"]),
        new("cloud", "Cloud", FramePresetCategory.Badges, S(FrameShapeKind.Cloud), aspect: 1.3, keywords: ["dream", "sky"]),
        new("shield", "Shield", FramePresetCategory.Badges, S(FrameShapeKind.Shield), keywords: ["crest", "team", "badge"]),
        new("ribbon", "Ribbon", FramePresetCategory.Badges, S(FrameShapeKind.Ribbon), keywords: ["banner", "label"]),
        new("tag", "Gift Tag", FramePresetCategory.Badges, S(FrameShapeKind.Tag), keywords: ["label", "price", "luggage"]),
        new("wavy-circle", "Wavy Circle", FramePresetCategory.Badges, S(FrameShapeKind.WavyCircle), keywords: ["badge", "squiggle"]),
        new("ringed-badge", "Ringed Badge", FramePresetCategory.Badges, S(FrameShapeKind.Circle), keywords: ["border", "double", "button"], border: new(gold, 0.05, FrameBorderPosition.Inside, FrameBorderStyle.Double)),

        // Fancy edges
        new("scalloped-edges", "Scalloped Edges", FramePresetCategory.Edges, S(FrameShapeKind.ScallopedEdges), keywords: ["lace", "doily", "bumps"]),
        new("wavy-edges", "Wavy Edges", FramePresetCategory.Edges, S(FrameShapeKind.WavyEdges), keywords: ["squiggle", "wave"]),
        new("pinked", "Pinked Edges", FramePresetCategory.Edges, S(FrameShapeKind.ZigzagEdges), keywords: ["zigzag", "pinking shears", "fabric"]),
        new("torn", "Torn Paper", FramePresetCategory.Edges, S(FrameShapeKind.TornEdges), keywords: ["ripped", "rough"]),
        new("deckled", "Deckled Edges", FramePresetCategory.Edges, S(FrameShapeKind.TornEdges, count: 60, depth: 12, seed: 5), keywords: ["deckle", "handmade paper", "rough"]),

        // Organic
        new("blob", "Blob", FramePresetCategory.Organic, S(FrameShapeKind.Blob), keywords: ["organic", "fluid", "random"]),
        new("pebble", "Pebble", FramePresetCategory.Organic, S(FrameShapeKind.Blob, count: 3, depth: 25, seed: 4), keywords: ["stone", "smooth"]),
        new("wobbly", "Wobbly", FramePresetCategory.Organic, S(FrameShapeKind.Blob, count: 8, depth: 70, seed: 7), keywords: ["jelly", "fun"]),
        new("splash", "Splash", FramePresetCategory.Organic, S(FrameShapeKind.Splash), keywords: ["splat", "paint"]),
        new("ink-splat", "Ink Splat", FramePresetCategory.Organic, S(FrameShapeKind.Splash, count: 18, depth: 80, seed: 2), keywords: ["splatter", "paint"]),

        // Screens & film
        new("phone", "Phone", FramePresetCategory.Screens, S(FrameShapeKind.Phone), keywords: ["mobile", "mockup", "smartphone", "screen"], mat: new FrameMat(device, margin: 4)),
        new("tablet", "Tablet", FramePresetCategory.Screens, S(FrameShapeKind.Tablet), keywords: ["mockup", "screen"], mat: new FrameMat(device, margin: 5)),
        new("laptop", "Laptop", FramePresetCategory.Screens, S(FrameShapeKind.Laptop), keywords: ["computer", "mockup", "screen"], mat: new FrameMat(device, margin: 3)),
        new("monitor", "Monitor", FramePresetCategory.Screens, S(FrameShapeKind.Monitor), keywords: ["desktop", "computer", "mockup", "screen"], mat: new FrameMat(silver, margin: 3)),
        new("browser", "Browser Window", FramePresetCategory.Screens, S(FrameShapeKind.Browser), keywords: ["website", "web", "mockup"], mat: new FrameMat(Hex("#e8e8ed"), margin: 1.5)),
        new("film", "Film Strip", FramePresetCategory.Screens, S(FrameShapeKind.Film), keywords: ["movie", "negative", "cinema", "35mm"], mat: new FrameMat(ink, margin: 7)),

        // Letters
        new("letters", "Word", FramePresetCategory.Letters, S(FrameShapeKind.Text), aspect: 2.2, keywords: ["text", "type", "word", "letters"]),
        new("initial", "Initial", FramePresetCategory.Letters, S(FrameShapeKind.Text, text: "W"), aspect: 0.85, keywords: ["letter", "monogram"]),
        new("number", "Number", FramePresetCategory.Letters, S(FrameShapeKind.Text, text: "25"), aspect: 1.1, keywords: ["digits", "birthday", "year"]),
    ];
}

public static class FramePresetCategoryExtensions
{
    /// Every category, in the order the panel shows them.
    public static readonly IReadOnlyList<FramePresetCategory> AllCases = Enum.GetValues<FramePresetCategory>();

    public static string DisplayName(this FramePresetCategory category) => category switch
    {
        FramePresetCategory.Basic => "Basic shapes",
        FramePresetCategory.Prints => "Prints & mats",
        FramePresetCategory.Arches => "Arches & windows",
        FramePresetCategory.Badges => "Badges & labels",
        FramePresetCategory.Edges => "Fancy edges",
        FramePresetCategory.Organic => "Organic",
        FramePresetCategory.Screens => "Screens & film",
        FramePresetCategory.Letters => "Letters",
        _ => category.ToString(),
    };
}

using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// The panels of the left sidebar.
public enum SidebarTab { Brand, Elements, Frames, Text, Layers }

public static class SidebarTabExtensions
{
    public static readonly SidebarTab[] All = [SidebarTab.Brand, SidebarTab.Elements, SidebarTab.Frames, SidebarTab.Text, SidebarTab.Layers];

    public static string Title(this SidebarTab tab) => tab switch
    {
        SidebarTab.Brand => "Brand",
        SidebarTab.Elements => "Shapes",
        SidebarTab.Frames => "Frames",
        SidebarTab.Text => "Text",
        SidebarTab.Layers => "Layers",
        _ => tab.ToString(),
    };
}

public enum AlignEdge { Left, CenterX, Right, Top, CenterY, Bottom }

public enum ArrangeOrder { Front, Forward, Backward, Back }

/// Edges of an image that can be cropped.
public enum CropEdge { Left, Right, Top, Bottom }

/// Ready-made text styles offered in the Text panel.
/// The Mac version uses Avenir Next, Futura and Menlo; these use the closest fonts that ship with
/// every copy of Windows 10 and 11, so presets look as intended without installing anything.
public sealed record TextPreset(string Id, string Title, TextContent Content)
{
    static readonly RGBAColor Ink = RGBAColor.FromHex("#1d1d1f")!.Value;
    static readonly RGBAColor Graphite = RGBAColor.FromHex("#3a3a3c")!.Value;

    /// Heading, subheading and body text (in that order).
    public static IReadOnlyList<TextPreset> All { get; } =
    [
        new("heading", "Add a heading",
            new TextContent("Heading") { FontFamily = "Segoe UI", PostScriptName = "SegoeUI-Bold", FontSize = 72, Color = Ink, LineHeight = 1.05 }),
        new("subheading", "Add a subheading",
            new TextContent("Subheading") { FontFamily = "Segoe UI", PostScriptName = "SegoeUI-Semibold", FontSize = 40, Color = Ink }),
        new("body", "Add body text",
            new TextContent("Body text") { FontFamily = "Segoe UI", PostScriptName = "SegoeUI", FontSize = 24, Color = Graphite, LineHeight = 1.3 }),
    ];

    /// Combinations in Wheelie Mods colours.
    public static IReadOnlyList<TextPreset> BrandCombos { get; } =
    [
        new("brand-bold", "BIG NEWS",
            new TextContent("BIG NEWS")
            {
                FontFamily = "Bahnschrift", PostScriptName = "Bahnschrift-Bold", FontSize = 80, Color = RGBAColor.BrandBlue,
                Alignment = TextAlignment.Center, LetterSpacing = 2, LineHeight = 1,
            }),
        new("brand-tag", "Made for every chair",
            new TextContent("Made for every chair")
            {
                FontFamily = "Segoe UI", PostScriptName = "SegoeUI-SemiboldItalic", FontSize = 36, Color = RGBAColor.BrandOrange,
                Alignment = TextAlignment.Center,
            }),
        new("brand-label", "PRODUCT LABEL",
            new TextContent("PRODUCT LABEL")
            {
                FontFamily = "Bahnschrift", PostScriptName = "Bahnschrift-BoldCondensed", FontSize = 44, Color = Ink,
                Alignment = TextAlignment.Center, LetterSpacing = 6, Uppercase = true,
            }),
        new("brand-serif", "Elegant serif",
            new TextContent("Elegant serif")
            {
                FontFamily = "Georgia", PostScriptName = "Georgia-Italic", FontSize = 48, Color = RGBAColor.FromHex("#2c3e50")!.Value,
                Alignment = TextAlignment.Center,
            }),
        new("brand-mono", "Spec / part no.",
            new TextContent("PART NO. WM-0042")
            {
                FontFamily = "Consolas", PostScriptName = "Consolas-Bold", FontSize = 24, Color = Graphite, LetterSpacing = 1,
            }),
    ];

    /// Every preset, for looking one up by id (drag and drop from the sidebar).
    public static TextPreset? Find(string id) => All.Concat(BrandCombos).FirstOrDefault(p => p.Id == id);

    /// Family used when a preset's font isn't installed (the Mac version falls back to bold Helvetica Neue).
    public const string FallbackFamily = "Segoe UI";
    public const string FallbackPostScriptName = "SegoeUI-Bold";
}

/// Common artboard sizes.
public sealed record CanvasPreset(string Id, string Group, string Name, double Width, double Height, MeasurementUnit Unit)
{
    public SizeD PixelSize => new(Unit.ToPixels(Width), Unit.ToPixels(Height));

    /// "210 × 297 mm".
    public string SizeLabel => $"{NumberFormat.Format(Width, 2)} × {NumberFormat.Format(Height, 2)} {Unit.Symbol()}";

    public static IReadOnlyList<CanvasPreset> All { get; } =
    [
        new("ig-post", "Social", "Square post", 1080, 1080, MeasurementUnit.Px),
        new("ig-portrait", "Social", "Portrait post", 1080, 1350, MeasurementUnit.Px),
        new("story", "Social", "Story / Reel", 1080, 1920, MeasurementUnit.Px),
        new("fb-cover", "Social", "Facebook cover", 1640, 624, MeasurementUnit.Px),
        new("yt-thumb", "Social", "Video thumbnail", 1280, 720, MeasurementUnit.Px),
        new("shop", "Shop", "Product photo", 2000, 2000, MeasurementUnit.Px),
        new("banner", "Shop", "Website banner", 1920, 600, MeasurementUnit.Px),
        new("a4", "Print", "A4 portrait", 210, 297, MeasurementUnit.Mm),
        new("a4l", "Print", "A4 landscape", 297, 210, MeasurementUnit.Mm),
        new("a5", "Print", "A5 flyer", 148, 210, MeasurementUnit.Mm),
        new("card", "Print", "Business card", 90, 55, MeasurementUnit.Mm),
        new("letter", "Print", "US Letter", 8.5, 11, MeasurementUnit.Inch),
        new("label", "Product", "Product label", 100, 50, MeasurementUnit.Mm),
        new("sticker", "Product", "Round sticker", 75, 75, MeasurementUnit.Mm),
        new("plate", "Product", "Laser / engraving plate", 100, 100, MeasurementUnit.Mm),
        new("tag", "Product", "Hang tag", 50, 90, MeasurementUnit.Mm),
    ];

    /// Group names in the order the size menu lists them (alphabetical, like the Mac).
    public static IReadOnlyList<string> Groups { get; } = All.Select(p => p.Group).Distinct().Order(StringComparer.Ordinal).ToList();
}

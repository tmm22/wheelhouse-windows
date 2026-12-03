namespace Wheelhouse.Core;

/// A Wheelhouse design: one artboard holding a stack of elements.
///
/// Coordinates are in CSS pixels (1/96 inch), origin top-left, y pointing down — the same
/// convention SVG uses, so import/export is lossless and physical sizes survive round trips.
/// The file format (<c>.wheelhouse</c>, JSON) is identical to the Mac version's, so documents open
/// on either platform; see <see cref="DesignJson"/>.
public sealed record Design
{
    public const int CurrentFormatVersion = 1;

    public int FormatVersion { get; set; } = CurrentFormatVersion;
    public SizeD Size { get; set; } = new(1080, 1080);
    /// null means a transparent background.
    public RGBAColor? Background { get; set; } = RGBAColor.White;
    /// Bottom-most element first.
    public ValueList<Element> Elements { get; set; } = [];
    /// Binary image data referenced by image elements, keyed by asset id. Assets are immutable.
    public AssetMap Assets { get; set; } = [];
    /// Unit used to display and edit measurements.
    public MeasurementUnit Unit { get; set; } = MeasurementUnit.Px;
    /// Colours the user pinned to this design.
    public ValueList<RGBAColor> Palette { get; set; } = [];

    public Design() { }

    public Design(SizeD size, RGBAColor? background = null, bool transparent = false)
    {
        Size = size;
        Background = transparent ? null : background ?? RGBAColor.White;
    }

    /// Independent deep copy (asset bytes and path data, which are immutable, are shared).
    public Design Copy() => this with
    {
        Elements = new ValueList<Element>(Elements.Select(e => e.Copy())),
        Assets = new AssetMap(Assets),
        Palette = new ValueList<RGBAColor>(Palette),
    };

    public RectD Bounds => new(0, 0, Size.Width, Size.Height);

    public int? IndexOf(Guid id)
    {
        int i = Elements.FindIndex(e => e.Id == id);
        return i >= 0 ? i : null;
    }

    public Element? FindElement(Guid id) => Elements.Find(e => e.Id == id);

    /// Asset ids referenced by elements.
    public HashSet<Guid> ReferencedAssetIds
    {
        get
        {
            var ids = new HashSet<Guid>();
            foreach (var element in Elements) ids.UnionWith(AssetIds(element));
            return ids;
        }
    }

    /// The image and mask assets one element shows: an image's, or the photo in a frame.
    public static IEnumerable<Guid> AssetIds(Element element)
    {
        var (asset, mask) = element.Content switch
        {
            ImageContent image => (image.AssetId, image.MaskAssetId),
            FrameContent { Photo: { } photo } => (photo.AssetId, photo.MaskAssetId),
            _ => ((Guid?)null, (Guid?)null),
        };
        if (asset is { } a) yield return a;
        if (mask is { } m) yield return m;
    }

    /// Drops assets that no element references any more (called before saving).
    public void PruneUnusedAssets()
    {
        var used = ReferencedAssetIds;
        foreach (var key in Assets.Keys.Where(k => !used.Contains(k)).ToList()) Assets.Remove(key);
    }

    // MARK: Persistence

    /// The document as <c>.wheelhouse</c> JSON (unused assets pruned).
    public byte[] Encode() => DesignJson.Encode(this);

    /// Reads a <c>.wheelhouse</c> document. Throws <see cref="DesignFormatException"/> for damaged
    /// files or files from a newer version.
    public static Design Decode(byte[] data) => DesignJson.Decode(data);
}

public sealed class DesignFormatException : Exception
{
    public DesignFormatException(string message, Exception? inner = null) : base(message, inner) { }

    public static DesignFormatException NewerFormat(int version) =>
        new($"This design was saved by a newer version of Wheelhouse (format {version}).");
}

/// Display units. Internally everything is CSS pixels.
public enum MeasurementUnit { Px, Mm, Cm, Inch, Pt }

public static class MeasurementUnitExtensions
{
    public static readonly MeasurementUnit[] All = [MeasurementUnit.Px, MeasurementUnit.Mm, MeasurementUnit.Cm, MeasurementUnit.Inch, MeasurementUnit.Pt];

    public static double PixelsPerUnit(this MeasurementUnit unit) => unit switch
    {
        MeasurementUnit.Mm => 96 / 25.4,
        MeasurementUnit.Cm => 96 / 2.54,
        MeasurementUnit.Inch => 96,
        MeasurementUnit.Pt => 96.0 / 72.0,
        _ => 1,
    };

    public static string Label(this MeasurementUnit unit) => unit switch
    {
        MeasurementUnit.Px => "Pixels",
        MeasurementUnit.Mm => "Millimetres",
        MeasurementUnit.Cm => "Centimetres",
        MeasurementUnit.Inch => "Inches",
        MeasurementUnit.Pt => "Points",
        _ => unit.ToString(),
    };

    /// Raw value used in files and shown after numbers ("px", "mm", "cm", "in", "pt").
    public static string Symbol(this MeasurementUnit unit) => unit switch
    {
        MeasurementUnit.Px => "px",
        MeasurementUnit.Mm => "mm",
        MeasurementUnit.Cm => "cm",
        MeasurementUnit.Inch => "in",
        MeasurementUnit.Pt => "pt",
        _ => "px",
    };

    public static MeasurementUnit? FromSymbol(string symbol) => symbol switch
    {
        "px" => MeasurementUnit.Px,
        "mm" => MeasurementUnit.Mm,
        "cm" => MeasurementUnit.Cm,
        "in" => MeasurementUnit.Inch,
        "pt" => MeasurementUnit.Pt,
        _ => null,
    };

    public static double FromPixels(this MeasurementUnit unit, double px) => px / unit.PixelsPerUnit();
    public static double ToPixels(this MeasurementUnit unit, double value) => value * unit.PixelsPerUnit();

    /// Sensible number of decimals when displaying values in this unit.
    public static int Decimals(this MeasurementUnit unit) => unit switch
    {
        MeasurementUnit.Mm => 1,
        MeasurementUnit.Cm or MeasurementUnit.Inch => 2,
        _ => 0,
    };
}

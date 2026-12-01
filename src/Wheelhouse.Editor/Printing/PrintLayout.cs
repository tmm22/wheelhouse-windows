using System.Globalization;
using System.Text.RegularExpressions;
using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// How the artboard is sized on paper (File ▸ Page Setup…).
public enum PrintScaling
{
    /// Actual size (96 design pixels = 1 inch), shrunk to fit the printable area when it's bigger:
    /// what the Mac does.
    ShrinkToFit,
    /// Always actual size, for stickers and labels that must come out at their real size; anything
    /// beyond the printable area is cut off.
    ActualSize,
    /// Enlarged or shrunk to fill the printable area.
    FitToPage,
}

/// Which way round the paper goes.
public enum PrintOrientation
{
    /// Landscape for designs wider than tall, portrait otherwise (the Mac's choice).
    Automatic,
    Portrait,
    Landscape,
}

/// The Page Setup choices that aren't the printer's own (paper and printer live in its print
/// ticket). Kept per window for the next Print.
public sealed record PageSetupOptions
{
    public static PageSetupOptions Default { get; } = new();

    public PrintOrientation Orientation { get; init; } = PrintOrientation.Automatic;

    /// Space kept clear around the design on every side, in design pixels (1/96 inch), measured
    /// from the edge of the paper. The printer's own unprintable edge is always kept clear too.
    public double Margin { get; init; }

    public PrintScaling Scaling { get; init; } = PrintScaling.ShrinkToFit;
}

/// Where the artboard goes on a page: the area it may use, the rectangle it is drawn in and the
/// scale (1 = actual size). Page coordinates are 1/96 inch from the paper's top-left corner.
public readonly record struct PrintPlacement(RectD Area, RectD Design, double Scale);

/// Page geometry for printing, shared by Page Setup's preview and Print.
public static partial class PrintLayout
{
    /// Millimetres per design pixel (96 per inch).
    public const double MillimetresPerPixel = 25.4 / 96;

    /// Whether the paper goes landscape for this design.
    public static bool IsLandscape(SizeD design, PrintOrientation orientation) => orientation switch
    {
        PrintOrientation.Landscape => true,
        PrintOrientation.Portrait => false,
        _ => design.Width > design.Height,
    };

    /// Places a <paramref name="design"/>-sized artboard on a <paramref name="page"/> (already turned
    /// to its orientation) whose printable part is <paramref name="imageable"/> (null or empty: the
    /// whole page): inside the printable part and the margin, scaled as asked, centred. Margins too
    /// large to leave any room are ignored.
    public static PrintPlacement Place(SizeD design, SizeD page, RectD? imageable, double margin, PrintScaling scaling)
    {
        var paper = new RectD(0, 0, Math.Max(0, page.Width), Math.Max(0, page.Height));
        var printable = imageable is { IsNull: false } given && given.Width > 0 && given.Height > 0 ? given.Intersection(paper) : paper;
        if (printable.IsNull || !(printable.Width > 0 && printable.Height > 0)) printable = paper;
        var area = printable;
        if (double.IsFinite(margin) && margin > 0)
        {
            var inside = paper.InsetBy(margin, margin);
            if (inside.Width > 0 && inside.Height > 0 && printable.Intersection(inside) is { IsNull: false } clear && clear.Width > 0 && clear.Height > 0)
            {
                area = clear;
            }
        }
        double width = Math.Max(design.Width, 1e-6), height = Math.Max(design.Height, 1e-6);
        double fit = Math.Min(area.Width / width, area.Height / height);
        double scale = scaling switch
        {
            PrintScaling.ActualSize => 1,
            PrintScaling.FitToPage => fit,
            _ => Math.Min(1, fit),
        };
        var drawn = new SizeD(design.Width * scale, design.Height * scale);
        var rect = new RectD(area.MidX - drawn.Width / 2, area.MidY - drawn.Height / 2, drawn.Width, drawn.Height);
        return new PrintPlacement(area, rect, scale);
    }

    /// A paper size's name as people say it, from the printing system's name for it:
    /// "ISOA4" → "A4", "NorthAmericaLetter" → "Letter", "ISODLEnvelope" → "DL Envelope",
    /// "JapanHagakiPostcard" → "Japan Hagaki Postcard".
    public static string PaperName(string mediaSizeName)
    {
        var name = mediaSizeName;
        if (name.StartsWith("NorthAmerica", StringComparison.Ordinal) && name.Length > "NorthAmerica".Length) name = name["NorthAmerica".Length..];
        else if (name.StartsWith("ISO", StringComparison.Ordinal) && name.Length > 3) name = name[3..];
        else if (name.StartsWith("JIS", StringComparison.Ordinal) && name.Length > 3) name = "JIS " + name[3..];
        return WordBreak().Replace(name, " ");
    }

    /// "A4 — 210 × 297 mm", or in inches where the region doesn't use metric ("Letter — 8.5 × 11 in").
    public static string PaperDescription(string name, SizeD size, bool metric)
    {
        string dimensions = metric
            ? string.Create(CultureInfo.CurrentCulture, $"{Math.Round(size.Width * MillimetresPerPixel)} × {Math.Round(size.Height * MillimetresPerPixel)} mm")
            : string.Create(CultureInfo.CurrentCulture, $"{Math.Round(size.Width / 96, 2)} × {Math.Round(size.Height / 96, 2)} in");
        return $"{name} — {dimensions}";
    }

    /// A margin typed in millimetres or inches, in design pixels (null if it isn't a number of at least 0).
    public static double? ParseMargin(string text, bool metric)
    {
        if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var value) || !double.IsFinite(value) || value < 0) return null;
        return metric ? value / MillimetresPerPixel : value * 96;
    }

    /// A margin in design pixels as Page Setup shows it, in millimetres or inches.
    public static string FormatMargin(double pixels, bool metric) =>
        (metric ? Math.Round(pixels * MillimetresPerPixel, 1) : Math.Round(pixels / 96, 2)).ToString(CultureInfo.CurrentCulture);

    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex WordBreak();
}

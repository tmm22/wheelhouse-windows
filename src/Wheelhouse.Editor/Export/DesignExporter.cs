using SkiaSharp;
using Wheelhouse.Core;

namespace Wheelhouse.Editor;

public enum ExportFormat { Png, Jpeg, Pdf, Svg }

public static class ExportFormatExtensions
{
    public static readonly ExportFormat[] All = [ExportFormat.Png, ExportFormat.Jpeg, ExportFormat.Pdf, ExportFormat.Svg];

    /// "PNG", "JPEG"…
    public static string Title(this ExportFormat format) => RawValue(format).ToUpperInvariant();

    /// Value stored in settings ("png", "jpeg", "pdf", "svg"; the Mac version's raw values).
    public static string RawValue(this ExportFormat format) => format switch
    {
        ExportFormat.Jpeg => "jpeg",
        ExportFormat.Pdf => "pdf",
        ExportFormat.Svg => "svg",
        _ => "png",
    };

    public static ExportFormat? FromRawValue(string raw) => All.Cast<ExportFormat?>().FirstOrDefault(f => f!.Value.RawValue() == raw);

    /// File extension without the dot.
    public static string FileExtension(this ExportFormat format) => format switch
    {
        ExportFormat.Jpeg => "jpg",
        _ => RawValue(format),
    };

    /// Save dialog filter, e.g. "PNG image (*.png)|*.png".
    public static string FileFilter(this ExportFormat format) => format switch
    {
        ExportFormat.Png => "PNG image (*.png)|*.png",
        ExportFormat.Jpeg => "JPEG image (*.jpg)|*.jpg;*.jpeg",
        ExportFormat.Pdf => "PDF document (*.pdf)|*.pdf",
        _ => "SVG vector graphic (*.svg)|*.svg",
    };

    public static string Blurb(this ExportFormat format) => format switch
    {
        ExportFormat.Png => "Best for social media and the web. Supports transparency.",
        ExportFormat.Jpeg => "Smallest files for photos. No transparency.",
        ExportFormat.Pdf => "For printing. Text and shapes stay sharp at any size.",
        _ => "Editable vectors for cutters, engravers (LightBurn), websites and other design apps.",
    };

    public static bool IsBitmap(this ExportFormat format) => format is ExportFormat.Png or ExportFormat.Jpeg;
    public static bool SupportsTransparency(this ExportFormat format) => format is not ExportFormat.Jpeg;
}

/// Choices made in the export dialog.
public sealed record ExportSettings
{
    public ExportFormat Format { get; init; } = ExportFormat.Png;
    /// Export only the selected elements (cropped to them) rather than the whole artboard.
    public bool SelectionOnly { get; init; }
    /// Pixels per design pixel for PNG/JPEG (2 = 2×; 300 DPI = 300 / 96).
    public double Scale { get; init; } = 2;
    public bool Transparent { get; init; }
    /// JPEG quality, 0.4…1.
    public double JpegQuality { get; init; } = 0.9;
    /// SVG: convert text to outlines.
    public bool TextAsOutlines { get; init; } = true;
}

/// Writes PNG, JPEG, PDF and SVG exports. The export dialog collects <see cref="ExportSettings"/>
/// and calls <see cref="Export"/>; everything here is independent of the UI.
public static class DesignExporter
{
    /// Resolution choices for designs measured in physical units (mm, cm, in).
    public static readonly double[] DpiChoices = [72, 150, 300, 600];
    /// Size choices for designs measured in pixels or points.
    public static readonly double[] ScaleChoices = [0.5, 1, 2, 3, 4];

    /// Designs in mm, cm or inches are for print, so bitmap sizes are offered as DPI.
    public static bool IsPhysical(Design design) => design.Unit is not (MeasurementUnit.Px or MeasurementUnit.Pt);

    /// The scales offered for a design (as pixels per design pixel).
    public static IReadOnlyList<double> ScaleOptions(Design design) =>
        IsPhysical(design) ? DpiChoices.Select(dpi => dpi / 96).ToList() : ScaleChoices;

    /// The saved scale if it is one of the design's options, else the default (300 DPI or 2×).
    public static double DefaultScale(Design design, double lastScale) =>
        ScaleOptions(design).Any(s => Math.Abs(s - lastScale) < 1e-9) ? lastScale : IsPhysical(design) ? 300.0 / 96 : 2;

    /// "300 DPI" or "2×".
    public static string ScaleLabel(Design design, double scale) =>
        IsPhysical(design) ? $"{NumberFormat.Format(scale * 96, 0)} DPI" : $"{NumberFormat.Format(scale, 1)}×";

    /// The area exported: the selection's bounds, or the whole artboard.
    public static RectD Region(EditorModel model, bool selectionOnly) =>
        selectionOnly && model.SelectionBounds is { } bounds ? bounds : model.Design.Bounds;

    /// Bitmap size in pixels for a region at a scale.
    public static (int Width, int Height) PixelSize(RectD region, double scale) =>
        ((int)Math.Round(region.Width * scale, MidpointRounding.AwayFromZero), (int)Math.Round(region.Height * scale, MidpointRounding.AwayFromZero));

    /// "210 × 297 mm" (pixel designs are shown in millimetres).
    public static string PhysicalSizeLabel(Design design, RectD region)
    {
        var unit = design.Unit == MeasurementUnit.Px ? MeasurementUnit.Mm : design.Unit;
        return $"{NumberFormat.Format(unit.FromPixels(region.Width), unit.Decimals())} × " +
               $"{NumberFormat.Format(unit.FromPixels(region.Height), unit.Decimals())} {unit.Symbol()}";
    }

    /// Renders the export. <paramref name="onlyElements"/> limits it to those elements (selection only).
    /// Throws <see cref="ExportException"/> if the design can't be rendered at that size.
    public static byte[] Export(Design design, ExportSettings settings, RectD region, IReadOnlySet<Guid>? onlyElements = null)
    {
        switch (settings.Format)
        {
            case ExportFormat.Png:
            case ExportFormat.Jpeg:
            {
                bool isJpeg = settings.Format == ExportFormat.Jpeg;
                using var image = Renderer.MakeImage(design, region, settings.Scale, transparent: settings.Transparent && !isJpeg,
                                                     onlyElements: onlyElements) ?? throw new ExportException();
                double dpi = 96 * settings.Scale;
                if (!isJpeg) return ImageDpi.SetPngDpi(ImageImport.EncodePng(image) ?? throw new ExportException(), dpi);
                // JPEG has no alpha: flatten onto white.
                using var flat = design.Background is null || onlyElements is not null ? Flatten(image) : null;
                var jpeg = ImageImport.EncodeJpeg(flat ?? image, settings.JpegQuality) ?? throw new ExportException();
                return ImageDpi.SetJpegDpi(jpeg, dpi);
            }
            case ExportFormat.Pdf:
                return Renderer.MakePdf(design, region, settings.Transparent, onlyElements) ?? throw new ExportException();
            default:
                return SvgExporter.ExportData(design, new SvgExportOptions
                {
                    TextAsOutlines = settings.TextAsOutlines,
                    IncludeBackground = !settings.Transparent,
                    Region = region,
                    OnlyElements = onlyElements,
                });
        }
    }

    /// Exports the model's design (or selection) and remembers the choices for next time.
    public static byte[] Export(EditorModel model, ExportSettings settings)
    {
        var preferences = model.Preferences;
        preferences.LastExportFormat = settings.Format.RawValue();
        preferences.LastExportScale = settings.Scale;
        if (settings.Format == ExportFormat.Svg) preferences.SvgTextAsOutlines = settings.TextAsOutlines;
        model.EndTextEditing(commit: true);
        var only = settings.SelectionOnly && model.HasSelection ? new HashSet<Guid>(model.Selection) : null;
        return Export(model.Design, settings, Region(model, settings.SelectionOnly), only);
    }

    /// The export dialog's starting choices: last used format and scale, transparent when the design has no background.
    public static ExportSettings InitialSettings(EditorModel model)
    {
        var preferences = model.Preferences;
        return new ExportSettings
        {
            Format = ExportFormatExtensions.FromRawValue(preferences.LastExportFormat) ?? ExportFormat.Png,
            Scale = DefaultScale(model.Design, preferences.LastExportScale),
            Transparent = model.Design.Background is null,
            TextAsOutlines = preferences.SvgTextAsOutlines,
        };
    }

    /// Draws an image onto white, dropping transparency.
    internal static SKImage Flatten(SKImage image)
    {
        var info = new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var surface = SKSurface.Create(info) ?? throw new ExportException();
        surface.Canvas.Clear(SKColors.White);
        surface.Canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
        return surface.Snapshot();
    }
}

public sealed class ExportException() : Exception("The design couldn't be rendered at that size. Try a smaller size.");

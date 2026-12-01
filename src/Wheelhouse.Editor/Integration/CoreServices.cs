using System.Globalization;
using SkiaSharp;
using Wheelhouse.Core;

namespace Wheelhouse.Editor;

// The editor reaches the logo library, image import and background removal through the small
// interfaces in this file. The default implementations call the Core library (LogoLibrary,
// BackgroundRemover, MaskBitmap); tests substitute fakes.

/// Whether a logo file is SVG artwork (placed as editable vectors) or a bitmap image.
public enum LogoFileKind { Svg, Raster }

/// A logo or brand graphic file in the user's logo folder.
public sealed record LogoFile(string Path, LogoFileKind Kind, DateTimeOffset? Modified)
{
    public string Id => Path;
    /// "stacked-logo-coloured.svg" → "Stacked Logo Coloured".
    public string Name => LogoLibrary.DisplayName(Path);
    public string FileName => System.IO.Path.GetFileName(Path);
    /// "SVG", "PNG"…
    public string FileExtension => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
}

/// The logo folder: listing files, brand colours, thumbnails and finding linked logos.
public interface ILogoFolderService
{
    /// Where the Wheelie Mods logo files live unless the user picks another folder.
    string DefaultFolder { get; }

    /// Usable logo files (SVG and common image formats), SVGs first, then by name. Empty when the
    /// folder is missing or unreadable.
    IReadOnlyList<LogoFile> Scan(string folder);

    /// Distinct non-neutral colours used in the SVG logos, most used first.
    IReadOnlyList<RGBAColor> BrandColors(IReadOnlyList<LogoFile> files);

    /// A preview no larger than <paramref name="maxSide"/> pixels, or null if it can't be drawn.
    SKImage? Thumbnail(LogoFile file, int maxSide);

    /// The file a linked logo came from: its stored path if that exists, else a file with the same
    /// name in <paramref name="logoFolder"/> (documents made on a Mac hold Mac paths).
    string? ResolveLinkedSource(LinkedSource source, string logoFolder);
}

/// The logo folder through Core's <see cref="LogoLibrary"/>.
public sealed class LogoFolderService : ILogoFolderService
{
    public static LogoFolderService Shared { get; } = new();

    public static IReadOnlySet<string> RasterExtensions => LogoLibrary.RasterExtensions;

    public string DefaultFolder => LogoLibrary.DefaultFolder;

    public IReadOnlyList<LogoFile> Scan(string folder) =>
        LogoLibrary.Scan(folder)
            .Select(a => new LogoFile(a.Path, a.Kind == LogoAssetKind.Svg ? LogoFileKind.Svg : LogoFileKind.Raster, a.Modified))
            .ToList();

    public IReadOnlyList<RGBAColor> BrandColors(IReadOnlyList<LogoFile> files) =>
        LogoLibrary.BrandColors(files.Select(f => new LogoAsset(f.Path, f.Kind == LogoFileKind.Svg ? LogoAssetKind.Svg : LogoAssetKind.Raster, f.Modified)));

    public SKImage? Thumbnail(LogoFile file, int maxSide)
    {
        try
        {
            switch (file.Kind)
            {
                case LogoFileKind.Svg:
                    var result = SvgImporter.ImportSvg(file.Path);
                    var bounds = result.ContentBounds;
                    if (bounds.IsNull || !(bounds.Width > 0 && bounds.Height > 0)) return null;
                    var design = new Design(bounds.Size, transparent: true)
                    {
                        Elements = new ValueList<Element>(result.Elements.Select(e => ElementTransforms.Offset(e, -bounds.MinX, -bounds.MinY))),
                        Assets = new AssetMap(result.Assets),
                    };
                    return Renderer.Thumbnail(design, maxSide);
                default:
                    return ImageImport.Decode(File.ReadAllBytes(file.Path), maxSide);
            }
        }
        catch (Exception)
        {
            return null; // a missing preview is shown as a placeholder tile
        }
    }

    public string? ResolveLinkedSource(LinkedSource source, string logoFolder) =>
        LogoLibrary.ResolveLinkedSource(source, logoFolder);
}

/// Turns files and pasted data into canvas elements.
public interface IAssetImporter
{
    /// Elements from an SVG or image file. SVG artwork is linked to its file when <paramref name="linked"/> is true.
    SvgImportResult ElementsFromFile(string path, bool linked = false);

    /// An image element (or vector elements, for SVG data) from raw file data.
    SvgImportResult ElementsFromImageData(byte[] data, string? name = null);

    /// Normalises image data for storing as an asset (see <see cref="ImageImport.Prepare"/>).
    ImageImport.Prepared PrepareImage(byte[] data);
}

/// File and pasted-data import through Core's <see cref="LogoLibrary"/> and <see cref="ImageImport"/>.
public sealed class AssetImportService : IAssetImporter
{
    public static AssetImportService Shared { get; } = new();

    public SvgImportResult ElementsFromFile(string path, bool linked = false) => LogoLibrary.ElementsFromFile(path, linked);

    public SvgImportResult ElementsFromImageData(byte[] data, string? name = null) => LogoLibrary.ElementsFromImageData(data, name);

    public ImageImport.Prepared PrepareImage(byte[] data) => ImageImport.Prepare(data);
}

/// An 8-bit cut-out mask (white = keep), as produced by background removal or the Cut-out Studio.
public interface ICutoutMask
{
    int Width { get; }
    int Height { get; }
    /// Fraction of the image that is kept (0…1).
    double Coverage { get; }
    /// True when nothing would be removed.
    bool IsFullyOpaque { get; }
    /// The mask as a greyscale PNG, as stored in a design's assets.
    byte[]? PngData();
}

/// On-device subject detection and colour keying used by one-click background removal.
public interface IBackgroundRemover
{
    /// Decodes an image asset for analysis, or null if it can't be read.
    SKImage? Decode(byte[] data);

    /// A mask keeping every subject found. Throws when no subject is found.
    Task<ICutoutMask> SubjectMaskAsync(SKImage image, CancellationToken cancellationToken = default);

    /// The most common colour around the image's edges (the likely background).
    RGBAColor DominantEdgeColor(SKImage image);

    /// Removes pixels close to <paramref name="key"/> (optionally only those connected to the edges).
    Task<ICutoutMask> ColorKeyMaskAsync(SKImage image, RGBAColor key, double tolerance, bool contiguous,
                                        CancellationToken cancellationToken = default);
}

/// A cut-out mask backed by Core's <see cref="MaskBitmap"/>.
public sealed class CutoutMask(MaskBitmap mask) : ICutoutMask
{
    public MaskBitmap Mask { get; } = mask;
    public int Width => Mask.Width;
    public int Height => Mask.Height;
    public double Coverage => Mask.Coverage;
    public bool IsFullyOpaque => Mask.IsFullyOpaque;
    public byte[]? PngData() => Mask.PngData();
}

/// Background removal with Core's on-device <see cref="BackgroundRemover"/> (ONNX saliency model,
/// split into subjects) and colour keying.
public sealed class BackgroundRemovalService : IBackgroundRemover
{
    public static BackgroundRemovalService Shared { get; } = new();

    public SKImage? Decode(byte[] data)
    {
        try
        {
            return ImageImport.Decode(data);
        }
        catch (ImageImportException)
        {
            return null;
        }
    }

    /// Every subject found, like the Mac's one-click removal. Throws BackgroundRemovalException when
    /// there is no clear subject or the model file is missing (the caller then tries a colour key).
    public async Task<ICutoutMask> SubjectMaskAsync(SKImage image, CancellationToken cancellationToken = default)
    {
        var analysis = await BackgroundRemover.AnalyzeSubjectsAsync(image, cancellationToken).ConfigureAwait(false);
        if (analysis.IsEmpty) throw new BackgroundRemovalException(BackgroundRemovalError.NoSubjectFound);
        return new CutoutMask(analysis.Mask(analysis.SubjectIndices));
    }

    public RGBAColor DominantEdgeColor(SKImage image) => BackgroundRemover.DominantEdgeColor(image);

    public async Task<ICutoutMask> ColorKeyMaskAsync(SKImage image, RGBAColor key, double tolerance, bool contiguous,
                                                     CancellationToken cancellationToken = default) =>
        new CutoutMask(await BackgroundRemover.ColorKeyMaskAsync(image, key, tolerance, contiguous, cancellationToken).ConfigureAwait(false));
}

/// Element scaling and offsetting (Core's <see cref="ElementPlacement"/>). Both return new elements.
internal static class ElementTransforms
{
    public static Element Scale(Element element, double factor, PointD anchor = default) => element.Scaled(factor, anchor);
    public static Element Offset(Element element, double dx, double dy) => element.OffsetBy(dx, dy);
}

/// Selection helpers from Core's <see cref="CanvasGeometry"/>.
internal static class SelectionMath
{
    public static bool KeepsAspect(Element element) => CanvasGeometry.KeepsAspect(element);
    public static double NormalizedDegrees(double value) => CanvasGeometry.NormalizedDegrees(value);
}

/// Finder-style ordering of names: case-insensitive with numbers compared by value ("Logo 2" before "Logo 10").
internal static class TextCompare
{
    public static int Natural(string a, string b) =>
        string.Compare(a, b, CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
}

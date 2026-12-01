using System.Globalization;
using SkiaSharp;
using Wheelhouse.Core;

namespace Wheelhouse.Editor;

// Adapters for WheelhouseCore modules that are being ported in parallel (logo library scanning,
// imaging / background removal, selection geometry). The editor only reaches them through the
// interfaces and helpers in this file, so wiring in the finished Core APIs touches this file alone:
//
//  • LogoFolderService      → LogoLibrary.Scan / BrandColors / DefaultFolder (LogoLibrary.swift)
//  • AssetImportService     → LogoLibrary.ElementsFromFile / ElementsFromImageData (LogoLibrary.swift)
//  • BackgroundRemovalService, ICutoutMask → BackgroundRemover, SubjectAnalysis, MaskBitmap (Imaging/)
//  • ElementTransforms      → Element.Scaled(by:about:) / OffsetBy (LogoLibrary.swift extension)
//  • SelectionMath          → CanvasGeometry.KeepsAspect / NormalizedDegrees (SelectionGeometry.swift)
//
// Until then, the pieces that only need the file system or the existing model are ported here
// from the Swift originals, and the rest calls the Core contract signatures that already exist.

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

/// Port of LogoLibrary.swift's scanning and brand-colour extraction.
public sealed class LogoFolderService : ILogoFolderService
{
    public static LogoFolderService Shared { get; } = new();

    public static readonly IReadOnlySet<string> RasterExtensions =
        new HashSet<string>(["png", "jpg", "jpeg", "heic", "tif", "tiff", "gif", "webp", "bmp"]);

    public string DefaultFolder =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Production Designs", "Logo");

    public IReadOnlyList<LogoFile> Scan(string folder)
    {
        List<string> paths;
        try
        {
            paths = Directory.EnumerateFiles(folder).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return [];
        }
        var result = new List<LogoFile>();
        foreach (var path in paths)
        {
            if (System.IO.Path.GetFileName(path).StartsWith('.')) continue;
            var ext = System.IO.Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
            LogoFileKind kind;
            if (ext == "svg") kind = LogoFileKind.Svg;
            else if (RasterExtensions.Contains(ext)) kind = LogoFileKind.Raster;
            else continue;
            DateTimeOffset? modified;
            try
            {
                if ((File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                modified = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            result.Add(new LogoFile(path, kind, modified));
        }
        result.Sort((a, b) => a.Kind != b.Kind ? (a.Kind == LogoFileKind.Svg ? -1 : 1) : TextCompare.Natural(a.Name, b.Name));
        return result;
    }

    public IReadOnlyList<RGBAColor> BrandColors(IReadOnlyList<LogoFile> files)
    {
        var counts = new Dictionary<uint, (RGBAColor Color, int Count)>();
        foreach (var file in files.Where(f => f.Kind == LogoFileKind.Svg))
        {
            SvgImportResult result;
            try
            {
                result = SvgImporter.ImportSvg(file.Path);
            }
            catch (Exception)
            {
                continue; // unreadable files simply contribute no colours
            }
            foreach (var vector in result.Elements.Select(e => e.Content).OfType<VectorContent>())
            {
                foreach (var path in vector.Paths)
                {
                    foreach (var color in new[] { path.Fill, path.Stroke?.Color })
                    {
                        if (color is not { } c) continue;
                        var opaque = c.WithAlpha(1);
                        bool isNeutral = Math.Abs(opaque.Red - opaque.Green) < 0.04 && Math.Abs(opaque.Green - opaque.Blue) < 0.04;
                        if (isNeutral) continue;
                        counts[opaque.SwatchKey] = counts.TryGetValue(opaque.SwatchKey, out var entry)
                            ? (entry.Color, entry.Count + 1)
                            : (opaque, 1);
                    }
                }
            }
        }
        return counts.Values.OrderByDescending(v => v.Count).Select(v => v.Color).ToList();
    }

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

    public string? ResolveLinkedSource(LinkedSource source, string logoFolder)
    {
        if (source.Path.Length > 0 && File.Exists(source.Path)) return source.Path;
        var name = source.FileName;
        if (name.Length == 0) return null;
        var candidate = System.IO.Path.Combine(logoFolder, name);
        return File.Exists(candidate) ? candidate : null;
    }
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

/// Port of LogoLibrary.elements(fromFileAt:) / elements(fromImageData:) on the Core contracts.
public sealed class AssetImportService : IAssetImporter
{
    public static AssetImportService Shared { get; } = new();

    public SvgImportResult ElementsFromFile(string path, bool linked = false)
    {
        var ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        if (ext is "svg" or "svgz") return SvgImporter.ImportSvg(path, linked);
        return ElementsFromImageData(File.ReadAllBytes(path), LogoLibrary.DisplayName(path));
    }

    public SvgImportResult ElementsFromImageData(byte[] data, string? name = null)
    {
        if (SvgImporter.LooksLikeSvg(data)) return SvgImporter.ImportSvg(data);
        var prepared = ImageImport.Prepare(data);
        var id = Guid.NewGuid();
        // Show photos at a comfortable size: 1 image pixel = 1 design pixel, capped later by the caller.
        var element = new Element(new RectD(PointD.Zero, prepared.PixelSize), new ImageContent(id, prepared.PixelSize), name);
        return new SvgImportResult
        {
            Size = prepared.PixelSize,
            Elements = [element],
            Assets = new AssetMap { [id] = prepared.Data },
        };
    }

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

/// Background removal through the Core imaging module (BackgroundRemover.swift / MaskBitmap.swift).
/// Decoding already uses the Core contract; analysis is reported as unavailable until the imaging
/// port provides BackgroundRemover, SubjectAnalysis and MaskBitmap.
public sealed class BackgroundRemovalService : IBackgroundRemover
{
    public static BackgroundRemovalService Shared { get; } = new();

    const string Unavailable = "Background removal isn't available in this build of Wheelhouse yet.";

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

    public Task<ICutoutMask> SubjectMaskAsync(SKImage image, CancellationToken cancellationToken = default) =>
        Task.FromException<ICutoutMask>(new NotSupportedException(Unavailable));

    public RGBAColor DominantEdgeColor(SKImage image) => throw new NotSupportedException(Unavailable);

    public Task<ICutoutMask> ColorKeyMaskAsync(SKImage image, RGBAColor key, double tolerance, bool contiguous,
                                               CancellationToken cancellationToken = default) =>
        Task.FromException<ICutoutMask>(new NotSupportedException(Unavailable));
}

/// Port of the Element.scaled(by:about:) and offsetBy(dx:dy:) extensions from LogoLibrary.swift.
/// Both return new elements; the original is not changed.
internal static class ElementTransforms
{
    /// Scales position and size about <paramref name="anchor"/>, and the font sizes, strokes, radii
    /// and shadows that don't scale with the frame. Vector strokes live in the artwork's own
    /// coordinate space and scale with it.
    public static Element Scale(Element element, double factor, PointD anchor = default)
    {
        var copy = element.Copy();
        var f = element.Frame;
        copy.Frame = new RectD(anchor.X + (f.MinX - anchor.X) * factor, anchor.Y + (f.MinY - anchor.Y) * factor,
                               f.Width * factor, f.Height * factor);
        switch (copy.Content)
        {
            case TextContent text:
                text.FontSize *= factor;
                text.LetterSpacing *= factor;
                if (text.Outline is { } outline) outline.Width *= factor;
                break;
            case ShapeContent shape:
                if (shape.Stroke is { } stroke) stroke.Width *= factor;
                shape.CornerRadius *= factor;
                break;
            case ImageContent image:
                image.CornerRadius *= factor;
                break;
        }
        if (copy.Shadow is { } shadow)
        {
            shadow.Blur *= factor;
            shadow.OffsetX *= factor;
            shadow.OffsetY *= factor;
        }
        return copy;
    }

    public static Element Offset(Element element, double dx, double dy)
    {
        var copy = element.Copy();
        copy.Frame = element.Frame.OffsetBy(dx, dy);
        return copy;
    }
}

/// Port of the parts of CanvasGeometry (SelectionGeometry.swift) the editing operations use.
internal static class SelectionMath
{
    /// Whether resizing keeps proportions by default (images, vectors and text do; shapes don't).
    public static bool KeepsAspect(Element element) => element.Kind is ElementKind.Image or ElementKind.Vector or ElementKind.Text;

    /// An angle in degrees mapped to (-180, 180], with values within 1e-9 of zero snapped to 0.
    public static double NormalizedDegrees(double value)
    {
        double v = value % 360;
        if (v > 180) v -= 360;
        if (v <= -180) v += 360;
        return Math.Abs(v) < 1e-9 ? 0 : v;
    }
}

/// Finder-style ordering of names: case-insensitive with numbers compared by value ("Logo 2" before "Logo 10").
internal static class TextCompare
{
    public static int Natural(string a, string b) =>
        string.Compare(a, b, CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
}

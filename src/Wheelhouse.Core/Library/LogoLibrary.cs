using System.Globalization;

namespace Wheelhouse.Core;

public enum LogoAssetKind { Svg, Raster }

/// A logo or brand graphic file in the user's logo folder.
public sealed record LogoAsset(string Path, LogoAssetKind Kind, DateTimeOffset? Modified)
{
    public string Id => Path;
    public string Name => LogoLibrary.DisplayName(Path);
    public string FileExtension => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
}

/// The Wheelie Mods logo folder: scanning, linked files and brand colours.
public static partial class LogoLibrary
{
    /// Default location of the Wheelie Mods logo files: <c>Desktop\Production Designs\Logo</c>.
    /// Follows a Desktop that OneDrive (or policy) has redirected.
    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Production Designs", "Logo");

    public static readonly IReadOnlySet<string> RasterExtensions =
        new HashSet<string>(["png", "jpg", "jpeg", "heic", "tif", "tiff", "gif", "webp", "bmp"], StringComparer.Ordinal);

    /// "Finder order": case-insensitive, numbers compared by value ("Logo 2" before "Logo 10").
    static readonly StringComparer NameOrder =
        StringComparer.Create(CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    /// "stacked-logo_coloured.svg" → "Stacked Logo Coloured". Accepts a file name or a path
    /// (Windows or Mac separators).
    public static string DisplayName(string fileNameOrPath)
    {
        int slash = fileNameOrPath.LastIndexOfAny(['/', '\\']);
        var name = slash >= 0 ? fileNameOrPath[(slash + 1)..] : fileNameOrPath;
        int dot = name.LastIndexOf('.');
        var baseName = dot > 0 ? name[..dot] : name;
        var words = baseName.Replace('_', ' ').Replace('-', ' ')
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..]);
        return string.Join(' ', words);
    }

    /// The kind of logo a file is, by extension, or null if the library doesn't list it.
    public static LogoAssetKind? KindOf(string path)
    {
        var ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        if (ext == "svg") return LogoAssetKind.Svg;
        return RasterExtensions.Contains(ext) ? LogoAssetKind.Raster : null;
    }

    /// Lists usable logo files (SVG and common image formats), SVGs first, then by name.
    /// Hidden files are skipped; a missing or unreadable folder gives an empty list.
    public static List<LogoAsset> Scan(string folder)
    {
        var result = new List<LogoAsset>();
        try
        {
            foreach (var info in new DirectoryInfo(folder).EnumerateFiles())
            {
                if (info.Name.StartsWith('.') || info.Attributes.HasFlag(FileAttributes.Hidden)) continue;
                if (KindOf(info.Name) is not { } kind) continue;
                result.Add(new LogoAsset(info.FullName, kind, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return [];
        }
        result.Sort((a, b) =>
        {
            if (a.Kind != b.Kind) return a.Kind == LogoAssetKind.Svg ? -1 : 1;
            int byName = NameOrder.Compare(a.Name, b.Name);
            return byName != 0 ? byName : string.CompareOrdinal(a.Path, b.Path);
        });
        return result;
    }

    // MARK: Change detection

    /// Whether a file-system event for <paramref name="path"/> can change the library (a logo file
    /// was added, removed, renamed or saved). The app's folder watcher uses this to ignore noise
    /// such as temporary files written while an editor saves.
    public static bool IsRelevantChange(string path)
    {
        var name = Path.GetFileName(path);
        return name.Length > 0 && !name.StartsWith('.') && !name.StartsWith("~$", StringComparison.Ordinal) && KindOf(name) is not null;
    }

    /// A compact description of a scan (each file and its modification time). Two scans with the
    /// same fingerprint list the same files in the same state.
    public static string Fingerprint(IEnumerable<LogoAsset> assets) =>
        string.Join('\n', assets.Select(a => $"{a.Id}|{a.Modified?.ToUnixTimeMilliseconds() ?? 0}"));

    /// Rescans <paramref name="folder"/> and reports whether it differs from <paramref name="known"/>
    /// (cheap: no files are opened). Call it after file-system events settle, or when the app
    /// becomes active, and reload thumbnails and brand colours only when it returns true.
    public static bool HasChanged(IEnumerable<LogoAsset> known, string folder, out List<LogoAsset> current)
    {
        current = Scan(folder);
        return Fingerprint(known) != Fingerprint(current);
    }

    // MARK: Brand colours

    /// Distinct non-neutral colours used in the SVG logos, most used first (ties keep the order in
    /// which they were first seen). SVGs that can't be read are skipped.
    public static List<RGBAColor> BrandColors(IEnumerable<LogoAsset> assets)
    {
        var counts = new Dictionary<uint, (RGBAColor Color, int Count, int Order)>();
        foreach (var asset in assets)
        {
            if (asset.Kind != LogoAssetKind.Svg) continue;
            SvgImportResult result;
            try
            {
                result = SvgImporter.ImportSvg(asset.Path);
            }
            catch (Exception)
            {
                continue;
            }
            foreach (var element in result.Elements)
            {
                if (element.Content is not VectorContent vector) continue;
                foreach (var path in vector.Paths)
                {
                    foreach (var color in new[] { path.Fill, path.Stroke?.Color })
                    {
                        if (color is null) continue;
                        var opaque = color.Value.WithAlpha(1);
                        bool isNeutral = Math.Abs(opaque.Red - opaque.Green) < 0.04 && Math.Abs(opaque.Green - opaque.Blue) < 0.04;
                        if (isNeutral) continue;
                        var key = opaque.SwatchKey;
                        counts[key] = counts.TryGetValue(key, out var entry)
                            ? entry with { Count = entry.Count + 1 }
                            : (opaque, 1, counts.Count);
                    }
                }
            }
        }
        return counts.Values.OrderByDescending(c => c.Count).ThenBy(c => c.Order).Select(c => c.Color).ToList();
    }

    // MARK: Placing logos

    /// Creates canvas elements from an SVG or image file.
    /// SVG elements are linked to their source file when <paramref name="linked"/> is true.
    public static SvgImportResult ElementsFromFile(string path, bool linked = false)
    {
        var ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        if (ext is "svg" or "svgz") return SvgImporter.ImportSvg(path, linked);
        var data = File.ReadAllBytes(path);
        return ElementsFromImageData(data, DisplayName(path));
    }

    /// Creates an image element (or vector elements, for SVG data) from raw file data.
    public static SvgImportResult ElementsFromImageData(byte[] data, string? name = null)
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

    /// Places a logo from the library: SVGs are linked to their file so they can be updated later.
    public static SvgImportResult ElementsFromAsset(LogoAsset asset) =>
        ElementsFromFile(asset.Path, linked: asset.Kind == LogoAssetKind.Svg);

    // MARK: Linked logos

    /// The file a linked logo refers to on this computer: its own path when that exists, otherwise
    /// the file with the same name in the logo folder (<paramref name="libraryFolder"/>, default
    /// <see cref="DefaultFolder"/>). This is how documents made on a Mac — whose links hold paths
    /// such as <c>/Users/x/Desktop/Production Designs/Logo/a.svg</c> — still update on Windows.
    /// Null when neither exists.
    public static string? ResolveLinkedSource(LinkedSource source, string? libraryFolder = null)
    {
        if (source.Path.Length > 0 && File.Exists(source.Path)) return source.Path;
        var name = source.FileName;
        if (name.Length == 0 || name.AsSpan().IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        var folder = libraryFolder ?? DefaultFolder;
        var candidate = Path.Combine(folder, name);
        if (File.Exists(candidate)) return candidate;
        try
        {
            // File names that differ only in case (some file systems are case-sensitive).
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                if (string.Equals(Path.GetFileName(file), name, StringComparison.OrdinalIgnoreCase)) return file;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }
        return null;
    }

    /// Whether a linked logo's file has been saved since the logo was placed or last updated
    /// (more than a second newer than the recorded time).
    public static bool IsSourceOutdated(VectorContent vector, string? libraryFolder = null)
    {
        if (vector.Source is not { Modified: { } stored } source) return false;
        if (ResolveLinkedSource(source, libraryFolder) is not { } path) return false;
        var modified = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
        return modified > stored.AddSeconds(1);
    }

    /// Reloads a linked SVG from disk, keeping the element's position and fitting the new artwork
    /// into its current box (same centre, aspect ratio of the new artwork). Returns the updated
    /// copy, or null when the element isn't a linked vector or its file can't be found. Throws
    /// <see cref="SvgImportException"/> (or an I/O exception) when the file can't be imported.
    ///
    /// When the link had to be found by name (a document from another computer), the stored path is
    /// kept, so the link still works on the computer that made the document.
    public static Element? RefreshedFromSource(Element element, string? libraryFolder = null)
    {
        if (element.Content is not VectorContent { Source: { } source }) return null;
        if (ResolveLinkedSource(source, libraryFolder) is not { } path) return null;
        var result = SvgImporter.ImportSvg(path, linked: true);
        if (result.Elements.FirstOrDefault()?.Content is not VectorContent fresh) return null;
        if (path != source.Path)
        {
            fresh.Source = new LinkedSource(source.Path, new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero));
        }
        var updated = element.Copy();
        double aspect = fresh.ViewBox.Width / Math.Max(fresh.ViewBox.Height, 0.001);
        var center = updated.Center;
        var size = updated.Frame.Size;
        if (size.Width / Math.Max(size.Height, 0.001) > aspect) size.Width = size.Height * aspect; else size.Height = size.Width / aspect;
        updated.Frame = new RectD(center.X - size.Width / 2, center.Y - size.Height / 2, size.Width, size.Height);
        updated.Content = fresh;
        return updated;
    }
}

public static class ElementPlacement
{
    /// Positions imported elements: scaled down to fit 60 % of the artboard and centred on
    /// <paramref name="center"/> (design coordinates).
    public static List<Element> Place(SvgImportResult result, SizeD artboard, PointD center)
    {
        var bounds = result.ContentBounds;
        if (bounds.IsNull || !(bounds.Width > 0 || bounds.Height > 0)) return result.Elements;
        double maxW = artboard.Width * 0.6, maxH = artboard.Height * 0.6;
        double factor = Math.Min(1, Math.Min(maxW / Math.Max(bounds.Width, 1), maxH / Math.Max(bounds.Height, 1)));
        return result.Elements.Select(element => element.Scaled(factor, bounds.Origin)
            .OffsetBy(center.X - bounds.MinX - bounds.Width * factor / 2,
                      center.Y - bounds.MinY - bounds.Height * factor / 2)).ToList();
    }

    /// Scales position and size about <paramref name="anchor"/> (and font sizes/strokes that don't
    /// scale with the frame). Returns a copy.
    public static Element Scaled(this Element element, double factor, PointD anchor = default)
    {
        var copy = element.Copy();
        var frame = element.Frame;
        copy.Frame = new RectD(anchor.X + (frame.MinX - anchor.X) * factor,
                               anchor.Y + (frame.MinY - anchor.Y) * factor,
                               frame.Width * factor, frame.Height * factor);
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
            case VectorContent:
                break; // strokes live in the vector's own coordinate space and scale with it
            case FrameContent { Border: { } border }:
                // Shapes, mats and captions are proportional; only the border has a width.
                border.Width *= factor;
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

    /// Moves the element. Returns a copy.
    public static Element OffsetBy(this Element element, double dx, double dy)
    {
        var copy = element.Copy();
        copy.Frame = element.Frame.OffsetBy(dx, dy);
        return copy;
    }
}

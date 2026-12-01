namespace Wheelhouse.Core;

// CONTRACT STUB — owned by the SVG port. Keep these signatures; add members freely.

public sealed class SvgImportException : Exception
{
    public SvgImportException(string message) : base(message) { }
}

public sealed record SvgImportResult
{
    /// The SVG's own size in design units (CSS px).
    public SizeD Size { get; init; }
    public List<Element> Elements { get; init; } = [];
    public AssetMap Assets { get; init; } = [];
    /// Union of the elements' bounding boxes.
    public RectD ContentBounds => Elements.Count == 0 ? RectD.Null : Elements.Select(e => e.BoundingBox).Aggregate((a, b) => a.Union(b));
}

/// Imports SVG files: paths, all shape types, groups, use, transforms, CSS classes,
/// gradients (approximated), text and embedded images.
public static class SvgImporter
{
    /// <paramref name="baseDirectory"/> resolves relative image references.
    public static SvgImportResult ImportSvg(byte[] data, string? baseDirectory = null, LinkedSource? source = null) =>
        throw new NotImplementedException();

    /// Imports a file; <paramref name="linked"/> records it as the vector's source (logo library).
    public static SvgImportResult ImportSvg(string path, bool linked = false) => throw new NotImplementedException();

    public static bool LooksLikeSvg(byte[] data) => throw new NotImplementedException();
}

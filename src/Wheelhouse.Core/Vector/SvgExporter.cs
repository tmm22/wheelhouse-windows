namespace Wheelhouse.Core;

// CONTRACT STUB — owned by the SVG port. Keep these signatures; add members freely.

public sealed record SvgExportOptions
{
    /// Convert text to vector outlines (looks identical everywhere and suits cutters/engravers).
    public bool TextAsOutlines { get; init; } = true;
    public bool IncludeBackground { get; init; } = true;
    /// Area to export, in design coordinates (default: the whole artboard).
    public RectD? Region { get; init; }
    /// Export only these elements (default: all visible elements).
    public IReadOnlySet<Guid>? OnlyElements { get; init; }
}

/// Writes SVG in real-world units (mm/in from the design's unit) so cutters get the right size.
public static class SvgExporter
{
    public static string Export(Design design, SvgExportOptions? options = null) => throw new NotImplementedException();
    public static byte[] ExportData(Design design, SvgExportOptions? options = null) => throw new NotImplementedException();
}

using SkiaSharp;

namespace Wheelhouse.Core;

// CONTRACT STUB — owned by the rendering port. Keep these signatures; add members freely.

/// Finds installed fonts (Windows: DirectWrite through SkiaSharp's font manager).
public static class FontResolver
{
    /// The font for a text element: its exact face if installed, else the closest face of its family,
    /// else a sensible substitute (Mac families such as Helvetica Neue map to Windows equivalents).
    public static SKFont Font(TextContent content, double? size = null) => throw new NotImplementedException();

    /// The typeface <see cref="Font"/> would use.
    public static SKTypeface Typeface(TextContent content) => throw new NotImplementedException();

    public static bool IsInstalled(string family) => throw new NotImplementedException();

    /// Every installed font family name, sorted.
    public static IReadOnlyList<string> InstalledFamilies => throw new NotImplementedException();

    /// First candidate that is installed (CSS generic names such as sans-serif are mapped).
    public static string? FirstInstalledFamily(IEnumerable<string> candidates) => throw new NotImplementedException();

    /// Best matching face in a family for a CSS weight (100…900) and italic flag, as a PostScript name.
    public static string? PostScriptName(string family, int weight, bool italic) => throw new NotImplementedException();

    /// CSS weight (100…900) of a typeface, used for SVG export.
    public static int CssWeight(SKTypeface typeface) => throw new NotImplementedException();

    public static bool IsItalic(SKTypeface typeface) => throw new NotImplementedException();

    /// Ascent + descent + leading of the resolved font, in points.
    public static double NaturalLineHeight(TextContent content) => throw new NotImplementedException();
}

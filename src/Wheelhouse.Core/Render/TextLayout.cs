using SkiaSharp;

namespace Wheelhouse.Core;

// CONTRACT STUB — owned by the rendering port. Keep these signatures; add members freely.

/// Lays out a text element (wrapping, alignment, letter spacing, line height). Coordinates are local
/// to the element box, origin top-left, y down — the same space the renderer and SVG exporter use.
public sealed class TextLayout
{
    public TextContent Content { get; }
    /// Wrapping width (at least 1).
    public double Width { get; }
    /// Width × height actually used by the laid-out lines.
    public SizeD Size => throw new NotImplementedException();
    /// The resolved font (see <see cref="FontResolver.Font"/>).
    public SKFont Font => throw new NotImplementedException();
    public int LineCount => throw new NotImplementedException();
    /// Baseline origin of each line in local (y-down) coordinates.
    public IReadOnlyList<PointD> LineOrigins => throw new NotImplementedException();
    /// The text of each laid-out line (for SVG &lt;tspan&gt; export), without line breaks.
    public IReadOnlyList<string> LineStrings => throw new NotImplementedException();

    public TextLayout(TextContent content, double width)
    {
        Content = content;
        Width = Math.Max(1, width);
        throw new NotImplementedException();
    }

    /// Width of a laid-out line excluding trailing whitespace.
    public double LineWidth(int index) => throw new NotImplementedException();

    /// Draws into a canvas whose coordinates are the element's local box (y down).
    public void Draw(SKCanvas canvas) => throw new NotImplementedException();

    /// Glyph outlines (plus underline/strikethrough rectangles) in local coordinates, for
    /// text-to-outlines export. Caller disposes.
    public SKPath OutlinePath() => throw new NotImplementedException();

    /// Size of the text without wrapping (longest line × total height).
    public static SizeD NaturalSize(TextContent content) => throw new NotImplementedException();
}

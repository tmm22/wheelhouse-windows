using SkiaSharp;

namespace Wheelhouse.Core;

// CONTRACT STUB — owned by the rendering port. Keep these signatures; add members freely.

public sealed record RenderOptions
{
    /// Longest side for decoded images (null = full resolution).
    public int? MaxImagePixelSize { get; init; }
    public bool DrawBackground { get; init; } = true;
    /// Elements not drawn (e.g. text currently being edited in place).
    public IReadOnlySet<Guid> SkippedElements { get; init; } = new HashSet<Guid>();
    public ImageStore ImageStore { get; init; } = ImageStore.Shared;
}

/// Draws designs with SkiaSharp. The canvas, PNG/JPEG/PDF export, printing and thumbnails all use
/// this, so what you see while editing is exactly what gets exported.
public static class Renderer
{
    /// Draws the whole design. The canvas's coordinates must be design coordinates, y down.
    public static void Draw(Design design, SKCanvas canvas, RenderOptions? options = null) => throw new NotImplementedException();

    public static void Draw(Element element, IReadOnlyDictionary<Guid, byte[]> assets, SKCanvas canvas, RenderOptions? options = null) =>
        throw new NotImplementedException();

    /// Draws an element's content in its local box (origin top-left, y down) without transform or effects.
    public static void DrawContent(Element element, IReadOnlyDictionary<Guid, byte[]> assets, SKCanvas canvas, RenderOptions? options = null) =>
        throw new NotImplementedException();

    public static void DrawShape(ShapeContent shape, SizeD size, SKCanvas canvas) => throw new NotImplementedException();
    public static void DrawVector(VectorContent vector, SizeD size, SKCanvas canvas) => throw new NotImplementedException();
    public static void DrawImage(ImageContent image, SizeD size, IReadOnlyDictionary<Guid, byte[]> assets, SKCanvas canvas, RenderOptions? options = null) =>
        throw new NotImplementedException();

    /// Renders <paramref name="region"/> (design coordinates; default = whole artboard) at
    /// <paramref name="scale"/> pixels per design unit. Null if too large (over 20,000 px a side).
    public static SKImage? MakeImage(Design design, RectD? region = null, double scale = 1, bool transparent = false,
                                     IReadOnlySet<Guid>? onlyElements = null, int? maxImagePixelSize = null) =>
        throw new NotImplementedException();

    /// Vector PDF (text stays selectable). Page size follows the design's physical size (96 px = 1 in).
    public static byte[]? MakePdf(Design design, RectD? region = null, bool transparent = false,
                                  IReadOnlySet<Guid>? onlyElements = null) => throw new NotImplementedException();

    /// Small preview for galleries (fits within <paramref name="maxSide"/> pixels).
    public static SKImage? Thumbnail(Design design, double maxSide) => throw new NotImplementedException();
}

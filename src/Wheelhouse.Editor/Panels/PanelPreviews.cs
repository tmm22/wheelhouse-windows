using SkiaSharp;
using Wheelhouse.Core;

namespace Wheelhouse.Editor.Panels;

/// Small pictures drawn for the sidebar: shape tiles, text style tiles and layer thumbnails. They
/// go through Core's <see cref="Renderer"/>, so they look exactly like the canvas. Safe to call
/// from any thread; the caller owns (and disposes) the returned images.
public static class PanelPreviews
{
    /// Height of the drawing area in a shape tile, in device-independent pixels (the Mac's 50 pt).
    public const double ShapeTileSide = 50;

    /// Line width of lines and arrows in shape tiles (the Mac's 3 pt).
    public const double ShapeTileLineWidth = 3;

    /// Longest side of a layer thumbnail, in pixels (the Mac's 60, drawn into a 30 pt square).
    public const double LayerThumbnailSide = 64;

    /// The shape drawn in a Shapes panel tile (the Mac's ShapePreview.content): five-pointed stars,
    /// rounded speech bubbles, and lines and arrows stroked with round caps.
    public static ShapeContent ShapeTileContent(ShapeKind kind, double side, RGBAColor ink)
    {
        var shape = new ShapeContent(kind);
        if (kind == ShapeKind.Star) shape.Sides = 5;
        if (kind == ShapeKind.SpeechBubble) shape.CornerRadius = side * 0.15;
        if (kind.IsOpen()) shape.Stroke = new Stroke(ink, ShapeTileLineWidth, cap: StrokeCap.Round);
        return shape;
    }

    /// The box a tile's shape fills: a square for closed shapes, a wide strip for lines and arrows.
    public static SizeD ShapeTileSize(ShapeKind kind, double width, double side = ShapeTileSide) =>
        kind.IsOpen() ? new SizeD(width, side * 0.4) : new SizeD(side, side);

    /// A Shapes panel tile picture <paramref name="width"/> wide (lines and arrows use the width;
    /// other shapes are square), at <paramref name="scale"/> pixels per unit. Closed shapes are
    /// brand blue; lines and arrows are drawn in <paramref name="ink"/> (the panel tints them to
    /// the theme's text colour, so they stay visible in dark mode and high contrast).
    public static SKImage? ShapeTile(ShapeKind kind, double width, double scale, RGBAColor ink)
    {
        var size = ShapeTileSize(kind, width);
        var element = new Element(new RectD(PointD.Zero, size), ShapeTileContent(kind, ShapeTileSide, ink));
        var design = new Design(size, transparent: true) { Elements = [element] };
        // Leave room for round line caps, which reach past the box.
        double pad = ShapeTileLineWidth;
        return Renderer.MakeImage(design, new RectD(-pad, -pad, size.Width + pad * 2, size.Height + pad * 2), scale, transparent: true);
    }

    /// The text a Text panel tile shows for <paramref name="preset"/>: its title in the preset's
    /// font, colour and (scaled) letter spacing, at <paramref name="pointSize"/>. The Mac sets the
    /// tracking to a quarter of the preset's letter spacing.
    public static TextContent TextTileContent(TextPreset preset, double pointSize)
    {
        var content = (TextContent)preset.Content.Copy();
        content.Text = preset.Title;
        content.FontSize = pointSize;
        content.LetterSpacing = preset.Content.LetterSpacing / 4;
        content.Alignment = TextAlignment.Left;
        content.LineHeight = 1.15;
        content.Outline = null;
        return content;
    }

    /// The preset's title drawn on a transparent background, sized to the text, at
    /// <paramref name="scale"/> pixels per point.
    public static SKImage? TextPresetTile(TextPreset preset, double pointSize, double scale)
    {
        var content = TextTileContent(preset, pointSize);
        var natural = TextLayout.NaturalSize(content);
        double width = Math.Ceiling(natural.Width + 2), height = Math.Ceiling(Math.Max(natural.Height, 1));
        var element = new Element(new RectD(0, 0, width, height), content);
        var design = new Design(new SizeD(width, height), transparent: true) { Elements = [element] };
        return Renderer.MakeImage(design, scale: scale, transparent: true);
    }

    /// Size of a text effects tile's picture, in device-independent pixels (the Mac's 66 × 42 pt).
    public static readonly SizeD EffectTileSize = new(66, 42);

    /// The tiles' dark text on a light card, whatever the theme, so every effect shows up.
    public static readonly RGBAColor EffectTileInk = RGBAColor.FromHex("#2c3e50")!.Value;
    public static readonly RGBAColor EffectTileBackground = RGBAColor.FromHex("#f4f4f6")!.Value;
    /// Neon's tile is shown in a bright colour, since dark text makes a dim glow (as on the Mac).
    public static readonly RGBAColor NeonTileInk = RGBAColor.FromHex("#ff2e93")!.Value;

    /// The "Ag" a text effects tile shows: bold, centred, with <paramref name="style"/>'s starting
    /// settings (none for null), as on the Mac.
    public static TextContent EffectTileContent(TextEffectStyle? style)
    {
        var content = new TextContent("Ag")
        {
            FontFamily = "Helvetica Neue",
            PostScriptName = "HelveticaNeue-Bold",
            FontSize = 26,
            Color = style == TextEffectStyle.Neon ? NeonTileInk : EffectTileInk,
            Alignment = TextAlignment.Center,
        };
        content.Effect = style is { } s ? TextEffect.Make(s, content.Color) : null;
        return content;
    }

    /// A text effects tile picture at <paramref name="scale"/> pixels per point: the effect drawn by
    /// the same renderer as the canvas, on the tile's light card.
    public static SKImage? EffectTile(TextEffectStyle? style, double scale)
    {
        var size = EffectTileSize;
        var content = EffectTileContent(style);
        double height = TextLayout.NaturalSize(content).Height;
        var element = new Element(new RectD(0, (size.Height - height) / 2 - 1, size.Width, height), content);
        var design = new Design(size, EffectTileBackground) { Elements = [element] };
        return Renderer.MakeImage(design, scale: scale);
    }

    /// A small picture of one element for the layers list (the Mac's LayerThumbnail): drawn
    /// upright, fully opaque and without its shadow, fitting <paramref name="maxSide"/> pixels.
    public static SKImage? LayerThumbnail(Element element, IReadOnlyDictionary<Guid, byte[]> assets, double maxSide = LayerThumbnailSide)
    {
        var local = ThumbnailElement(element);
        var size = local.Frame.Size;
        if (!(size.Width > 0) || !(size.Height > 0)) return null;
        var design = new Design(size, transparent: true)
        {
            Elements = [local],
            Assets = new AssetMap(assets.Where(a => UsesAsset(local, a.Key)).ToDictionary(a => a.Key, a => a.Value)),
        };
        double scale = maxSide / Math.Max(size.Width, size.Height);
        // Empty frames show their placeholder, as on the canvas.
        return Renderer.MakeImage(design, scale: scale, transparent: true, maxImagePixelSize: 128, showsFramePlaceholders: true);
    }

    /// The element as its thumbnail draws it. Two elements with equal thumbnail elements have the
    /// same thumbnail, so moving or rotating a layer doesn't redraw it.
    public static Element ThumbnailElement(Element element)
    {
        var local = element.Copy();
        local.Rotation = 0;
        local.Shadow = null;
        local.Opacity = 1;
        local.IsHidden = false;
        local.IsLocked = false;
        local.Name = "";
        local.Frame = new RectD(PointD.Zero, new SizeD(Math.Abs(element.Frame.Width), Math.Abs(element.Frame.Height)));
        return local;
    }

    static bool UsesAsset(Element element, Guid assetId) => Design.AssetIds(element).Contains(assetId);

    /// Encodes an image as PNG (used by the tests to look at previews).
    public static byte[]? Png(SKImage? image)
    {
        if (image is null) return null;
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data?.ToArray();
    }
}

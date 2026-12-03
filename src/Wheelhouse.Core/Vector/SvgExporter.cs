using System.Text;
using SkiaSharp;

namespace Wheelhouse.Core;

public sealed record SvgExportOptions
{
    /// Convert text to vector outlines (looks identical everywhere and suits cutters/engravers).
    /// When false, text stays editable as <c>&lt;text&gt;</c>, but needs the same fonts installed to look right.
    public bool TextAsOutlines { get; init; } = true;
    public bool IncludeBackground { get; init; } = true;
    /// Area to export, in design coordinates (default: the whole artboard).
    public RectD? Region { get; init; }
    /// Export only these elements (default: all visible elements).
    public IReadOnlySet<Guid>? OnlyElements { get; init; }
}

/// Writes designs as standalone SVG 1.1 files, sized in real-world units (mm/in… from the design's
/// unit) so cutters get the right size. Shadows become filters, image crops and rounded corners clip
/// paths, cut-out images are embedded with their mask applied, and text is written either as glyph
/// outlines or as editable <c>&lt;text&gt;</c> with one <c>&lt;tspan&gt;</c> per laid-out line. Each
/// layer of a text effect becomes a path of its own (blurred with a filter, gradients as
/// <c>&lt;linearGradient&gt;</c>); curved text is always written as paths.
public static class SvgExporter
{
    public static string Export(Design design, SvgExportOptions? options = null) =>
        new Writer(design, options ?? new SvgExportOptions()).Run();

    /// The SVG as UTF-8 bytes (no byte-order mark).
    public static byte[] ExportData(Design design, SvgExportOptions? options = null) =>
        new UTF8Encoding(false).GetBytes(Export(design, options));

    sealed class Writer(Design design, SvgExportOptions options)
    {
        readonly List<string> defs = [];
        readonly List<string> body = [];
        int counter;

        string NextId(string prefix)
        {
            counter++;
            return prefix + counter.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        public string Run()
        {
            var region = options.Region ?? design.Bounds;
            var unit = design.Unit;
            string Dimension(double px) =>
                unit == MeasurementUnit.Px ? N(px) : NumberFormat.Format(unit.FromPixels(px), 4) + unit.Symbol();
            if (options.IncludeBackground && design.Background is { } bg)
            {
                body.Add($"<rect x=\"{N(region.MinX)}\" y=\"{N(region.MinY)}\" width=\"{N(region.Width)}\" height=\"{N(region.Height)}\"{Paint("fill", bg)}/>");
            }
            foreach (var element in design.Elements)
            {
                if (element.IsHidden) continue;
                if (options.OnlyElements is { } only && !only.Contains(element.Id)) continue;
                Write(element);
            }
            var output = new StringBuilder();
            output.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
            output.Append("<!-- Created with Wheelhouse -->\n");
            output.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" version=\"1.1\" ");
            output.Append($"width=\"{Dimension(region.Width)}\" height=\"{Dimension(region.Height)}\" ");
            output.Append($"viewBox=\"{N(region.MinX)} {N(region.MinY)} {N(region.Width)} {N(region.Height)}\">\n");
            if (defs.Count > 0)
            {
                output.Append("  <defs>\n");
                foreach (var d in defs) output.Append("    ").Append(d).Append('\n');
                output.Append("  </defs>\n");
            }
            foreach (var line in body) output.Append("  ").Append(line).Append('\n');
            output.Append("</svg>\n");
            return output.ToString();
        }

        void Write(Element element)
        {
            var outerAttributes = $" id=\"{NextId("wh-")}\" data-name=\"{Escape(element.Name)}\"";
            if (element.Opacity < 1) outerAttributes += $" opacity=\"{N(element.Opacity)}\"";
            if (element.Shadow is { } shadow)
            {
                var id = NextId("shadow-");
                defs.Add($"<filter id=\"{id}\" x=\"-50%\" y=\"-50%\" width=\"200%\" height=\"200%\" color-interpolation-filters=\"sRGB\">"
                    + $"<feDropShadow dx=\"{N(shadow.OffsetX)}\" dy=\"{N(shadow.OffsetY)}\" "
                    + $"stdDeviation=\"{N(shadow.Blur / 2)}\" flood-color=\"{shadow.Color.HexString}\" "
                    + $"flood-opacity=\"{N(shadow.Color.Alpha)}\"/></filter>");
                outerAttributes += $" filter=\"url(#{id})\"";
            }
            var t = element.Transform;
            var matrix = $"matrix({N(t.A, 6)} {N(t.B, 6)} {N(t.C, 6)} {N(t.D, 6)} {N(t.Tx)} {N(t.Ty)})";
            body.Add($"<g{outerAttributes}>");
            body.Add($"  <g transform=\"{matrix}\">");
            foreach (var line in Content(element)) body.Add("    " + line);
            body.Add("  </g>");
            body.Add("</g>");
        }

        List<string> Content(Element element)
        {
            var size = element.Frame.Size;
            switch (element.Content)
            {
                case ShapeContent shape:
                    {
                        var paths = ShapeGeometry.Paths(shape, size);
                        using var bodyPath = paths.Body;
                        using var headPath = paths.Head;
                        var attrs = shape.ShapeKind.IsOpen() ? " fill=\"none\"" : (shape.Fill is { } fill ? Paint("fill", fill) : " fill=\"none\"");
                        if (shape.Stroke is { Width: > 0 } stroke) attrs += StrokeAttributes(stroke);
                        var lines = new List<string> { $"<path d=\"{PathData.FromSKPath(bodyPath).SvgString()}\"{attrs}/>" };
                        if (headPath is not null && shape.Stroke is { } headStroke)
                        {
                            lines.Add($"<path d=\"{PathData.FromSKPath(headPath).SvgString()}\"{Paint("fill", headStroke.Color)}/>");
                        }
                        return lines;
                    }
                case TextContent text:
                    return TextLines(text, size.Width);
                case ImageContent image:
                    return ImageLines(image, size);
                case VectorContent vector:
                    {
                        var vb = vector.ViewBox;
                        if (!(vb.Width > 0 && vb.Height > 0)) return [];
                        double sx = size.Width / vb.Width, sy = size.Height / vb.Height;
                        var lines = new List<string> { $"<g transform=\"matrix({N(sx, 6)} 0 0 {N(sy, 6)} {N(-vb.MinX * sx, 4)} {N(-vb.MinY * sy, 4)})\">" };
                        foreach (var path in vector.Paths)
                        {
                            var attrs = path.Fill is { } fill ? Paint("fill", fill) : " fill=\"none\"";
                            if (path.FillRule == FillRule.EvenOdd) attrs += " fill-rule=\"evenodd\"";
                            if (path.Stroke is { Width: > 0 } stroke) attrs += StrokeAttributes(stroke);
                            if (path.Opacity < 1) attrs += $" opacity=\"{N(path.Opacity)}\"";
                            lines.Add($"  <path d=\"{path.Data.SvgString(precision: 4)}\"{attrs}/>");
                        }
                        lines.Add("</g>");
                        return lines;
                    }
                case FrameContent frame:
                    return FrameLines(frame, size);
                default:
                    return [];
            }
        }

        /// A frame: mat, the photo clipped to the window, vignette, details, caption and border.
        /// Empty frames export only what is drawn (no placeholder).
        List<string> FrameLines(FrameContent frame, SizeD size)
        {
            var layout = FrameGeometry.LayoutFor(frame, size);
            static string Data(SKPath p) => PathData.FromSKPath(p).SvgString();
            static string Rule(SKPath p, string attribute) => p.FillType is SKPathFillType.EvenOdd or SKPathFillType.InverseEvenOdd ? $" {attribute}=\"evenodd\"" : "";
            static string FilledPath(SKPath p, RGBAColor color) => $"<path d=\"{Data(p)}\"{Paint("fill", color)}{Rule(p, "fill-rule")}/>";
            var lines = new List<string>();
            if (layout.Mat is { } mat && frame.Mat is { } matStyle) lines.Add(FilledPath(mat, matStyle.Color));

            var inside = new List<string>();
            var box = layout.WindowBox;
            if (frame.Fill is { } fill)
            {
                var r = layout.WindowFillRect;
                inside.Add($"<rect x=\"{N(r.MinX)}\" y=\"{N(r.MinY)}\" width=\"{N(r.Width)}\" height=\"{N(r.Height)}\"{Paint("fill", fill)}/>");
            }
            if (frame.Photo is { } photo && ImageData(photo.ImageContent) is { } encoded)
            {
                var rect = FrameGeometry.PhotoRect(photo, box);
                bool turned = photo.QuarterTurns % 2 != 0;
                double w = turned ? rect.Height : rect.Width, h = turned ? rect.Width : rect.Height;
                var transform = $"translate({N(rect.MidX)} {N(rect.MidY)})";
                if (photo.FlipX || photo.FlipY) transform += $" scale({(photo.FlipX ? -1 : 1)} {(photo.FlipY ? -1 : 1)})";
                if (photo.QuarterTurns != 0) transform += $" rotate({photo.QuarterTurns * 90})";
                inside.Add($"<image transform=\"{transform}\" x=\"{N(-w / 2)}\" y=\"{N(-h / 2)}\" width=\"{N(w)}\" height=\"{N(h)}\" "
                    + $"preserveAspectRatio=\"none\" xlink:href=\"data:{encoded.Mime};base64,{Convert.ToBase64String(encoded.Data)}\"/>");
            }
            if (frame.Vignette > 0 && box.Width > 0 && box.Height > 0)
            {
                var id = NextId("vignette-");
                double alpha = frame.Vignette / 100 * FrameDrawing.VignetteMaxAlpha;
                defs.Add($"<radialGradient id=\"{id}\" cx=\"0.5\" cy=\"0.5\" r=\"{N(Math.Sqrt(2) / 2, 4)}\">"
                    + $"<stop offset=\"{N(FrameDrawing.VignetteStart)}\" stop-color=\"#000000\" stop-opacity=\"0\"/>"
                    + $"<stop offset=\"1\" stop-color=\"#000000\" stop-opacity=\"{N(alpha)}\"/></radialGradient>");
                inside.Add($"<rect x=\"{N(box.MinX)}\" y=\"{N(box.MinY)}\" width=\"{N(box.Width)}\" height=\"{N(box.Height)}\" fill=\"url(#{id})\"/>");
            }
            if (inside.Count > 0)
            {
                var id = NextId("window-");
                defs.Add($"<clipPath id=\"{id}\"><path d=\"{Data(layout.Window)}\"{Rule(layout.Window, "clip-rule")}/></clipPath>");
                lines.Add($"<g clip-path=\"url(#{id})\">");
                lines.AddRange(inside.Select(line => "  " + line));
                lines.Add("</g>");
            }

            if (layout.Liner is { } liner && frame.Mat?.Liner is { } linerColor) lines.Add(FilledPath(liner, linerColor));
            foreach (var detail in layout.Details) lines.Add(FilledPath(detail.Path, detail.Color));
            if (frame.Mat?.Caption is { } caption && layout.CaptionBox is { } captionBox &&
                FrameDrawing.CaptionLayout(caption, captionBox) is { } placed)
            {
                lines.Add($"<g transform=\"translate({N(placed.Origin.X)} {N(placed.Origin.Y)})\">");
                lines.AddRange(TextLines(placed.Layout.Content, captionBox.Width).Select(line => "  " + line));
                lines.Add("</g>");
            }
            if (layout.Border is { } border && frame.Border is { } borderStyle) lines.Add(FilledPath(border, borderStyle.Color));
            return lines;
        }

        List<string> TextLines(TextContent text, double width)
        {
            if (text.DisplayText.Length == 0) return [];
            var layout = new TextLayout(text, width);
            var lines = new List<string>();
            foreach (var layer in TextEffectRecipe.Layers(text))
            {
                // Straight text without effects on it stays editable text when asked to.
                if (!options.TextAsOutlines && layer.IsText && layout.Arc is null && layer.Offset == PointD.Zero && layer.Blur == 0)
                    lines.AddRange(LiveText(text, layout, layer));
                else
                    lines.Add(TextLayerPath(layout, layer));
            }
            return lines;
        }

        /// One text layer as a path: a copy of the letters (or the background), painted, moved,
        /// blurred and faded as the layer says.
        string TextLayerPath(TextLayout layout, TextPaintLayer layer)
        {
            var path = layout.LayerShape(layer);
            var paint = layout.Resolve(layer.Paint);
            string attrs;
            if (layer.Blur > 0)
            {
                var id = NextId("blur-");
                var region = path.Bounds.ToRectD().InsetBy(-layer.Blur * 2, -layer.Blur * 2);
                defs.Add($"<filter id=\"{id}\" filterUnits=\"userSpaceOnUse\" x=\"{N(region.MinX)}\" y=\"{N(region.MinY)}\" "
                    + $"width=\"{N(region.Width)}\" height=\"{N(region.Height)}\" color-interpolation-filters=\"sRGB\">"
                    + $"<feGaussianBlur stdDeviation=\"{N(layer.Blur / 2)}\"/></filter>");
                attrs = Paint("fill", paint.FirstColor) + $" filter=\"url(#{id})\"";
            }
            else
            {
                attrs = TextPaint("fill", paint, layout);
            }
            if (layer.IsText && layer.Fill && !(layer.StrokeWidth > 0) && layout.Content.Outline is { Width: > 0 } outline)
            {
                attrs += StrokeAttributes(outline);
            }
            if (layer.Opacity < 1) attrs += $" opacity=\"{N(layer.Opacity)}\"";
            if (layer.Offset != PointD.Zero) attrs += $" transform=\"translate({N(layer.Offset.X)} {N(layer.Offset.Y)})\"";
            return $"<path d=\"{PathData.FromSKPath(path).SvgString()}\"{attrs}/>";
        }

        /// A colour, or a gradient across the letters (added to the definitions).
        string TextPaint(string attribute, ResolvedTextPaint paint, TextLayout layout)
        {
            if (paint.Gradient is not { } gradient) return Paint(attribute, paint.Color);
            var id = NextId("gradient-");
            var (start, end) = gradient.Endpoints(layout.GradientBox);
            var def = new StringBuilder($"<linearGradient id=\"{id}\" gradientUnits=\"userSpaceOnUse\" x1=\"{N(start.X)}\" y1=\"{N(start.Y)}\" "
                + $"x2=\"{N(end.X)}\" y2=\"{N(end.Y)}\">");
            var locations = gradient.Locations;
            for (int i = 0; i < gradient.Colors.Count && i < locations.Count; i++)
            {
                var color = gradient.Colors[i];
                def.Append($"<stop offset=\"{N(locations[i])}\" stop-color=\"{color.HexString}\"");
                if (color.Alpha < 1) def.Append($" stop-opacity=\"{N(color.Alpha)}\"");
                def.Append("/>");
            }
            defs.Add(def.Append("</linearGradient>").ToString());
            return $" {attribute}=\"url(#{id})\"";
        }

        /// The text itself as an SVG &lt;text&gt; (straight text only), one &lt;tspan&gt; per line.
        List<string> LiveText(TextContent text, TextLayout layout, TextPaintLayer layer)
        {
            var typeface = layout.Font.Typeface ?? FontResolver.Typeface(text);
            var family = typeface.FamilyName;
            var textAttrs = $" font-family=\"{Escape(family)}\" font-size=\"{N(text.FontSize)}\"";
            int weight = FontResolver.CssWeight(typeface);
            if (weight != 400) textAttrs += $" font-weight=\"{weight.ToString(System.Globalization.CultureInfo.InvariantCulture)}\"";
            if (FontResolver.IsItalic(typeface)) textAttrs += " font-style=\"italic\"";
            if (text.LetterSpacing != 0) textAttrs += $" letter-spacing=\"{N(text.LetterSpacing)}\"";
            var paint = layout.Resolve(layer.Paint);
            textAttrs += layer.Fill ? TextPaint("fill", paint, layout) : " fill=\"none\"";
            if (layer.StrokeWidth > 0)
            {
                textAttrs += TextPaint("stroke", paint, layout)
                    + $" stroke-width=\"{N(layer.StrokeWidth)}\" stroke-linejoin=\"round\" stroke-linecap=\"round\"";
            }
            else if (text.Outline is { Width: > 0 } textOutline)
            {
                textAttrs += StrokeAttributes(textOutline) + " paint-order=\"stroke\"";
            }
            if (layer.Opacity < 1) textAttrs += $" opacity=\"{N(layer.Opacity)}\"";
            var decorations = new List<string>();
            if (text.Underline) decorations.Add("underline");
            if (text.Strikethrough) decorations.Add("line-through");
            if (decorations.Count > 0) textAttrs += $" text-decoration=\"{string.Join(' ', decorations)}\"";
            var anchor = text.Alignment switch
            {
                TextAlignment.Center => "middle",
                TextAlignment.Right => "end",
                _ => "start",
            };
            if (anchor != "start") textAttrs += $" text-anchor=\"{anchor}\"";
            var lines = new List<string> { $"<text xml:space=\"preserve\"{textAttrs}>" };
            var strings = layout.LineStrings;
            var origins = layout.LineOrigins;
            for (int i = 0; i < origins.Count; i++)
            {
                var origin = origins[i];
                double w = layout.LineWidth(i);
                double x = anchor switch
                {
                    "middle" => origin.X + w / 2,
                    "end" => origin.X + w,
                    _ => origin.X,
                };
                lines.Add($"  <tspan x=\"{N(x)}\" y=\"{N(origin.Y)}\">{Escape(strings[i])}</tspan>");
            }
            lines.Add("</text>");
            return lines;
        }

        List<string> ImageLines(ImageContent image, SizeD size)
        {
            if (ImageData(image) is not { } encoded) return [];
            var (data, mime) = encoded;
            var crop = image.Crop;
            var full = new RectD(-crop.MinX / crop.Width * size.Width, -crop.MinY / crop.Height * size.Height,
                                 size.Width / crop.Width, size.Height / crop.Height);
            var tag = $"<image x=\"{N(full.MinX)}\" y=\"{N(full.MinY)}\" width=\"{N(full.Width)}\" height=\"{N(full.Height)}\" "
                + $"preserveAspectRatio=\"none\" xlink:href=\"data:{mime};base64,{Convert.ToBase64String(data)}\"/>";
            if (!(image.IsCropped || image.CornerRadius > 0)) return [tag];
            var id = NextId("clip-");
            double r = Math.Min(image.CornerRadius, Math.Min(size.Width, size.Height) / 2);
            var rx = r > 0 ? $" rx=\"{N(r)}\"" : "";
            defs.Add($"<clipPath id=\"{id}\"><rect width=\"{N(size.Width)}\" height=\"{N(size.Height)}\"{rx}/></clipPath>");
            return [$"<g clip-path=\"url(#{id})\">", "  " + tag, "</g>"];
        }

        /// The encoded image to embed: the original file, or a PNG with the cut-out mask applied.
        (byte[] Data, string Mime)? ImageData(ImageContent image)
        {
            if (image.MaskAssetId is not null)
            {
                // The store owns (and caches) the composited image, so it isn't disposed here.
                if (ImageStore.Shared.Image(image, design.Assets) is not { } composited
                    || ImageImport.EncodePng(composited) is not { } png) return null;
                return (png, "image/png");
            }
            if (!design.Assets.TryGetValue(image.AssetId, out var data)) return null;
            bool isJpeg = data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF;
            return (data, isJpeg ? "image/jpeg" : "image/png");
        }

        string StrokeAttributes(Stroke stroke)
        {
            var s = Paint("stroke", stroke.Color) + $" stroke-width=\"{N(stroke.Width)}\"";
            if (stroke.Join != StrokeJoin.Miter) s += $" stroke-linejoin=\"{JoinName(stroke.Join)}\"";
            if (stroke.EffectiveCap != StrokeCap.Butt) s += $" stroke-linecap=\"{CapName(stroke.EffectiveCap)}\"";
            var dash = stroke.DashPattern;
            if (dash.Length > 0) s += $" stroke-dasharray=\"{string.Join(' ', dash.Select(d => N(d)))}\"";
            return s;
        }

        static string JoinName(StrokeJoin join) => join switch
        {
            StrokeJoin.Round => "round",
            StrokeJoin.Bevel => "bevel",
            _ => "miter",
        };

        static string CapName(StrokeCap cap) => cap switch
        {
            StrokeCap.Round => "round",
            StrokeCap.Square => "square",
            _ => "butt",
        };

        static string Paint(string attribute, RGBAColor color)
        {
            var s = $" {attribute}=\"{color.HexString}\"";
            if (color.Alpha < 1) s += $" {attribute}-opacity=\"{N(color.Alpha)}\"";
            return s;
        }

        static string N(double v, int precision = 3) => NumberFormat.Format(v, precision);

        static string Escape(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char ch in s)
            {
                switch (ch)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    case '\'': sb.Append("&apos;"); break;
                    default: sb.Append(ch); break;
                }
            }
            return sb.ToString();
        }
    }
}

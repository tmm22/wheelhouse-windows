using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// Read access to a clipboard or drag-and-drop payload. The app implements it over the Windows
/// clipboard / IDataObject; tests use an in-memory one.
public interface IPasteboard
{
    /// Wheelhouse's own element payload (<see cref="ElementClipboard.ElementsFormat"/>).
    byte[]? ElementsData();
    /// Files (copied in Explorer or dropped).
    IReadOnlyList<string> FilePaths();
    /// SVG markup.
    byte[]? SvgData();
    /// A bitmap image, encoded (PNG preferred).
    byte[]? ImageData();
    string? Text();

    bool HasElements { get; }
    bool HasFiles { get; }
    bool HasSvg { get; }
    bool HasImage { get; }
    bool HasText { get; }
}

/// Copy and paste of elements, within Wheelhouse (fully editable) and with other apps (PNG, SVG, text).
/// This is the data side of the Mac version's Clipboard.swift; the app moves these contents to and
/// from the system clipboard.
public static class ElementClipboard
{
    /// Clipboard format name of Wheelhouse's own payload (JSON: elements plus the image data they use).
    public const string ElementsFormat = "Wheelhouse Elements";
    /// Clipboard format browsers and design apps use for SVG markup.
    public const string SvgFormat = "image/svg+xml";
    /// Clipboard format for PNG data (with transparency) used by Office, browsers and image editors.
    public const string PngFormat = "PNG";

    /// What a copy puts on the clipboard. <see cref="Png"/> and <see cref="Svg"/> are renditions for
    /// other apps and may be missing if rendering fails; <see cref="Text"/> is the copied text, if any.
    public sealed record Contents(byte[] Elements, byte[]? Png, byte[]? Svg, string? Text);

    /// Builds the clipboard contents for <paramref name="elements"/>, or null when there is nothing to copy.
    public static Contents? Copy(IReadOnlyList<Element> elements, Design design, Preferences preferences)
    {
        if (elements.Count == 0) return null;
        var payload = EncodePayload(elements, design);
        // Rendered versions for other apps.
        var ids = elements.Select(e => e.Id).ToHashSet();
        var bounds = Bounds(elements).InsetBy(-2, -2);
        var png = RenderPng(design, bounds, ids);
        byte[]? svg = null;
        try
        {
            svg = SvgExporter.ExportData(design, new SvgExportOptions
            {
                TextAsOutlines = preferences.SvgTextAsOutlines,
                IncludeBackground = false,
                Region = bounds,
                OnlyElements = ids,
            });
        }
        catch (Exception)
        {
            // Other apps' renditions are best-effort; the Wheelhouse payload alone is enough to paste here.
        }
        var texts = elements.Select(e => e.Content).OfType<TextContent>().Select(t => t.Text).ToList();
        return new Contents(payload, png, svg, texts.Count > 0 ? string.Join("\n", texts) : null);
    }

    /// The elements as a transparent PNG at 2× (Copy as PNG), or null if they can't be rendered.
    public static byte[]? RenderPng(IReadOnlyList<Element> elements, Design design) =>
        elements.Count == 0 ? null : RenderPng(design, Bounds(elements), elements.Select(e => e.Id).ToHashSet());

    static byte[]? RenderPng(Design design, RectD region, IReadOnlySet<Guid> ids)
    {
        try
        {
            using var image = Renderer.MakeImage(design, region, scale: 2, transparent: true, onlyElements: ids);
            return image is null ? null : ImageImport.EncodePng(image);
        }
        catch (Exception)
        {
            return null; // best-effort, as above
        }
    }

    /// Where the elements draw: their boxes, and a frame's outside border and tape too.
    static RectD Bounds(IEnumerable<Element> elements) =>
        elements.Aggregate(RectD.Null, (bounds, e) => bounds.Union(e.Kind == ElementKind.Frame ? Renderer.DrawnBounds(e) : e.BoundingBox));

    /// JSON <c>{"elements": [...], "assets": {"UUID": "base64"}}</c> holding the elements and the image
    /// and mask data they reference (the same shape as the Mac version's payload).
    public static byte[] EncodePayload(IReadOnlyList<Element> elements, Design design)
    {
        var assets = new JsonObject();
        foreach (var element in elements)
        {
            // Images and the photos in frames.
            foreach (var assetId in Design.AssetIds(element))
            {
                if (design.Assets.TryGetValue(assetId, out var data)) assets[DesignJson.GuidString(assetId)] = Convert.ToBase64String(data);
            }
        }
        var root = new JsonObject
        {
            ["assets"] = assets,
            ["elements"] = new JsonArray(elements.Select(e => (JsonNode)DesignJson.WriteElement(e)).ToArray()),
        };
        return DesignJson.ToJsonBytes(root);
    }

    /// Reads a payload written by <see cref="EncodePayload"/>; null if it is damaged.
    public static (List<Element> Elements, Dictionary<Guid, byte[]> Assets)? DecodePayload(byte[] data)
    {
        try
        {
            if (JsonNode.Parse(data) is not JsonObject root || root["elements"] is not JsonArray array) return null;
            var elements = array.Select(n => DesignJson.ReadElement(n!.AsObject())).ToList();
            var assets = new Dictionary<Guid, byte[]>();
            if (root["assets"] is JsonObject map)
            {
                foreach (var (key, value) in map)
                {
                    if (Guid.TryParse(key, out var id) && value?.GetValue<string>() is { } base64)
                    {
                        assets[id] = Convert.FromBase64String(base64);
                    }
                }
            }
            return (elements, assets);
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or DesignFormatException
                                       or KeyNotFoundException or NullReferenceException or ArgumentException)
        {
            return null;
        }
    }

    public static bool CanPaste(IPasteboard pasteboard) =>
        pasteboard.HasElements || pasteboard.HasFiles || pasteboard.HasSvg || pasteboard.HasImage || pasteboard.HasText;

    /// Pastes into the model, centred on <paramref name="at"/> when given (drops). Returns false if
    /// there was nothing usable. Order of preference: Wheelhouse elements, files, SVG, SVG markup in
    /// text, images, then plain text (as a body-text box).
    public static bool Paste(EditorModel model, IPasteboard pasteboard, PointD? at = null)
    {
        if (pasteboard.ElementsData() is { } data && DecodePayload(data) is { } payload)
        {
            var elements = payload.Elements.Select(element =>
            {
                var copy = element.Copy();
                copy.Id = Guid.NewGuid();
                return copy;
            }).ToList();
            var bounds = Bounds(elements);
            if (at is { } point)
            {
                elements = elements.Select(e => ElementTransforms.Offset(e, point.X - bounds.MidX, point.Y - bounds.MidY)).ToList();
            }
            else if (model.Design.Elements.Any(e => payload.Elements.Any(p => p.Frame == e.Frame)))
            {
                // Pasting over the originals: offset so the copy is visible.
                elements = elements.Select(e => ElementTransforms.Offset(e, 20, 20)).ToList();
            }
            model.Add(elements, payload.Assets, "Paste");
            return true;
        }
        if (pasteboard.FilePaths() is { Count: > 0 } paths)
        {
            model.ImportFiles(paths, at);
            return true;
        }
        if (pasteboard.SvgData() is { } svg)
        {
            model.ImportData(svg, "Pasted SVG", at);
            return true;
        }
        var text = pasteboard.Text();
        if (text is not null && text.Contains("<svg", StringComparison.Ordinal))
        {
            model.ImportData(Encoding.UTF8.GetBytes(text), "Pasted SVG", at);
            return true;
        }
        if (pasteboard.ImageData() is { } image)
        {
            model.ImportData(image, "Pasted Image", at);
            return true;
        }
        if (!string.IsNullOrEmpty(text))
        {
            var body = TextPreset.All[2];
            var content = (TextContent)body.Content.Copy();
            content.Text = text;
            model.AddText(new TextPreset("paste", "", content), at, edit: false);
            return true;
        }
        return false;
    }
}

/// Encodes sidebar drags (shapes, text styles, frames) as strings the canvas understands.
public static class DragPayload
{
    public const string Prefix = "wheelhouse-item:";

    public static string Shape(ShapeKind kind) => $"{Prefix}shape:{DesignJson.ShapeKindRaw(kind)}";
    public static string Text(string presetId) => $"{Prefix}text:{presetId}";
    public static string Frame(string presetId) => $"{Prefix}frame:{presetId}";

    public static bool IsPayload(string? value) => value?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    /// Adds the dragged item at <paramref name="point"/>. Returns false for anything unrecognised.
    public static bool Handle(string value, EditorModel model, PointD point)
    {
        if (!IsPayload(value)) return false;
        var parts = value[Prefix.Length..].Split(':', 2);
        if (parts.Length != 2) return false;
        switch (parts[0])
        {
            case "shape":
                if (DesignJson.ShapeKindFromRaw(parts[1]) is not { } kind) return false;
                model.AddShape(kind, point);
                return true;
            case "text":
                if (TextPreset.Find(parts[1]) is not { } preset) return false;
                model.AddText(preset, point, edit: false);
                return true;
            case "frame":
                if (FramePreset.Preset(parts[1]) is not { } frame) return false;
                model.AddFrame(frame, point);
                return true;
            default:
                return false;
        }
    }
}

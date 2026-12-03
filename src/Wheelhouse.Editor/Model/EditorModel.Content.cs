using Wheelhouse.Core;

namespace Wheelhouse.Editor;

// Editing operations behind the inspector and sidebar controls. In the Mac version these are
// closures inside the SwiftUI views; here they live on the model so the inspector, menus and
// tests share them. Undo names and coalescing keys are the Mac version's.
public sealed partial class EditorModel
{
    // MARK: - Position, size and rotation (values in design pixels)

    public void SetX(Guid id, double x) => Update(id, "Move", element =>
    {
        var frame = element.Frame;
        frame.X = x;
        element.Frame = frame;
    }, coalesce: "x");

    public void SetY(Guid id, double y) => Update(id, "Move", element =>
    {
        var frame = element.Frame;
        frame.Y = y;
        element.Frame = frame;
    }, coalesce: "y");

    /// Changes the width about the centre. Images and vectors keep their proportions; text only
    /// changes its wrapping width (its height follows the text).
    public void SetWidth(Guid id, double width) => Update(id, "Resize", element =>
    {
        double w = Math.Max(1, width);
        double factor = w / Math.Max(element.Frame.Width, 0.001);
        var center = element.Center;
        var frame = element.Frame;
        if (SelectionMath.KeepsAspect(element) && element.Kind != ElementKind.Text)
        {
            frame.Size = new SizeD(w, frame.Height * factor);
        }
        else
        {
            frame.Width = w;
        }
        element.Frame = frame;
        element.Center = center;
    }, coalesce: "w");

    /// Changes the height about the centre (not available for text, whose height follows its content).
    public void SetHeight(Guid id, double height)
    {
        if (_design.FindElement(id) is not { } current || current.Kind == ElementKind.Text) return;
        Update(id, "Resize", element =>
        {
            double h = Math.Max(1, height);
            double factor = h / Math.Max(element.Frame.Height, 0.001);
            var center = element.Center;
            var frame = element.Frame;
            if (SelectionMath.KeepsAspect(element)) frame.Size = new SizeD(frame.Width * factor, h);
            else frame.Height = h;
            element.Frame = frame;
            element.Center = center;
        }, coalesce: "h");
    }

    /// Whether resizing <paramref name="element"/> keeps its proportions.
    public static bool KeepsAspect(Element element) => SelectionMath.KeepsAspect(element);

    public void SetRotation(Guid id, double degrees) =>
        Update(id, "Rotate", element => element.Rotation = SelectionMath.NormalizedDegrees(degrees), coalesce: "rotation");

    // MARK: - Effects

    public void SetOpacity(Guid id, double opacity) =>
        Update(id, "Opacity", element => element.Opacity = Math.Clamp(opacity, 0, 1), coalesce: "opacity");

    public void SetSelectedOpacity(double opacity) =>
        UpdateSelected("Opacity", element => element.Opacity = Math.Clamp(opacity, 0, 1), coalesce: "opacity");

    /// Adds a soft drop shadow scaled to the element, or removes it.
    public void SetShadowEnabled(Guid id, bool on) => Update(id, on ? "Add Shadow" : "Remove Shadow", element =>
    {
        double scale = Math.Max(1, Math.Min(element.Frame.Width, element.Frame.Height) / 200);
        element.Shadow = on ? new Shadow { Blur = 12 * scale, OffsetY = 6 * scale } : null;
    });

    public void SetShadowColor(Guid id, RGBAColor color) =>
        Update(id, "Shadow Colour", element => { if (element.Shadow is { } s) s.Color = color; }, coalesce: "shadowColor");

    public void SetShadowBlur(Guid id, double blur) =>
        Update(id, "Shadow Blur", element => { if (element.Shadow is { } s) s.Blur = blur; }, coalesce: "shadowBlur");

    public void SetShadowOffsetX(Guid id, double offset) =>
        Update(id, "Shadow Offset", element => { if (element.Shadow is { } s) s.OffsetX = offset; }, coalesce: "shadowX");

    public void SetShadowOffsetY(Guid id, double offset) =>
        Update(id, "Shadow Offset", element => { if (element.Shadow is { } s) s.OffsetY = offset; }, coalesce: "shadowY");

    // MARK: - Text

    /// Changes a text element's content. Editing the text itself also renames the layer after it.
    public void UpdateText(Guid id, string actionName, Action<TextContent> change, string? coalesce = null) =>
        Update(id, actionName, element =>
        {
            if (element.Content is not TextContent text) return;
            change(text);
            if (actionName == "Edit Text") element.Name = text.DefaultName;
        }, coalesce);

    /// Changes the text of every selected text element.
    public void UpdateSelectedText(string actionName, Action<TextContent> change, string? coalesce = null) =>
        UpdateSelected(actionName, element =>
        {
            if (element.Content is TextContent text) change(text);
        }, coalesce);

    public void SetText(Guid id, string text) => UpdateText(id, "Edit Text", t => t.Text = text, coalesce: "text");

    /// Switches to another font family, keeping the weight and slant as closely as the family allows.
    public void SetFontFamily(Guid id, string family)
    {
        if (_design.FindElement(id)?.Content is not TextContent current) return;
        var postScriptName = ResolveFace(current, family);
        Preferences.NoteFontUsed(family);
        UpdateText(id, "Font", t =>
        {
            t.FontFamily = family;
            t.PostScriptName = postScriptName;
        });
    }

    /// <see cref="SetFontFamily"/> for every selected text element.
    public void SetSelectedFontFamily(string family)
    {
        Preferences.NoteFontUsed(family);
        var faces = SelectedElements
            .Where(e => e.Content is TextContent)
            .ToDictionary(e => e.Id, e => ResolveFace((TextContent)e.Content, family));
        UpdateSelected("Font", element =>
        {
            if (element.Content is not TextContent text || !faces.TryGetValue(element.Id, out var face)) return;
            text.FontFamily = family;
            text.PostScriptName = face;
        });
    }

    string ResolveFace(TextContent current, string family)
    {
        var traits = Services.TextMetrics.Traits(current);
        return Services.TextMetrics.PostScriptName(family, traits.Weight, traits.Italic) ?? family;
    }

    /// Picks a specific face (style) of the current family by PostScript name.
    public void SetFontFace(Guid id, string postScriptName) => UpdateText(id, "Font Style", t => t.PostScriptName = postScriptName);

    /// Sets the font size; <paramref name="coalesce"/> merges repeated changes (typing, steppers).
    public void SetFontSize(Guid id, double size, bool coalesce = true) =>
        UpdateText(id, "Font Size", t => t.FontSize = Math.Clamp(size, 1, MaximumFontSize), coalesce ? "fontSize" : null);

    /// Toggles bold. Shows a toast when the family has no bold face.
    public void ToggleBold(Guid id) => ToggleTrait([id], bold: true);

    /// Toggles italic. Shows a toast when the family has no italic face.
    public void ToggleItalic(Guid id) => ToggleTrait([id], bold: false);

    /// Whether a text element is drawn with a bold / italic face.
    public FontFaceTraits FaceTraits(TextContent text) => Services.TextMetrics.Traits(text);

    /// Bold (or italic) on for every text in <paramref name="ids"/>, or off when they all have it,
    /// switching each to its family's matching face. Families without one keep their face, and a
    /// toast says so.
    void ToggleTrait(IReadOnlyCollection<Guid> ids, bool bold)
    {
        var texts = ids.Select(id => _design.FindElement(id)).OfType<Element>()
            .Where(e => e.Content is TextContent)
            .Select(e => (e.Id, Text: (TextContent)e.Content))
            .ToList();
        if (texts.Count == 0) return;
        bool Has(TextContent text)
        {
            var traits = Services.TextMetrics.Traits(text);
            return bold ? traits.IsBold : traits.Italic;
        }
        bool on = !texts.All(t => Has(t.Text));
        var faces = new Dictionary<Guid, string>();
        string? missing = null;
        foreach (var (id, text) in texts)
        {
            if (Has(text) == on) continue;
            var traits = Services.TextMetrics.Traits(text);
            int weight = bold ? (on ? 700 : 400) : traits.Weight;
            bool italic = bold ? traits.Italic : on;
            var face = Services.TextMetrics.PostScriptName(text.FontFamily, weight, italic);
            if (face is not null && face != text.PostScriptName && Has(WithFace(text, face)) == on) faces[id] = face;
            else missing ??= text.FontFamily;
        }
        if (missing is not null) ShowToast($"{missing} has no {(bold ? "bold" : "italic")} style");
        if (faces.Count == 0) return;
        Perform(bold ? "Bold" : "Italic", design =>
        {
            foreach (var element in design.Elements)
            {
                if (faces.TryGetValue(element.Id, out var face) && element.Content is TextContent text) text.PostScriptName = face;
            }
        });
    }

    static TextContent WithFace(TextContent text, string postScriptName)
    {
        var copy = (TextContent)text.Copy();
        copy.PostScriptName = postScriptName;
        return copy;
    }

    public void ToggleUnderline(Guid id) => UpdateText(id, "Underline", t => t.Underline = !t.Underline);
    public void ToggleStrikethrough(Guid id) => UpdateText(id, "Strikethrough", t => t.Strikethrough = !t.Strikethrough);
    public void ToggleUppercase(Guid id) => UpdateText(id, "All Caps", t => t.Uppercase = !t.Uppercase);
    public void SetTextAlignment(Guid id, TextAlignment alignment) => UpdateText(id, "Alignment", t => t.Alignment = alignment);

    public void SetTextColor(Guid id, RGBAColor color) => UpdateText(id, "Text Colour", t => t.Color = color, coalesce: "textColor");

    public void SetSelectedTextColor(RGBAColor color) =>
        UpdateSelectedText("Text Colour", t => t.Color = color, coalesce: "textColor");

    public void SetLetterSpacing(Guid id, double spacing) => UpdateText(id, "Letter Spacing", t => t.LetterSpacing = spacing, coalesce: "kern");

    public void SetLineHeight(Guid id, double lineHeight) => UpdateText(id, "Line Height", t => t.LineHeight = lineHeight, coalesce: "lineHeight");

    /// Adds a white outline sized to the text, or removes it.
    public void SetTextOutlineEnabled(Guid id, bool on) => UpdateText(id, on ? "Add Outline" : "Remove Outline", t =>
        t.Outline = on ? new Stroke(RGBAColor.White, Math.Max(1, Rounded(t.FontSize / 24)), join: StrokeJoin.Round) : null);

    public void SetTextOutlineColor(Guid id, RGBAColor color) =>
        UpdateText(id, "Outline Colour", t => { if (t.Outline is { } o) o.Color = color; }, coalesce: "outlineColor");

    public void SetTextOutlineWidth(Guid id, double width) =>
        UpdateText(id, "Outline Width", t => { if (t.Outline is { } o) o.Width = width; }, coalesce: "outlineWidth");

    // MARK: - Shapes

    public void UpdateShape(Guid id, string actionName, Action<ShapeContent> change, string? coalesce = null) =>
        Update(id, actionName, element => { if (element.Content is ShapeContent shape) change(shape); }, coalesce);

    /// Changes the shape type; lines and arrows get a stroke if they had none.
    public void SetShapeKind(Guid id, ShapeKind kind) => UpdateShape(id, "Change Shape", s =>
    {
        s.ShapeKind = kind;
        if (kind.IsOpen() && s.Stroke is null) s.Stroke = new Stroke(s.Fill ?? RGBAColor.Black, 6, cap: StrokeCap.Round);
    });

    public void SetShapeCornerRadius(Guid id, double radius) => UpdateShape(id, "Corner Radius", s => s.CornerRadius = radius, coalesce: "radius");
    public void SetShapeSides(Guid id, int sides) => UpdateShape(id, "Sides", s => s.Sides = Math.Clamp(sides, 3, 24));
    public void SetStarInnerRadius(Guid id, double fraction) => UpdateShape(id, "Star Depth", s => s.InnerRadius = fraction, coalesce: "inner");

    /// Turns the fill on (brand blue) or off.
    public void SetShapeFillEnabled(Guid id, bool on) => UpdateShape(id, on ? "Add Fill" : "Remove Fill", s => s.Fill = on ? RGBAColor.BrandBlue : null);
    public void SetShapeFill(Guid id, RGBAColor color) => UpdateShape(id, "Fill Colour", s => s.Fill = color, coalesce: "fill");

    /// Turns the border on (black, 4 px) or off.
    public void SetShapeBorderEnabled(Guid id, bool on) =>
        UpdateShape(id, on ? "Add Border" : "Remove Border", s => s.Stroke = on ? new Stroke(RGBAColor.Black, 4) : null);

    public void SetShapeStrokeColor(Guid id, RGBAColor color) =>
        UpdateShape(id, "Line Colour", s => { if (s.Stroke is { } st) st.Color = color; }, coalesce: "strokeColor");
    public void SetShapeStrokeWidth(Guid id, double width) =>
        UpdateShape(id, "Line Thickness", s => { if (s.Stroke is { } st) st.Width = width; }, coalesce: "strokeWidth");
    public void SetShapeStrokeDash(Guid id, StrokeDash dash) =>
        UpdateShape(id, "Line Style", s => { if (s.Stroke is { } st) st.Dash = dash; });
    public void SetShapeStrokeCap(Guid id, StrokeCap cap) =>
        UpdateShape(id, "Line Ends", s => { if (s.Stroke is { } st) st.Cap = cap; });
    public void SetShapeStrokeJoin(Guid id, StrokeJoin join) =>
        UpdateShape(id, "Border Corners", s => { if (s.Stroke is { } st) st.Join = join; });

    // MARK: - Images

    public void UpdateImage(Guid id, string actionName, Action<ImageContent> change, string? coalesce = null) =>
        Update(id, actionName, element => { if (element.Content is ImageContent image) change(image); }, coalesce);

    public void SetImageCornerRadius(Guid id, double radius) => UpdateImage(id, "Corner Radius", i => i.CornerRadius = radius, coalesce: "radius");

    /// Changes the visible part of the image (unit coordinates) while keeping the image's scale and
    /// position on the canvas (ignoring rotation for the origin shift).
    public void SetCrop(Guid id, RectD crop) => Update(id, "Crop", element =>
    {
        if (element.Content is not ImageContent image) return;
        var old = image.Crop;
        double fullWidth = element.Frame.Width / old.Width, fullHeight = element.Frame.Height / old.Height;
        double originX = element.Frame.MinX - old.MinX * fullWidth, originY = element.Frame.MinY - old.MinY * fullHeight;
        element.Frame = new RectD(originX + crop.MinX * fullWidth, originY + crop.MinY * fullHeight,
                                  crop.Width * fullWidth, crop.Height * fullHeight);
        image.Crop = crop;
    }, coalesce: "crop");

    /// The amount cropped from one edge (0…1), as the inspector's crop sliders show it.
    public static double CropAmount(RectD crop, CropEdge edge) => edge switch
    {
        CropEdge.Left => crop.MinX,
        CropEdge.Right => 1 - crop.MaxX,
        CropEdge.Top => crop.MinY,
        _ => 1 - crop.MaxY,
    };

    /// <paramref name="crop"/> with one edge moved to crop <paramref name="amount"/> (0…0.9), always
    /// leaving at least 5% of the image visible.
    public static RectD CropWithEdge(RectD crop, CropEdge edge, double amount)
    {
        var r = crop;
        switch (edge)
        {
            case CropEdge.Left: r = new RectD(amount, r.MinY, Math.Max(0.05, r.MaxX - amount), r.Height); break;
            case CropEdge.Right: r.Width = Math.Max(0.05, 1 - amount - r.MinX); break;
            case CropEdge.Top: r = new RectD(r.MinX, amount, r.Width, Math.Max(0.05, r.MaxY - amount)); break;
            case CropEdge.Bottom: r.Height = Math.Max(0.05, 1 - amount - r.MinY); break;
        }
        return r;
    }

    /// Crops one edge of an image (the inspector's crop sliders).
    public void SetCropEdge(Guid id, CropEdge edge, double amount)
    {
        if (_design.FindElement(id)?.Content is not ImageContent image) return;
        SetCrop(id, CropWithEdge(image.Crop, edge, Math.Clamp(amount, 0, 0.9)));
    }

    // MARK: - Vectors (SVG artwork and logos)

    public void UpdateVector(Guid id, string actionName, Action<VectorContent> change, string? coalesce = null) =>
        Update(id, actionName, element => { if (element.Content is VectorContent vector) change(vector); }, coalesce);

    /// Replaces one colour of the artwork everywhere it is used.
    public void RecolorVector(Guid id, RGBAColor old, RGBAColor replacement) =>
        UpdateVector(id, "Recolour", v => v.ReplaceColor(old, replacement), coalesce: $"recolor-{old.SwatchKey}");

    /// Makes the artwork a single colour (for engraving, vinyl or stamps). White counters stay white
    /// so the artwork still reads.
    public void MakeVectorSingleColor(Guid id, RGBAColor color) => UpdateVector(id, "One Colour", v =>
    {
        foreach (var path in v.Paths)
        {
            if (path.Fill is { } fill && fill.Luminance < 0.95) path.Fill = color.WithAlpha(fill.Alpha);
            if (path.Stroke is { } stroke) stroke.Color = color;
        }
    });

    /// Adds a black outline to every path (width relative to the artwork), or removes all outlines.
    public void SetVectorOutlineEnabled(Guid id, bool on) => UpdateVector(id, on ? "Add Outline" : "Remove Outline", v =>
    {
        double width = Math.Max(v.ViewBox.Width, v.ViewBox.Height) / 250;
        foreach (var path in v.Paths) path.Stroke = on ? new Stroke(RGBAColor.Black, width, join: StrokeJoin.Round) : null;
    });

    public void SetVectorOutlineWidth(Guid id, double width) => UpdateVector(id, "Outline Width", v =>
    {
        foreach (var path in v.Paths)
        {
            if (path.Stroke is { } stroke) stroke.Width = width;
        }
    }, coalesce: "vstroke");

    /// How the inspector names one of the artwork's colours.
    public static string VectorColorLabel(VectorContent vector, RGBAColor color)
    {
        if (color.SwatchKey == RGBAColor.BrandBlue.SwatchKey) return "Brand blue";
        if (color.SwatchKey == RGBAColor.BrandOrange.SwatchKey) return "Brand orange";
        return vector.Paths.Any(p => p.Fill?.SwatchKey == color.SwatchKey) ? "Fill" : "Outline";
    }

    // MARK: - Brand colours

    /// Applies a swatch to whatever is selected in the most useful way: text colour, shape fill (or
    /// line colour), the artwork's main colour, or a frame's mat, border or fill. With nothing
    /// selected it sets the background.
    public void ApplySwatch(RGBAColor color)
    {
        if (_selection.Count == 0)
        {
            SetBackground(color);
            return;
        }
        UpdateSelected("Apply Colour", element =>
        {
            switch (element.Content)
            {
                case TextContent text:
                    text.Color = color;
                    break;
                case ShapeContent shape:
                    if (shape.ShapeKind.IsOpen())
                    {
                        if (shape.Stroke is { } stroke) stroke.Color = color;
                    }
                    else
                    {
                        shape.Fill = color;
                    }
                    break;
                case VectorContent vector:
                    // Recolour the main (most used) colour.
                    var colors = vector.Colors;
                    var main = colors.FirstOrDefault(c => c.SwatchKey != RGBAColor.Black.SwatchKey, colors.FirstOrDefault());
                    if (colors.Count > 0) vector.ReplaceColor(main, color);
                    break;
                case FrameContent frame:
                    // The most visible colour: the mat, else the border, else the fill.
                    if (frame.Mat is { } mat) mat.Color = color;
                    else if (frame.Border is { } border) border.Color = color;
                    else frame.Fill = color;
                    break;
            }
        });
    }
}

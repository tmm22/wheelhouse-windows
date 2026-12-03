using System.Text.Json;
using System.Text.Json.Nodes;

namespace Wheelhouse.Core;

/// Reads and writes the <c>.wheelhouse</c> JSON format, byte-compatible with the Mac version's
/// Swift <c>Codable</c> output (JSONEncoder with sorted keys and base64 data):
/// <list type="bullet">
/// <item>sizes are <c>[w, h]</c>, points <c>[x, y]</c>, rectangles <c>[[x, y], [w, h]]</c></item>
/// <item>UUIDs are upper-case strings; dates are seconds since 2001-01-01 UTC (Swift's reference date)</item>
/// <item>optional values are omitted when absent; missing keys take the Mac version's defaults</item>
/// <item>element content is <c>{"type": "text", "text": {…}}</c> (likewise shape/image/vector/frame)</item>
/// </list>
public static class DesignJson
{
    static readonly DateTimeOffset ReferenceDate = new(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);

    // MARK: - Encoding

    public static byte[] Encode(Design design)
    {
        var copy = design.Copy();
        copy.PruneUnusedAssets();
        return ToJsonBytes(WriteDesign(copy));
    }

    /// Serialises any node compactly (no indentation), like Swift's JSONEncoder.
    public static byte[] ToJsonBytes(JsonNode node)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            node.WriteTo(writer);
        }
        return stream.ToArray();
    }

    /// Builds an object with keys in sorted (ordinal) order, skipping null values.
    static JsonObject Obj(params (string Key, JsonNode? Value)[] properties)
    {
        var obj = new JsonObject();
        foreach (var (key, value) in properties.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (value is not null) obj[key] = value;
        }
        return obj;
    }

    static JsonNode Num(double v) => JsonValue.Create(double.IsFinite(v) ? v : 0)!;
    static JsonNode Bool(bool v) => JsonValue.Create(v)!;
    static JsonNode Str(string v) => JsonValue.Create(v)!;
    public static string GuidString(Guid id) => id.ToString("D").ToUpperInvariant();

    public static JsonNode WriteSize(SizeD s) => new JsonArray(Num(s.Width), Num(s.Height));
    public static JsonNode WritePoint(PointD p) => new JsonArray(Num(p.X), Num(p.Y));
    public static JsonNode WriteRect(RectD r) =>
        new JsonArray(new JsonArray(Num(r.X), Num(r.Y)), new JsonArray(Num(r.Width), Num(r.Height)));

    public static JsonNode WriteColor(RGBAColor c) =>
        Obj(("alpha", Num(c.Alpha)), ("blue", Num(c.Blue)), ("green", Num(c.Green)), ("red", Num(c.Red)));

    static JsonNode? WriteColor(RGBAColor? c) => c is { } color ? WriteColor(color) : null;

    public static JsonObject WriteDesign(Design d)
    {
        var assets = new JsonObject();
        foreach (var (id, bytes) in d.Assets.OrderBy(a => GuidString(a.Key), StringComparer.Ordinal))
        {
            assets[GuidString(id)] = Str(Convert.ToBase64String(bytes));
        }
        return Obj(
            ("formatVersion", Num(d.FormatVersion)),
            ("size", WriteSize(d.Size)),
            ("background", WriteColor(d.Background)),
            ("elements", new JsonArray(d.Elements.Select(e => (JsonNode)WriteElement(e)).ToArray())),
            ("assets", assets),
            ("unit", Str(d.Unit.Symbol())),
            ("palette", new JsonArray(d.Palette.Select(WriteColor).ToArray())));
    }

    public static JsonObject WriteElement(Element e) => Obj(
        ("id", Str(GuidString(e.Id))),
        ("name", Str(e.Name)),
        ("frame", WriteRect(e.Frame)),
        ("rotation", Num(e.Rotation)),
        ("flipX", Bool(e.FlipX)),
        ("flipY", Bool(e.FlipY)),
        ("opacity", Num(e.Opacity)),
        ("isLocked", Bool(e.IsLocked)),
        ("isHidden", Bool(e.IsHidden)),
        ("shadow", e.Shadow is { } s ? WriteShadow(s) : null),
        ("content", WriteContent(e.Content)));

    public static JsonObject WriteContent(ElementContent content) => content switch
    {
        TextContent t => Obj(("type", Str("text")), ("text", WriteText(t))),
        ShapeContent s => Obj(("type", Str("shape")), ("shape", WriteShape(s))),
        ImageContent i => Obj(("type", Str("image")), ("image", WriteImage(i))),
        VectorContent v => Obj(("type", Str("vector")), ("vector", WriteVector(v))),
        FrameContent f => Obj(("type", Str("frame")), ("frame", WriteFrame(f))),
        _ => throw new ArgumentException("Unknown element content"),
    };

    static JsonNode WriteStroke(Stroke s) => Obj(
        ("color", WriteColor(s.Color)),
        ("width", Num(s.Width)),
        ("dash", Str(s.Dash switch { StrokeDash.Dashed => "dashed", StrokeDash.Dotted => "dotted", _ => "solid" })),
        ("join", Str(s.Join switch { StrokeJoin.Round => "round", StrokeJoin.Bevel => "bevel", _ => "miter" })),
        ("cap", Str(s.Cap switch { StrokeCap.Round => "round", StrokeCap.Square => "square", _ => "butt" })));

    static JsonNode WriteShadow(Shadow s) => Obj(
        ("color", WriteColor(s.Color)), ("blur", Num(s.Blur)), ("offsetX", Num(s.OffsetX)), ("offsetY", Num(s.OffsetY)));

    static JsonNode WriteText(TextContent t) => Obj(
        ("text", Str(t.Text)),
        ("fontFamily", Str(t.FontFamily)),
        ("postScriptName", Str(t.PostScriptName)),
        ("fontSize", Num(t.FontSize)),
        ("color", WriteColor(t.Color)),
        ("alignment", Str(t.Alignment switch
        {
            TextAlignment.Center => "center",
            TextAlignment.Right => "right",
            TextAlignment.Justified => "justified",
            _ => "left",
        })),
        ("letterSpacing", Num(t.LetterSpacing)),
        ("lineHeight", Num(t.LineHeight)),
        ("uppercase", Bool(t.Uppercase)),
        ("underline", Bool(t.Underline)),
        ("strikethrough", Bool(t.Strikethrough)),
        ("outline", t.Outline is { } o ? WriteStroke(o) : null),
        ("effect", t.Effect is { } e ? WriteEffect(e) : null),
        ("gradient", t.Gradient is { } g ? WriteGradient(g) : null),
        ("curve", Num(t.Curve)));

    /// Every number is written whichever style uses it (as the Mac's Codable does); colours only when set.
    static JsonNode WriteEffect(TextEffect e) => Obj(
        ("style", Str(e.Style.Raw())),
        ("offset", Num(e.Offset)),
        ("direction", Num(e.Direction)),
        ("blur", Num(e.Blur)),
        ("transparency", Num(e.Transparency)),
        ("intensity", Num(e.Intensity)),
        ("thickness", Num(e.Thickness)),
        ("roundness", Num(e.Roundness)),
        ("spread", Num(e.Spread)),
        ("color", WriteColor(e.Color)),
        ("secondColor", WriteColor(e.SecondColor)));

    static JsonNode WriteGradient(TextGradient g) => Obj(
        ("colors", new JsonArray(g.Colors.Select(WriteColor).ToArray())),
        ("angle", Num(g.Angle)));

    static readonly (ShapeKind Kind, string Raw)[] ShapeKindNames =
    [
        (ShapeKind.Rectangle, "rectangle"), (ShapeKind.Ellipse, "ellipse"), (ShapeKind.Triangle, "triangle"),
        (ShapeKind.Polygon, "polygon"), (ShapeKind.Star, "star"), (ShapeKind.Line, "line"),
        (ShapeKind.Arrow, "arrow"), (ShapeKind.Heart, "heart"), (ShapeKind.SpeechBubble, "speechBubble"),
    ];

    public static string ShapeKindRaw(ShapeKind kind) => ShapeKindNames.First(n => n.Kind == kind).Raw;
    public static ShapeKind? ShapeKindFromRaw(string raw)
    {
        foreach (var (kind, name) in ShapeKindNames) if (name == raw) return kind;
        return null;
    }

    static JsonNode WriteShape(ShapeContent s) => Obj(
        ("kind", Str(ShapeKindRaw(s.ShapeKind))),
        ("fill", WriteColor(s.Fill)),
        ("stroke", s.Stroke is { } st ? WriteStroke(st) : null),
        ("cornerRadius", Num(s.CornerRadius)),
        ("sides", Num(s.Sides)),
        ("innerRadius", Num(s.InnerRadius)));

    static JsonNode WriteImage(ImageContent i) => Obj(
        ("assetID", Str(GuidString(i.AssetId))),
        ("maskAssetID", i.MaskAssetId is { } m ? Str(GuidString(m)) : null),
        ("pixelSize", WriteSize(i.PixelSize)),
        ("crop", WriteRect(i.Crop)),
        ("cornerRadius", Num(i.CornerRadius)));

    static JsonNode WriteVector(VectorContent v) => Obj(
        ("paths", new JsonArray(v.Paths.Select(p => (JsonNode)Obj(
            ("data", Str(p.Data.SvgString(precision: null))),
            ("fill", WriteColor(p.Fill)),
            ("fillRule", Str(p.FillRule == FillRule.EvenOdd ? "evenodd" : "nonzero")),
            ("stroke", p.Stroke is { } s ? WriteStroke(s) : null),
            ("opacity", Num(p.Opacity)))).ToArray())),
        ("viewBox", WriteRect(v.ViewBox)),
        ("source", v.Source is { } src ? Obj(
            ("path", Str(src.Path)),
            ("modified", src.Modified is { } m ? Num((m - ReferenceDate).TotalSeconds) : null)) : null));

    // Frames: every setting is written (as Swift's synthesised Codable does), optional parts only when present.

    static JsonNode WriteFrame(FrameContent f) => Obj(
        ("shape", WriteFrameShape(f.Shape)),
        ("photo", f.Photo is { } p ? WriteFramePhoto(p) : null),
        ("fill", WriteColor(f.Fill)),
        ("border", f.Border is { } b ? Obj(
            ("color", WriteColor(b.Color)),
            ("width", Num(b.Width)),
            ("position", Str(FrameRaw.Of(b.Position))),
            ("style", Str(FrameRaw.Of(b.Style)))) : null),
        ("mat", f.Mat is { } m ? Obj(
            ("color", WriteColor(m.Color)),
            ("margin", Num(m.Margin)),
            ("bottom", Num(m.Bottom)),
            ("window", m.Window is { } w ? WriteFrameShape(w) : null),
            ("liner", WriteColor(m.Liner)),
            ("caption", m.Caption is { } c ? Obj(
                ("text", Str(c.Text)),
                ("fontFamily", Str(c.FontFamily)),
                ("postScriptName", Str(c.PostScriptName)),
                ("color", WriteColor(c.Color)),
                ("size", Num(c.Size))) : null)) : null),
        ("vignette", Num(f.Vignette)),
        ("accent", f.Accent is { } a ? Obj(("style", Str(FrameRaw.Of(a.Style))), ("color", WriteColor(a.Color))) : null));

    static JsonNode WriteFrameShape(FrameShape s) => Obj(
        ("kind", Str(s.Kind.Raw())),
        ("roundness", Num(s.Roundness)),
        ("count", Num(s.Count)),
        ("rows", Num(s.Rows)),
        ("depth", Num(s.Depth)),
        ("angle", Num(s.Angle)),
        ("seed", Num(s.Seed)),
        ("corners", Str(FrameRaw.Of(s.Corners))),
        ("text", s.Text is { } t ? Str(t) : null),
        ("fontFamily", s.FontFamily is { } ff ? Str(ff) : null),
        ("postScriptName", s.PostScriptName is { } ps ? Str(ps) : null),
        ("path", s.Path is { } path ? Str(path.SvgString(precision: null)) : null),
        ("fillRule", Str(s.FillRule == FillRule.EvenOdd ? "evenodd" : "nonzero")));

    static JsonNode WriteFramePhoto(FramePhoto p) => Obj(
        ("assetID", Str(GuidString(p.AssetId))),
        ("maskAssetID", p.MaskAssetId is { } m ? Str(GuidString(m)) : null),
        ("pixelSize", WriteSize(p.PixelSize)),
        ("fit", Str(FrameRaw.Of(p.Fit))),
        ("zoom", Num(p.Zoom)),
        ("focusX", Num(p.FocusX)),
        ("focusY", Num(p.FocusY)),
        ("flipX", Bool(p.FlipX)),
        ("flipY", Bool(p.FlipY)),
        ("quarterTurns", Num(p.QuarterTurns)));

    // MARK: - Decoding

    public static Design Decode(byte[] data)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(data, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = false });
        }
        catch (JsonException ex)
        {
            throw Damaged(ex);
        }
        if (root is not JsonObject obj) throw Damaged();
        try
        {
            var design = ReadDesign(obj);
            if (design.FormatVersion > Design.CurrentFormatVersion) throw DesignFormatException.NewerFormat(design.FormatVersion);
            return design;
        }
        catch (DesignFormatException) { throw; }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or JsonException or KeyNotFoundException or ArgumentException or NullReferenceException)
        {
            throw Damaged(ex);
        }
    }

    static DesignFormatException Damaged(Exception? inner = null) =>
        new("The file is damaged or isn't a Wheelhouse design.", inner);

    static JsonNode Req(JsonObject o, string key) => o[key] ?? throw new KeyNotFoundException($"Missing \"{key}\"");
    static double ReadNum(JsonNode n) => n.GetValue<double>();
    static double Num(JsonObject o, string key, double fallback) => o[key] is { } n ? ReadNum(n) : fallback;
    static bool Bool(JsonObject o, string key, bool fallback) => o[key] is { } n ? n.GetValue<bool>() : fallback;
    static string? Str(JsonObject o, string key) => o[key]?.GetValue<string>();

    public static SizeD ReadSize(JsonNode n)
    {
        var a = n.AsArray();
        return new SizeD(ReadNum(a[0]!), ReadNum(a[1]!));
    }

    public static PointD ReadPoint(JsonNode n)
    {
        var a = n.AsArray();
        return new PointD(ReadNum(a[0]!), ReadNum(a[1]!));
    }

    public static RectD ReadRect(JsonNode n)
    {
        var a = n.AsArray();
        var origin = ReadPoint(a[0]!);
        var size = ReadSize(a[1]!);
        return new RectD(origin, size);
    }

    public static RGBAColor ReadColor(JsonNode n)
    {
        var o = n.AsObject();
        return new RGBAColor(ReadNum(Req(o, "red")), ReadNum(Req(o, "green")), ReadNum(Req(o, "blue")), Num(o, "alpha", 1));
    }

    static RGBAColor? OptColor(JsonObject o, string key) => o[key] is { } n ? ReadColor(n) : null;

    public static Design ReadDesign(JsonObject o)
    {
        var design = new Design
        {
            FormatVersion = (int)Num(o, "formatVersion", 1),
            Size = ReadSize(Req(o, "size")),
            Background = OptColor(o, "background"),
            Unit = Str(o, "unit") is { } u ? MeasurementUnitExtensions.FromSymbol(u) ?? throw new FormatException($"Unknown unit {u}") : MeasurementUnit.Px,
        };
        if (o["elements"] is JsonArray elements)
        {
            foreach (var e in elements) design.Elements.Add(ReadElement(e!.AsObject()));
        }
        if (o["assets"] is JsonObject assets)
        {
            foreach (var (key, value) in assets)
            {
                if (Guid.TryParse(key, out var id) && value is not null)
                    design.Assets[id] = Convert.FromBase64String(value.GetValue<string>());
            }
        }
        if (o["palette"] is JsonArray palette)
        {
            foreach (var c in palette) design.Palette.Add(ReadColor(c!));
        }
        return design;
    }

    public static Element ReadElement(JsonObject o)
    {
        var id = Guid.Parse(Req(o, "id").GetValue<string>());
        var content = ReadContent(Req(o, "content").AsObject());
        return new Element(ReadRect(Req(o, "frame")), content, Str(o, "name"), id)
        {
            Rotation = Num(o, "rotation", 0),
            FlipX = Bool(o, "flipX", false),
            FlipY = Bool(o, "flipY", false),
            Opacity = Num(o, "opacity", 1),
            IsLocked = Bool(o, "isLocked", false),
            IsHidden = Bool(o, "isHidden", false),
            Shadow = o["shadow"] is JsonObject s ? ReadShadow(s) : null,
        };
    }

    public static ElementContent ReadContent(JsonObject o)
    {
        var type = Req(o, "type").GetValue<string>();
        return type switch
        {
            "text" => ReadText(Req(o, "text").AsObject()),
            "shape" => ReadShape(Req(o, "shape").AsObject()),
            "image" => ReadImage(Req(o, "image").AsObject()),
            "vector" => ReadVector(Req(o, "vector").AsObject()),
            "frame" => ReadFrame(Req(o, "frame").AsObject()),
            _ => throw new FormatException($"Unknown element type {type}"),
        };
    }

    static Stroke ReadStroke(JsonObject o) => new()
    {
        Color = ReadColor(Req(o, "color")),
        Width = ReadNum(Req(o, "width")),
        Dash = Str(o, "dash") switch { "dashed" => StrokeDash.Dashed, "dotted" => StrokeDash.Dotted, _ => StrokeDash.Solid },
        Join = Str(o, "join") switch { "round" => StrokeJoin.Round, "bevel" => StrokeJoin.Bevel, _ => StrokeJoin.Miter },
        Cap = Str(o, "cap") switch { "round" => StrokeCap.Round, "square" => StrokeCap.Square, _ => StrokeCap.Butt },
    };

    static Shadow ReadShadow(JsonObject o)
    {
        var defaults = new Shadow();
        return new Shadow
        {
            Color = o["color"] is { } c ? ReadColor(c) : defaults.Color,
            Blur = Num(o, "blur", defaults.Blur),
            OffsetX = Num(o, "offsetX", defaults.OffsetX),
            OffsetY = Num(o, "offsetY", defaults.OffsetY),
        };
    }

    static TextContent ReadText(JsonObject o) => new()
    {
        Text = Req(o, "text").GetValue<string>(),
        FontFamily = Str(o, "fontFamily") ?? TextContent.DefaultFontFamily,
        PostScriptName = Str(o, "postScriptName") ?? TextContent.DefaultPostScriptName,
        FontSize = Num(o, "fontSize", 48),
        Color = OptColor(o, "color") ?? RGBAColor.Black,
        Alignment = Str(o, "alignment") switch
        {
            "center" => TextAlignment.Center,
            "right" => TextAlignment.Right,
            "justified" => TextAlignment.Justified,
            _ => TextAlignment.Left,
        },
        LetterSpacing = Num(o, "letterSpacing", 0),
        LineHeight = Num(o, "lineHeight", 1.15),
        Uppercase = Bool(o, "uppercase", false),
        Underline = Bool(o, "underline", false),
        Strikethrough = Bool(o, "strikethrough", false),
        Outline = o["outline"] is JsonObject s ? ReadStroke(s) : null,
        // An effect or gradient this version doesn't understand is dropped rather than failing the file.
        Effect = Tolerant(o["effect"], ReadEffect),
        Gradient = Tolerant(o["gradient"], ReadGradient) is { Colors.Count: >= 2 } gradient ? gradient : null,
        Curve = Math.Clamp(Num(o, "curve", 0), -100, 100),
    };

    /// Reads an optional part of the file, or null when it is missing or can't be read.
    static T? Tolerant<T>(JsonNode? node, Func<JsonObject, T> read) where T : class
    {
        if (node is not JsonObject obj) return null;
        try
        {
            return read(obj);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or JsonException or KeyNotFoundException or ArgumentException or NullReferenceException)
        {
            return null;
        }
    }

    /// Settings missing from the file get their defaults; every number is kept within its range.
    static TextEffect ReadEffect(JsonObject o)
    {
        var raw = Req(o, "style").GetValue<string>();
        var style = TextEffectStyleExtensions.FromRaw(raw) ?? throw new FormatException($"Unknown text effect {raw}");
        double Setting(string key, double fallback, TextEffectControl control) => control.Clamp(Num(o, key, fallback));
        return new TextEffect(style)
        {
            Offset = Setting("offset", 50, TextEffectControl.Offset),
            Direction = Setting("direction", -45, TextEffectControl.Direction),
            Blur = Setting("blur", 0, TextEffectControl.Blur),
            Transparency = Setting("transparency", 0, TextEffectControl.Transparency),
            Intensity = Setting("intensity", 50, TextEffectControl.Intensity),
            Thickness = Setting("thickness", 50, TextEffectControl.Thickness),
            Roundness = Setting("roundness", 50, TextEffectControl.Roundness),
            Spread = Setting("spread", 50, TextEffectControl.Spread),
            Color = OptColor(o, "color"),
            SecondColor = OptColor(o, "secondColor"),
        };
    }

    /// Up to five colours (more are dropped); at least two are needed, which the caller checks.
    static TextGradient ReadGradient(JsonObject o) => new(
        Req(o, "colors").AsArray().Select(c => ReadColor(c!)).ToList().Take(TextGradient.MaximumColors),
        Num(o, "angle", 0));

    static ShapeContent ReadShape(JsonObject o)
    {
        var raw = Req(o, "kind").GetValue<string>();
        return new ShapeContent
        {
            ShapeKind = ShapeKindFromRaw(raw) ?? throw new FormatException($"Unknown shape {raw}"),
            Fill = OptColor(o, "fill"), // absent = no fill
            Stroke = o["stroke"] is JsonObject s ? ReadStroke(s) : null,
            CornerRadius = Num(o, "cornerRadius", 0),
            Sides = (int)Num(o, "sides", 6),
            InnerRadius = Num(o, "innerRadius", 0.45),
        };
    }

    static ImageContent ReadImage(JsonObject o) => new()
    {
        AssetId = Guid.Parse(Req(o, "assetID").GetValue<string>()),
        MaskAssetId = Str(o, "maskAssetID") is { } m ? Guid.Parse(m) : null,
        PixelSize = ReadSize(Req(o, "pixelSize")),
        Crop = o["crop"] is { } c ? ReadRect(c) : RectD.Unit,
        CornerRadius = Num(o, "cornerRadius", 0),
    };

    static VectorContent ReadVector(JsonObject o)
    {
        var vector = new VectorContent { ViewBox = ReadRect(Req(o, "viewBox")) };
        foreach (var p in Req(o, "paths").AsArray())
        {
            var po = p!.AsObject();
            vector.Paths.Add(new VectorPath
            {
                Data = PathData.Parse(Req(po, "data").GetValue<string>()),
                Fill = OptColor(po, "fill"), // absent = no fill
                FillRule = Str(po, "fillRule") == "evenodd" ? FillRule.EvenOdd : FillRule.NonZero,
                Stroke = po["stroke"] is JsonObject s ? ReadStroke(s) : null,
                Opacity = Num(po, "opacity", 1),
            });
        }
        if (o["source"] is JsonObject src)
        {
            vector.Source = new LinkedSource(
                Req(src, "path").GetValue<string>(),
                src["modified"] is { } m ? ReferenceDate.AddSeconds(ReadNum(m)) : null);
        }
        return vector;
    }

    // MARK: Frames

    /// As the Mac reads frames: a shape this version doesn't know becomes a rectangle (so the photo
    /// is kept), a border, mat, accent, window or caption that can't be read is dropped, and every
    /// number is kept within its range.
    static FrameContent ReadFrame(JsonObject o) => new(
        shape: Tolerant(o["shape"], ReadFrameShape) ?? new FrameShape(FrameShapeKind.Rectangle),
        photo: o["photo"] is JsonObject p ? ReadFramePhoto(p) : null,
        fill: OptColor(o, "fill"),
        border: Tolerant(o["border"], b => new FrameBorder(
            ReadColor(Req(b, "color")),
            Num(b, "width", 8),
            Tolerant(b, "position", FrameBorderPosition.Inside),
            Tolerant(b, "style", FrameBorderStyle.Solid))),
        mat: Tolerant(o["mat"], m => new FrameMat(
            ReadColor(Req(m, "color")),
            Num(m, "margin", 6),
            Num(m, "bottom", 0),
            Tolerant(m["window"], ReadFrameShape),
            OptColor(m, "liner"),
            Tolerant(m["caption"], c => new FrameCaption(
                Str(c, "text") ?? "",
                Str(c, "fontFamily") ?? FrameCaption.DefaultFontFamily,
                Str(c, "postScriptName") ?? FrameCaption.DefaultPostScriptName,
                OptColor(c, "color"),
                Num(c, "size", 45))))),
        vignette: Num(o, "vignette", 0),
        accent: Tolerant(o["accent"], a => new FrameAccent(
            FrameRaw.Parse<FrameAccentStyle>(Req(a, "style").GetValue<string>()) ?? throw new FormatException("Unknown accent"),
            ReadColor(Req(a, "color")))));

    static FrameShape ReadFrameShape(JsonObject o)
    {
        var raw = Req(o, "kind").GetValue<string>();
        var kind = FrameShapeKindExtensions.FromRaw(raw) ?? throw new FormatException($"Unknown frame shape {raw}");
        var d = FrameShape.Defaults(kind);
        return new FrameShape(
            kind,
            roundness: Num(o, "roundness", d.Roundness),
            count: Int(o, "count", d.Count),
            rows: Int(o, "rows", d.Rows),
            depth: Num(o, "depth", d.Depth),
            angle: Num(o, "angle", 0),
            seed: o["seed"] is { } seed ? (long)ReadNum(seed) : 1,
            corners: Tolerant(o, "corners", FrameCorners.Round),
            text: Str(o, "text"),
            fontFamily: Str(o, "fontFamily"),
            postScriptName: Str(o, "postScriptName"),
            path: TolerantPath(o["path"]),
            fillRule: Str(o, "fillRule") == "evenodd" ? FillRule.EvenOdd : FillRule.NonZero);
    }

    static FramePhoto ReadFramePhoto(JsonObject o) => new(
        Guid.Parse(Req(o, "assetID").GetValue<string>()),
        ReadSize(Req(o, "pixelSize")),
        maskAssetId: Str(o, "maskAssetID") is { } m ? Guid.Parse(m) : null,
        fit: Tolerant(o, "fit", FramePhotoFit.Fill),
        zoom: Num(o, "zoom", 1),
        focusX: Num(o, "focusX", 0.5),
        focusY: Num(o, "focusY", 0.5),
        flipX: Bool(o, "flipX", false),
        flipY: Bool(o, "flipY", false),
        quarterTurns: FramePhoto.NormalizedTurns(o["quarterTurns"] is { } q ? (long)ReadNum(q) : 0));

    /// A whole number, clamped into int's range (the caller clamps it into the setting's own range).
    static int Int(JsonObject o, string key, int fallback) =>
        o[key] is { } n ? (int)Math.Clamp(ReadNum(n), int.MinValue, int.MaxValue) : fallback;

    /// An enum setting by its Swift name, or the fallback when it is missing or unknown.
    static T Tolerant<T>(JsonObject o, string key, T fallback) where T : struct, Enum =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var raw) && FrameRaw.Parse<T>(raw) is { } value ? value : fallback;

    static PathData? TolerantPath(JsonNode? node)
    {
        if (node is not JsonValue v || !v.TryGetValue<string>(out var data)) return null;
        try
        {
            return PathData.Parse(data);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}

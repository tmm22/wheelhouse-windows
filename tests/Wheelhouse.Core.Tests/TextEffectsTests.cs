using System.Text.Json.Nodes;
using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Core.Tests;

/// Text effects, gradients and curved text (ported from the Mac's TextEffectsTests.swift). The Mac
/// draws Helvetica Bold; these use Arial Bold, which both macOS and Windows have.
public class TextEffectsTests
{
    static readonly PointD Origin = new(150, 100);

    /// RGBA pixels (premultiplied) of a rendered image, rows top to bottom. Reads outside the image
    /// are transparent, so tests never touch memory past the bitmap.
    sealed class Pixels
    {
        readonly byte[] _data;
        public int Width { get; }
        public int Height { get; }

        public Pixels(SKImage image)
        {
            Width = image.Width;
            Height = image.Height;
            using var bitmap = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb()));
            using (var pixmap = bitmap.PeekPixels()) Assert.True(image.ReadPixels(pixmap, 0, 0));
            _data = bitmap.GetPixelSpan().ToArray();
        }

        public (int R, int G, int B, int A) At(int x, int y)
        {
            if (x < 0 || y < 0 || x >= Width || y >= Height) return (0, 0, 0, 0);
            int i = (y * Width + x) * 4;
            return (_data[i], _data[i + 1], _data[i + 2], _data[i + 3]);
        }

        /// Runs of painted pixels (alpha over half) along row <paramref name="y"/>.
        public List<(int Lower, int Upper)> Runs(int y)
        {
            var result = new List<(int, int)>();
            int? start = null;
            for (int x = 0; x < Width; x++)
            {
                bool on = At(x, y).A > 128;
                if (on && start is null) start = x;
                if (!on && start is { } s)
                {
                    result.Add((s, x - 1));
                    start = null;
                }
            }
            if (start is { } last) result.Add((last, Width - 1));
            return result;
        }

        /// Total alpha and its centre of mass.
        public (double Total, PointD Center) Ink
        {
            get
            {
                double total = 0, sx = 0, sy = 0;
                for (int y = 0; y < Height; y++)
                {
                    for (int x = 0; x < Width; x++)
                    {
                        double a = At(x, y).A;
                        total += a;
                        sx += a * x;
                        sy += a * y;
                    }
                }
                return (total, total > 0 ? new PointD(sx / total, sy / total) : PointD.Zero);
            }
        }
    }

    /// The text at <see cref="Origin"/> on a transparent 600×400 page.
    static (Pixels Image, Element Element) Render(TextContent text)
    {
        var size = new TextLayout(text, 400).Size;
        var element = new Element(new RectD(Origin, new SizeD(text.IsCurved ? size.Width : 400, size.Height)), text);
        var design = new Design(new SizeD(600, 400), transparent: true) { Elements = [element] };
        using var image = Renderer.MakeImage(design, transparent: true)!;
        return (new Pixels(image), element);
    }

    /// A big bold capital I (one upright stem).
    static TextContent Stem(string text = "I", TextEffect? effect = null, RGBAColor? color = null) => new(text)
    {
        FontFamily = "Arial",
        PostScriptName = "Arial-BoldMT",
        FontSize = 200,
        Color = color ?? RGBAColor.Black,
        Effect = effect,
    };

    static TextContent ReadText(string json) =>
        (TextContent)DesignJson.ReadContent(new JsonObject { ["type"] = "text", ["text"] = JsonNode.Parse(json) });

    /// The row through the middle of the letters.
    static int MidRow(Element element) => (int)(element.Frame.MinY + element.Frame.Height * 0.55);

    [Fact]
    public void SavesAndLoadsEffectsGradientsAndCurves()
    {
        var text = Stem("Hi");
        text.Effect = TextEffect.Make(TextEffectStyle.Glitch, RGBAColor.Black);
        text.Gradient = new TextGradient([RGBAColor.BrandBlue, RGBAColor.BrandOrange, RGBAColor.White], 45);
        text.Curve = -35;
        var design = new Design(new SizeD(100, 100)) { Elements = [new Element(new RectD(0, 0, 50, 50), text)] };
        var decoded = Design.Decode(design.Encode());
        Assert.Equal(text, decoded.Elements[0].Content);

        // Older files have none of these; settings missing from a newer file get their defaults.
        var partial = ReadText("""{"text": "x", "effect": {"style": "neon", "offset": 400}}""");
        Assert.True(partial.Effect is { Style: TextEffectStyle.Neon, Offset: 100, Intensity: 50, Direction: -45, Roundness: 50 });
        Assert.True(partial.Gradient is null && partial.Curve == 0 && !partial.IsCurved);
        // A gradient needs two colours, and keeps at most five.
        var single = ReadText("""{"text": "x", "gradient": {"colors": [{"red": 1, "green": 0, "blue": 0, "alpha": 1}]}}""");
        Assert.Null(single.Gradient);
        var red = """{"red": 1, "green": 0, "blue": 0, "alpha": 1}""";
        var six = ReadText("""{"text": "x", "gradient": {"colors": [""" + string.Join(",", Enumerable.Repeat(red, 6)) + "]}}");
        Assert.Equal(TextGradient.MaximumColors, six.Gradient?.Colors.Count);
        // An effect from a newer version is dropped, not a broken file; curves stay in range.
        var future = ReadText("""{"text": "x", "effect": {"style": "sparkle"}, "curve": 250}""");
        Assert.True(future.Effect is null && future.Text == "x" && future.Curve == 100);
        // Curved text offers corner handles only.
        var curved = Stem();
        curved.Curve = 30;
        Assert.All(CanvasGeometry.Handles(new Element(new RectD(0, 0, 10, 10), curved)), h => Assert.True(h.IsCorner()));
        Assert.Contains(Handle.Left, CanvasGeometry.Handles(new Element(new RectD(0, 0, 10, 10), Stem())));
    }

    [Fact]
    public void WritesEffectsLikeTheMac()
    {
        var text = Stem();
        text.Effect = TextEffect.Make(TextEffectStyle.Echo, RGBAColor.Black);
        var json = DesignJson.WriteContent(text)["text"]!.AsObject();
        // Every number is written; a colour only when the effect has one.
        var effect = json["effect"]!.AsObject();
        Assert.Equal(["blur", "direction", "intensity", "offset", "roundness", "spread", "style", "thickness", "transparency"],
                     effect.Select(p => p.Key));
        Assert.Equal("echo", effect["style"]!.GetValue<string>());
        Assert.Equal(0, json["curve"]!.GetValue<double>());
        Assert.False(json.ContainsKey("gradient"));
        // Plain text has no effect or gradient, but always a curve.
        var plain = DesignJson.WriteContent(Stem())["text"]!.AsObject();
        Assert.True(!plain.ContainsKey("effect") && !plain.ContainsKey("gradient") && plain.ContainsKey("curve"));
    }

    /// Fixtures/mac/text-effects.wheelhouse was written by the Mac: every effect, a gradient and three curves.
    [Fact]
    public void ReadsAndWritesTheMacsTextEffectsFile()
    {
        var macBytes = Fixtures.Bytes("mac/text-effects.wheelhouse");
        var design = Design.Decode(macBytes);
        var texts = design.Elements.Select(e => (TextContent)e.Content).ToList();
        foreach (var style in TextEffectStyleExtensions.AllCases)
        {
            Assert.Contains(texts, t => t.Effect?.Style == style);
        }
        var shadow = texts.First(t => t.Effect?.Style == TextEffectStyle.Shadow && !t.IsCurved).Effect!;
        Assert.True(shadow is { Offset: 50, Direction: -45, Blur: 20, Transparency: 40 } && shadow.Color == RGBAColor.Black);
        var glitch = texts.First(t => t.Effect?.Style == TextEffectStyle.Glitch).Effect!;
        Assert.Equal(TextEffect.GlitchPairs[0].First.SwatchKey, glitch.Color?.SwatchKey);
        Assert.Equal(TextEffect.GlitchPairs[0].Second.SwatchKey, glitch.SecondColor?.SwatchKey);
        var gradient = Assert.Single(texts, t => t.Gradient is not null).Gradient!;
        Assert.True(gradient.Colors.Count >= 2);
        Assert.Equal([60.0, -60.0, 100.0], texts.Where(t => t.IsCurved).Select(t => t.Curve));

        // Written back, every field matches what the Mac wrote.
        var ours = JsonNode.Parse(design.Encode());
        var theirs = JsonNode.Parse(macBytes);
        Assert.True(JsonNode.DeepEquals(ours, theirs), "Re-encoded document differs from the Mac's");
        // Each one lays out and draws.
        foreach (var element in design.Elements)
        {
            var layout = new TextLayout((TextContent)element.Content, element.Frame.Width);
            Assert.False(layout.InkBounds.IsNull);
        }
        using var image = Renderer.MakeImage(design, scale: 0.25);
        Assert.NotNull(image);
    }

    [Fact]
    public void Recipes()
    {
        IReadOnlyList<TextPaintLayer> Layers(TextEffectStyle style) =>
            TextEffectRecipe.Layers(Stem(effect: TextEffect.Make(style, RGBAColor.Black)));

        Assert.Equal([TextPaintLayer.PlainText], TextEffectRecipe.Layers(Stem()));
        foreach (var style in TextEffectStyleExtensions.AllCases)
        {
            // The text itself is always on top.
            Assert.True(Layers(style)[^1].IsText, style.ToString());
        }
        // Shadow at −45° goes right and down, a tenth of the font size at Offset 50.
        var shadow = Layers(TextEffectStyle.Shadow)[0];
        Assert.True(Math.Abs(shadow.Offset.X - 20 * Math.Cos(Math.PI / 4)) < 1e-9 && Math.Abs(shadow.Offset.Y - 20 * Math.Sin(Math.PI / 4)) < 1e-9);
        Assert.True(Math.Abs(shadow.Opacity - 0.6) < 1e-9 && shadow.Blur > 0);
        Assert.True(Layers(TextEffectStyle.Lift)[0].Offset.Y > 0 && Layers(TextEffectStyle.Lift)[0].Offset.X == 0);
        // Outline: a round stroke reaching 0.06 × the font size past the letters at Thickness 50.
        Assert.True(Math.Abs(Layers(TextEffectStyle.Outline)[0].StrokeWidth - 24) < 1e-9 && Layers(TextEffectStyle.Outline)[0].Fill);
        // Hollow: only an outline; Splice adds an offset copy behind it.
        var hollow = Layers(TextEffectStyle.Hollow);
        Assert.True(hollow.Count == 1 && !hollow[0].Fill && hollow[0].StrokeWidth > 0);
        var splice = Layers(TextEffectStyle.Splice);
        Assert.True(splice.Count == 2 && splice[0].Offset != PointD.Zero);
        // Glitch splits the two colours either side.
        var glitch = Layers(TextEffectStyle.Glitch);
        Assert.True(glitch[0].Offset.X < 0 && glitch[1].Offset.X > 0 && glitch[0].Paint != glitch[1].Paint);
        // Echo fades out with distance.
        var echo = Layers(TextEffectStyle.Echo);
        Assert.True(echo[0].Opacity < echo[1].Opacity && echo[0].Offset.X > echo[1].Offset.X);
        Assert.Equal(TextPaint.LightText(0.6), Layers(TextEffectStyle.Neon)[^1].Paint);
        // Effects reach past the box; plain text doesn't.
        Assert.Equal(0, TextEffectRecipe.Outset(Stem()));
        Assert.True(TextEffectRecipe.Outset(Stem(effect: TextEffect.Make(TextEffectStyle.Shadow, RGBAColor.Black))) > 20);
        // Settings stay in range.
        var effect = TextEffect.Make(TextEffectStyle.Shadow, RGBAColor.Black);
        effect.SetValue(500, TextEffectControl.Offset);
        effect.SetValue(-500, TextEffectControl.Direction);
        Assert.True(effect.Offset == 100 && effect.Direction == -180 && effect.Value(TextEffectControl.Size) == effect.Blur);
        // Colours are chosen to show up against the text.
        Assert.Equal(RGBAColor.BrandOrange, TextEffect.Make(TextEffectStyle.Outline, RGBAColor.Black).Color);
        Assert.Equal("#1d1d1f", TextEffect.Make(TextEffectStyle.Outline, RGBAColor.White).Color?.HexString);
        // Effects are part of the layout's identity (cached layouts never mix them up).
        Assert.NotEqual(Stem(effect: TextEffect.Make(TextEffectStyle.Shadow, RGBAColor.Black)), Stem());
        var a = Stem();
        a.Gradient = new TextGradient([RGBAColor.Black, RGBAColor.White]);
        var b = Stem();
        b.Gradient = new TextGradient([RGBAColor.Black, RGBAColor.White]);
        Assert.Equal(a, b);
    }

    [Fact]
    public void HollowLeavesTheMiddleOfTheLettersEmpty()
    {
        var (plain, element) = Render(Stem());
        var (hollow, _) = Render(Stem(effect: TextEffect.Make(TextEffectStyle.Hollow, RGBAColor.Black)));
        int row = MidRow(element);
        Assert.Single(plain.Runs(row));
        // Both edges of the stem are drawn, with a gap between.
        Assert.Equal(2, hollow.Runs(row).Count);
    }

    [Fact]
    public void OutlineAndBackgroundReachPastTheLetters()
    {
        var (plain, element) = Render(Stem());
        int row = MidRow(element);
        var stem = Assert.Single(plain.Runs(row));
        var red = new RGBAColor(1, 0, 0);
        var outline = TextEffect.Make(TextEffectStyle.Outline, RGBAColor.Black);
        outline.Color = red;
        var (outlined, _) = Render(Stem(effect: outline));
        // 0.06 × 200 = 12 units of outline: 6 past the edge is red.
        var past = outlined.At(stem.Upper + 6, row);
        Assert.True(past.R > 200 && past.G < 40 && past.A > 200, past.ToString());
        Assert.Equal(0, outlined.At(stem.Upper + 20, row).A);
        // The letter itself stays black.
        var inside = outlined.At((stem.Lower + stem.Upper) / 2, row);
        Assert.True(inside.R < 30 && inside.A > 200, inside.ToString());

        var background = TextEffect.Make(TextEffectStyle.Background, RGBAColor.Black);
        background.Color = red;
        var (boxed, _) = Render(Stem(effect: background));
        // Spread 50 reaches 0.275 × 200 = 55 left of the line; 30 left of the frame is inside the box.
        var left = boxed.At((int)element.Frame.MinX - 30, row);
        Assert.True(left.R > 200 && left.A > 200, left.ToString());
        Assert.Equal(0, boxed.At((int)element.Frame.MinX - 70, row).A);
    }

    [Fact]
    public void ShadowsFollowTheirDirection()
    {
        var (plain, element) = Render(Stem());
        var effect = TextEffect.Make(TextEffectStyle.Shadow, RGBAColor.Black);
        effect.Blur = 0;
        effect.Transparency = 0;
        var (shadowed, _) = Render(Stem(effect: effect));
        var a = plain.Ink;
        var b = shadowed.Ink;
        Assert.True(b.Total > a.Total * 1.3);
        // −45°: the extra ink is to the right and below.
        Assert.True(b.Center.X > a.Center.X + 3 && b.Center.Y > a.Center.Y + 3, $"{b.Center} vs {a.Center}");
        effect.Direction = 135;
        var (upLeft, _) = Render(Stem(effect: effect));
        Assert.True(upLeft.Ink.Center.X < a.Center.X - 3 && upLeft.Ink.Center.Y < a.Center.Y - 3);
        // Blurred effects spread soft ink well past the letters.
        int row = MidRow(element);
        var run = plain.Runs(row)[0];
        var (glow, _) = Render(Stem(effect: TextEffect.Make(TextEffectStyle.Glow, RGBAColor.Black)));
        Assert.True(glow.At(run.Upper + 25, row).A > 10);
        Assert.Equal(0, plain.At(run.Upper + 25, row).A);
        var (neon, _) = Render(Stem(effect: TextEffect.Make(TextEffectStyle.Neon, RGBAColor.BrandBlue), color: RGBAColor.BrandBlue));
        Assert.True(neon.At(run.Upper + 25, row).A > 10);
    }

    [Fact]
    public void GradientsRunAcrossTheLetters()
    {
        var text = Stem("IIII");
        text.Gradient = new TextGradient([new RGBAColor(1, 0, 0), new RGBAColor(0, 0, 1)], 0);
        var (image, element) = Render(text);
        int row = MidRow(element);
        var runs = image.Runs(row);
        Assert.Equal(4, runs.Count);
        var first = image.At(runs[0].Lower + 3, row);
        var last = image.At(runs[3].Upper - 3, row);
        Assert.True(first.R > 200 && first.B < 50, first.ToString());
        Assert.True(last.B > 200 && last.R < 50, last.ToString());
        // Turned to 90°, it runs top to bottom instead: the stems match left to right.
        text.Gradient.Angle = 90;
        var (down, _) = Render(text);
        var l = down.At(runs[0].Lower + 3, row);
        var r = down.At(runs[3].Upper - 3, row);
        Assert.True(Math.Abs(l.R - r.R) < 20 && Math.Abs(l.B - r.B) < 20, $"{l} vs {r}");
        // Endpoints cover the box along the angle; stops are evenly spaced.
        var ends = new TextGradient([RGBAColor.Black, RGBAColor.White], 0).Endpoints(new RectD(10, 20, 100, 40));
        Assert.True(ends.Start == new PointD(10, 40) && ends.End == new PointD(110, 40));
        Assert.Equal([0, 0.5, 1], new TextGradient([RGBAColor.Black, RGBAColor.White, RGBAColor.Black]).Locations);
        Assert.Equal(RGBAColor.BrandOrange, TextGradient.Starting(RGBAColor.Black).Colors[1]);
        Assert.Equal(RGBAColor.BrandBlue, TextGradient.Starting(RGBAColor.BrandOrange).Colors[1]);
    }

    [Fact]
    public void CurvesBendTheTextIntoAnArc()
    {
        var text = Stem("ABCDEFG");
        text.FontSize = 40;
        var straight = new TextLayout(text, 1000);
        Assert.Null(straight.Arc);
        text.Curve = 60;
        var arch = new TextLayout(text, 1000);
        var arc = Assert.IsType<TextArc>(arch.Arc);
        Assert.True(arc.Radius > 0 && Math.Abs(arc.Radius - 2 * 40 / 0.6) < 1e-6, $"radius {arc.Radius}");
        // The box is the arc's size, whatever width is asked for.
        Assert.Equal(arch.Size, new TextLayout(text, 50).Size);
        Assert.Equal(arch.Size, TextLayout.NaturalSize(text));
        Assert.Equal(arch.Size.Width, arch.Width);
        // Taller than the straight line (the arch rises); the letters' tops fan out across it.
        Assert.True(arch.Size.Height > straight.Size.Height + 10, $"{arch.Size} vs {straight.Size}");
        // An arch: the ends sit lower than the middle and lean outwards.
        var glyphs = arch.Glyphs;
        var first = glyphs[0].Transform;
        var middle = glyphs[3].Transform;
        var last = glyphs[^1].Transform;
        Assert.True(first.Ty > middle.Ty + 5 && last.Ty > middle.Ty + 5);
        Assert.True(Math.Atan2(last.B, last.A) > 0.1 && Math.Atan2(first.B, first.A) < -0.1); // turned clockwise on the right
        // Every glyph is the same distance from the centre.
        foreach (var g in glyphs)
        {
            var p = new PointD(g.Advance / 2, 0).Applying(g.Transform);
            Assert.True(Math.Abs(p.DistanceTo(arc.Center) - arc.Radius) < 1e-6, $"{p.DistanceTo(arc.Center)} vs {arc.Radius}");
        }
        // The letters sit inside the box.
        var ink = arch.InkBounds;
        Assert.True(ink.MinX > -2 && ink.MinY > -2 && ink.MaxX < arch.Size.Width + 2 && ink.MaxY < arch.Size.Height + 2, $"{ink} in {arch.Size}");
        // Negative curves the other way: ends higher than the middle.
        text.Curve = -60;
        var smile = new TextLayout(text, 1000);
        Assert.True(smile.Arc!.Radius < 0);
        Assert.True(smile.Glyphs[0].Transform.Ty < smile.Glyphs[3].Transform.Ty - 5);
        // Long text wraps at most into nearly a full circle.
        text.Text = string.Concat(Enumerable.Repeat("ABCDEFGHIJ", 6));
        text.Curve = 100;
        var circle = new TextLayout(text, 1000);
        double length = circle.Glyphs.Sum(g => g.Advance);
        Assert.True(Math.Abs(circle.Arc!.Radius) >= length / (2 * Math.PI) - 1e-6);
        Assert.Equal(1, circle.LineCount);
        // Curved text still draws (and underlines bend too).
        text.Text = "Curved";
        text.Underline = true;
        var (image, _) = Render(text);
        Assert.True(image.Ink.Total > 0);
        using var decorations = new TextLayout(text, 10).DecorationPath();
        Assert.False(decorations.IsEmpty);
        // Below half a point it counts as straight.
        text.Curve = 0.4;
        Assert.Null(new TextLayout(text, 300).Arc);
    }

    [Fact]
    public void CurvedLinesShareOneCentre()
    {
        var text = Stem("Round\nand round");
        text.FontSize = 30;
        text.Curve = 80;
        var layout = new TextLayout(text, 500);
        var arc = layout.Arc!;
        // Each line is centred on the arc: its middle glyph sits near the top of its circle.
        Assert.Equal(2, layout.LineCount);
        Assert.True(arc.LineRadius(1) < arc.LineRadius(0) && arc.LineRadius(1) >= Math.Abs(arc.Radius) * 0.1);
        foreach (var g in layout.Glyphs.Where(g => g.Line == 1))
        {
            var p = new PointD(g.Advance / 2, 0).Applying(g.Transform);
            Assert.True(Math.Abs(p.DistanceTo(arc.Center) - arc.LineRadius(1)) < 1e-6);
        }
        // A background follows the arc too.
        using var background = layout.BackgroundPath(10, 5, 0.5);
        Assert.False(background.IsEmpty);
        Assert.True(background.Bounds.Width > layout.Size.Width * 0.8);
    }

    [Fact]
    public void EffectsAndGradientsReuseThePlainLayout()
    {
        // Dragging an effect or gradient slider must not lay the text out again.
        var plain = Stem("Shared layout");
        var shadow = Stem("Shared layout", TextEffect.Make(TextEffectStyle.Shadow, RGBAColor.Black));
        var stronger = Stem("Shared layout", TextEffect.Make(TextEffectStyle.Shadow, RGBAColor.Black));
        stronger.Effect!.Offset = 90;
        var gradient = Stem("Shared layout");
        gradient.Gradient = new TextGradient([RGBAColor.BrandBlue, RGBAColor.BrandOrange], 45);
        var data = new TextLayout(plain, 400).Data;
        Assert.Same(data, new TextLayout(shadow, 400).Data);
        Assert.Same(data, new TextLayout(stronger, 400).Data);
        Assert.Same(data, new TextLayout(gradient, 400).Data);
        // Each layout still knows its own effect: it reaches further than the plain text's ink.
        Assert.True(new TextLayout(stronger, 400).InkBounds.Width > new TextLayout(plain, 400).InkBounds.Width);
        // A change that moves glyphs is laid out afresh.
        var curved = Stem("Shared layout");
        curved.Curve = 30;
        Assert.NotSame(data, new TextLayout(curved, 400).Data);
    }

    [Fact]
    public void SvgExportCarriesEffects()
    {
        static string Svg(TextContent text, bool outlines = true)
        {
            var design = new Design(new SizeD(600, 400), transparent: true) { Elements = [new Element(new RectD(20, 20, 500, 250), text)] };
            return SvgExporter.Export(design, new SvgExportOptions { TextAsOutlines = outlines });
        }
        var shadow = Svg(Stem(effect: TextEffect.Make(TextEffectStyle.Shadow, RGBAColor.Black)));
        Assert.True(shadow.Contains("feGaussianBlur") && shadow.Contains("translate(") && shadow.Contains("opacity=\"0.6\""), shadow);
        Assert.Contains("filterUnits=\"userSpaceOnUse\"", shadow);
        var gradient = Stem();
        gradient.Gradient = new TextGradient([RGBAColor.BrandBlue, RGBAColor.BrandOrange]);
        Assert.True(Svg(gradient).Contains("<linearGradient") && Svg(gradient).Contains("fill=\"url(#gradient-"));
        Assert.True(Svg(gradient, outlines: false).Contains("<text") && Svg(gradient, outlines: false).Contains("url(#gradient-"));
        // Hollow live text is stroked, not filled.
        var hollow = Svg(Stem(effect: TextEffect.Make(TextEffectStyle.Hollow, RGBAColor.Black)), outlines: false);
        Assert.True(hollow.Contains("fill=\"none\"") && hollow.Contains("stroke-width"), hollow);
        // Curved text is always exported as shapes.
        var curved = Stem();
        curved.Curve = 40;
        Assert.DoesNotContain("<text", Svg(curved, outlines: false));
        // Plain text exports exactly as before: one path in the text colour.
        var plain = Svg(Stem());
        Assert.Single(plain.Split('\n'), line => line.Contains("<path"));
    }

    /// Mirrors the Mac's VisualDumpTests.dumpTextEffects: draws the Mac's sheet of every effect,
    /// curve and gradient to WH_RENDER_DIR (PNG, SVG and PDF) for eyeballing against the Mac's
    /// render. Does nothing unless that variable is set.
    [Fact]
    public void DumpTextEffects()
    {
        var dir = Environment.GetEnvironmentVariable("WH_RENDER_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        var design = Design.Decode(Fixtures.Bytes("mac/text-effects.wheelhouse"));
        using var image = Renderer.MakeImage(design)!;
        File.WriteAllBytes(Path.Combine(dir, "text-effects.png"), ImageImport.EncodePng(image)!);
        File.WriteAllText(Path.Combine(dir, "text-effects.svg"), SvgExporter.Export(design));
        File.WriteAllBytes(Path.Combine(dir, "text-effects.pdf"), Renderer.MakePdf(design)!);
    }
}

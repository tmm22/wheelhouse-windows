using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Core.Tests;

/// Renderer behaviour (ported from the Swift RenderTests, plus the Core Graphics semantics the port
/// has to reproduce: element groups, shadows, per-path vector opacity, image crops and placeholders).
public class RenderTests
{
    internal readonly record struct Rgba(byte R, byte G, byte B, byte A);

    /// Reads an RGBA pixel (premultiplied), (x, y) from the top-left.
    internal static Rgba Pixel(SKImage image, int x, int y)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(1, 1, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb()));
        using (var pixmap = bitmap.PeekPixels()) Assert.True(image.ReadPixels(pixmap, x, y));
        var bytes = bitmap.GetPixelSpan();
        return new Rgba(bytes[0], bytes[1], bytes[2], bytes[3]);
    }

    internal static SKImage SolidImage(int width, int height, RGBAColor color)
    {
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb());
        using var surface = SKSurface.Create(info);
        surface.Canvas.Clear(color.ToSKColor());
        return surface.Snapshot();
    }

    static Element Rect(RectD frame, RGBAColor fill) =>
        new(frame, new ShapeContent(ShapeKind.Rectangle) { Fill = fill });

    // MARK: - Ported from Swift

    [Fact]
    public void RendersShapesAtTheRightPlace()
    {
        var design = new Design(new SizeD(100, 100), RGBAColor.White);
        design.Elements.Add(Rect(new RectD(0, 0, 50, 50), new RGBAColor(1, 0, 0)));
        using var image = Renderer.MakeImage(design)!;
        Assert.Equal(100, image.Width);
        var topLeft = Pixel(image, 10, 10);
        var bottomRight = Pixel(image, 90, 90);
        Assert.True(topLeft.R > 250 && topLeft.G < 5);
        Assert.True(bottomRight.R > 250 && bottomRight.G > 250);
    }

    [Fact]
    public void TransparentExportHasAlpha()
    {
        var design = new Design(new SizeD(10, 10), RGBAColor.White);
        using var image = Renderer.MakeImage(design, transparent: true)!;
        Assert.Equal(0, Pixel(image, 5, 5).A);
        Assert.Equal(SKAlphaType.Premul, image.AlphaType);
        Assert.Equal(SKColorType.Rgba8888, image.ColorType);
        Assert.True(image.ColorSpace?.IsSrgb ?? false);
    }

    [Fact]
    public void ScaleMultipliesPixels()
    {
        var design = new Design(new SizeD(100, 50));
        using var image = Renderer.MakeImage(design, scale: 3)!;
        Assert.Equal(300, image.Width);
        Assert.Equal(150, image.Height);
    }

    [Fact]
    public void PdfHasPhysicalSize()
    {
        var design = new Design(new SizeD(96, 192));
        var pdf = Renderer.MakePdf(design)!;
        var mediaBox = MediaBox(pdf);
        Assert.Equal(72, mediaBox.Width, 0.01);
        Assert.Equal(144, mediaBox.Height, 0.01);
    }

    [Fact]
    public void MaskedImagesComposite()
    {
        using var base8 = SolidImage(8, 8, RGBAColor.BrandBlue);
        var maskInfo = new SKImageInfo(8, 8, SKColorType.Gray8, SKAlphaType.Opaque);
        var maskPixels = new byte[64];
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 4; x++) maskPixels[y * 8 + x] = 255;
        using var mask = SKImage.FromPixelCopy(maskInfo, maskPixels, 8);
        Guid id = Guid.NewGuid(), maskId = Guid.NewGuid();
        var assets = new Dictionary<Guid, byte[]> { [id] = ImageImport.EncodePng(base8)!, [maskId] = ImageImport.EncodePng(mask)! };
        var store = new ImageStore();
        var image = store.Image(new ImageContent(id, new SizeD(8, 8), maskId), assets)!;
        Assert.Equal(255, Pixel(image, 1, 4).A);
        Assert.Equal(0, Pixel(image, 6, 4).A);
    }

    // MARK: - Output

    [Fact]
    public void RefusesHugeImages()
    {
        var design = new Design(new SizeD(10_001, 10));
        Assert.Null(Renderer.MakeImage(design, scale: 2));
        using var ok = Renderer.MakeImage(design, scale: 1.9)!;
        Assert.Equal(19_002, ok.Width);
    }

    [Fact]
    public void RegionAndOnlyElements()
    {
        var design = new Design(new SizeD(100, 100), RGBAColor.White);
        var red = Rect(new RectD(0, 0, 50, 50), new RGBAColor(1, 0, 0));
        var blue = Rect(new RectD(50, 50, 50, 50), new RGBAColor(0, 0, 1));
        design.Elements.Add(red);
        design.Elements.Add(blue);
        using var region = Renderer.MakeImage(design, region: new RectD(40.5, 40.5, 20, 20))!; // integral: 40,40 → 61,61
        Assert.Equal(21, region.Width);
        Assert.Equal(255, Pixel(region, 2, 2).R);
        Assert.Equal(255, Pixel(region, 18, 18).B);
        using var only = Renderer.MakeImage(design, onlyElements: new HashSet<Guid> { blue.Id }, transparent: true)!;
        Assert.Equal(0, Pixel(only, 10, 10).A);
        Assert.Equal(255, Pixel(only, 90, 90).B);
    }

    [Fact]
    public void SkipsHiddenAndSkippedElements()
    {
        var design = new Design(new SizeD(20, 20), RGBAColor.White);
        var hidden = Rect(new RectD(0, 0, 10, 10), new RGBAColor(1, 0, 0));
        hidden.IsHidden = true;
        var editing = Rect(new RectD(10, 10, 10, 10), new RGBAColor(0, 1, 0));
        design.Elements.Add(hidden);
        design.Elements.Add(editing);
        using var surface = SKSurface.Create(new SKImageInfo(20, 20, SKColorType.Rgba8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Transparent);
        Renderer.Draw(design, surface.Canvas, new RenderOptions { SkippedElements = new HashSet<Guid> { editing.Id }, DrawBackground = false });
        using var image = surface.Snapshot();
        Assert.Equal(0, Pixel(image, 5, 5).A);
        Assert.Equal(0, Pixel(image, 15, 15).A);
    }

    [Fact]
    public void ThumbnailFits()
    {
        var design = new Design(new SizeD(1000, 500), RGBAColor.White);
        using var thumb = Renderer.Thumbnail(design, 200)!;
        Assert.Equal(200, thumb.Width);
        Assert.Equal(100, thumb.Height);
        Assert.Null(Renderer.Thumbnail(new Design(new SizeD(0, 0)), 200));
    }

    // MARK: - Element effects

    [Fact]
    public void OpacityAppliesToTheElementAsAGroup()
    {
        // A filled, stroked rectangle at 50%: where the stroke covers the fill, only the stroke shows
        // (Core Graphics transparency layer), not the stroke blended over the fill.
        var design = new Design(new SizeD(100, 100), RGBAColor.White);
        var element = new Element(new RectD(20, 20, 60, 60), new ShapeContent(ShapeKind.Rectangle)
        {
            Fill = new RGBAColor(1, 0, 0),
            Stroke = new Stroke(new RGBAColor(0, 0, 1), 10),
        }) { Opacity = 0.5 };
        design.Elements.Add(element);
        using var image = Renderer.MakeImage(design)!;
        var p = Pixel(image, 22, 50); // inner half of the stroke
        Assert.InRange(p.R, 125, 130);
        Assert.InRange(p.G, 125, 130);
        Assert.InRange(p.B, 253, 255);
    }

    [Fact]
    public void ShadowFallsBelowAndShowsThroughTranslucentElements()
    {
        var design = new Design(new SizeD(200, 200), RGBAColor.White);
        var element = Rect(new RectD(50, 50, 100, 100), new RGBAColor(1, 1, 1));
        element.Shadow = new Shadow { Color = RGBAColor.Black, Blur = 0, OffsetX = 0, OffsetY = 20 };
        design.Elements.Add(element);
        using var image = Renderer.MakeImage(design)!;
        Assert.True(Pixel(image, 100, 160).R < 5);   // below: shadow (design y-down, like the Mac canvas and PDF)
        Assert.Equal(255, Pixel(image, 100, 40).R);  // above: nothing
        Assert.Equal(255, Pixel(image, 100, 100).R); // opaque element covers its shadow
        element.Opacity = 0.5;
        using var translucent = Renderer.MakeImage(design)!;
        var inside = Pixel(translucent, 100, 100);
        Assert.InRange(inside.R, 189, 193); // white at 50% over (black shadow at 50% over white)
    }

    [Fact]
    public void ShadowScalesWithTheCanvas()
    {
        var design = new Design(new SizeD(100, 100), RGBAColor.White);
        var element = Rect(new RectD(20, 20, 40, 40), new RGBAColor(1, 1, 1));
        element.Shadow = new Shadow { Color = RGBAColor.Black, Blur = 6, OffsetX = 10, OffsetY = 10 };
        design.Elements.Add(element);
        using var one = Renderer.MakeImage(design)!;
        using var two = Renderer.MakeImage(design, scale: 2)!;
        foreach (var (x, y) in new[] { (65, 40), (70, 66), (40, 68), (58, 75) })
        {
            int a = Pixel(one, x, y).R;
            int b = (Pixel(two, 2 * x, 2 * y).R + Pixel(two, 2 * x + 1, 2 * y + 1).R) / 2;
            Assert.InRange(b, a - 12, a + 12);
        }
    }

    [Fact]
    public void RotationAndFlips()
    {
        var design = new Design(new SizeD(100, 100), RGBAColor.White);
        // A left-pointing arrow flipped horizontally points right; its head is drawn with the stroke colour.
        var arrow = new Element(new RectD(10, 40, 80, 20), new ShapeContent(ShapeKind.Arrow)
        {
            Fill = null,
            Stroke = new Stroke(new RGBAColor(0, 0, 1), 4),
        });
        design.Elements.Add(arrow);
        using var plain = Renderer.MakeImage(design)!;
        Assert.True(Pixel(plain, 85, 50).B > 200 && Pixel(plain, 85, 50).R < 50);
        arrow.FlipX = true;
        using var flipped = Renderer.MakeImage(design)!;
        Assert.True(Pixel(flipped, 15, 50).B > 200 && Pixel(flipped, 15, 50).R < 50);
        Assert.Equal(255, Pixel(flipped, 85, 40).R);
        arrow.FlipX = false;
        arrow.Rotation = 90; // now points down
        using var rotated = Renderer.MakeImage(design)!;
        Assert.True(Pixel(rotated, 50, 85).B > 200);
    }

    [Fact]
    public void DashesAndCaps()
    {
        var design = new Design(new SizeD(100, 20), RGBAColor.White);
        design.Elements.Add(new Element(new RectD(0, 0, 100, 20), new ShapeContent(ShapeKind.Line)
        {
            Stroke = new Stroke(RGBAColor.Black, 4, StrokeDash.Dashed),
        }));
        using var image = Renderer.MakeImage(design)!;
        // Pattern [12, 8] from the start of the line, butt caps.
        Assert.True(Pixel(image, 6, 10).R < 10);
        Assert.Equal(255, Pixel(image, 16, 10).R);
        Assert.True(Pixel(image, 26, 10).R < 10);
        // Dotted: zero-length dashes drawn as round dots every 2 × width.
        design.Elements[0].Content = new ShapeContent(ShapeKind.Line) { Stroke = new Stroke(RGBAColor.Black, 4, StrokeDash.Dotted) };
        using var dots = Renderer.MakeImage(design)!;
        Assert.True(Pixel(dots, 8, 10).R < 60);
        Assert.True(Pixel(dots, 4, 10).R > 200);
    }

    [Fact]
    public void VectorsMapTheirViewBoxAndFadeFillAndStrokeSeparately()
    {
        var design = new Design(new SizeD(100, 100), RGBAColor.White);
        var path = new VectorPath(PathData.Parse("M10 10 L20 10 L20 20 L10 20 Z"), new RGBAColor(1, 0, 0),
                                  new Stroke(new RGBAColor(0, 0, 1), 4)) { Opacity = 0.5 };
        var ring = new VectorPath(PathData.Parse("M0 0 H10 V10 H0 Z M3 3 V7 H7 V3 Z"), RGBAColor.Black) { FillRule = FillRule.EvenOdd };
        design.Elements.Add(new Element(new RectD(0, 0, 100, 100), new VectorContent([path, ring], new RectD(0, 0, 25, 25))));
        using var image = Renderer.MakeImage(design)!;
        // Square 10…20 in a 25-unit view box → 40…80 px; the 4-unit stroke is 16 px wide. Inside the
        // stroke the blue stroke at 50% lies over the red fill at 50% (each faded on its own, no group),
        // so some of the fill shows through: green ≈ 0.25, blue ≈ 0.75.
        var edge = Pixel(image, 44, 60);
        Assert.InRange(edge.G, 58, 70);
        Assert.InRange(edge.B, 185, 197);
        Assert.True(Pixel(image, 2, 2).R < 5);       // ring
        Assert.Equal(255, Pixel(image, 20, 20).R);   // even-odd hole
    }

    [Fact]
    public void ImagesAreCroppedClippedAndHaveAPlaceholder()
    {
        // Left half red, right half blue, 40 × 20.
        var info = new SKImageInfo(40, 20, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb());
        using var surface = SKSurface.Create(info);
        surface.Canvas.Clear(new SKColor(255, 0, 0));
        using (var paint = new SKPaint { Color = new SKColor(0, 0, 255) }) surface.Canvas.DrawRect(20, 0, 20, 20, paint);
        using var source = surface.Snapshot();
        var id = Guid.NewGuid();
        var design = new Design(new SizeD(100, 100), RGBAColor.White);
        design.Assets[id] = ImageImport.EncodePng(source)!;
        // Crop to the right half: the element shows only blue.
        design.Elements.Add(new Element(new RectD(0, 0, 100, 100),
                                        new ImageContent(id, new SizeD(40, 20)) { Crop = new RectD(0.5, 0, 0.5, 1), CornerRadius = 30 }));
        using var image = Renderer.MakeImage(design, transparent: true)!;
        var centre = Pixel(image, 50, 50);
        Assert.True(centre.B > 250 && centre.R < 5);
        Assert.Equal(0, Pixel(image, 1, 1).A); // rounded corner clipped
        // Missing asset: light grey placeholder.
        design.Assets.Clear();
        ((ImageContent)design.Elements[0].Content).AssetId = Guid.NewGuid();
        using var placeholder = Renderer.MakeImage(design)!;
        Assert.Equal(217, Pixel(placeholder, 1, 1).R);
    }

    [Fact]
    public void RendersFromManyThreads()
    {
        var design = RenderVisualTests.MacPngDesign();
        using var reference = Renderer.MakeImage(design)!;
        using var expected = RenderVisualTests.Rgba(reference);
        var failures = 0;
        Parallel.For(0, 8, i =>
        {
            using var image = Renderer.MakeImage(design)!;
            using var bitmap = RenderVisualTests.Rgba(image);
            if (!bitmap.GetPixelSpan().SequenceEqual(expected.GetPixelSpan())) Interlocked.Increment(ref failures);
            if (i % 2 == 0 && Renderer.MakePdf(design) is not { Length: > 1000 }) Interlocked.Increment(ref failures);
        });
        Assert.Equal(0, failures);
    }

    // MARK: - PDF

    internal static SizeD MediaBox(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        var match = Regex.Match(text, @"/MediaBox\s*\[\s*([-\d.]+)\s+([-\d.]+)\s+([-\d.]+)\s+([-\d.]+)\s*\]");
        Assert.True(match.Success);
        double D(int g) => double.Parse(match.Groups[g].Value, CultureInfo.InvariantCulture);
        return new SizeD(D(3) - D(1), D(4) - D(2));
    }

    /// Every FlateDecode stream of the PDF, inflated.
    static IEnumerable<string> Streams(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        foreach (Match m in Regex.Matches(text, @"/Length (\d+)[^>]*>>\s*stream\r?\n"))
        {
            int length = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            int start = m.Index + m.Length;
            if (!m.Value.Contains("FlateDecode") && !text[..m.Index].EndsWith("FlateDecode", StringComparison.Ordinal))
            {
                // The filter may come before /Length in the dictionary.
                int dict = text.LastIndexOf("<<", m.Index, StringComparison.Ordinal);
                if (dict < 0 || !text[dict..m.Index].Contains("FlateDecode")) continue;
            }
            string? inflated = null;
            try
            {
                using var input = new MemoryStream(pdf, start, length);
                using var z = new ZLibStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                z.CopyTo(output);
                inflated = Encoding.Latin1.GetString(output.ToArray());
            }
            catch (InvalidDataException) { }
            if (inflated is not null) yield return inflated;
        }
    }

    [Fact]
    public void PdfKeepsTextAsText()
    {
        var design = Design.Decode(Fixtures.Bytes("mac/everything.wheelhouse"));
        var pdf = Renderer.MakePdf(design)!;
        File.WriteAllBytes(Path.Combine(RenderVisualTests.OutputDirectory, "everything.pdf"), pdf);
        var header = Encoding.ASCII.GetString(pdf, 0, 5);
        Assert.Equal("%PDF-", header);
        var text = Encoding.Latin1.GetString(pdf);
        Assert.Contains("/Creator (Wheelhouse)", text);
        Assert.Equal(new SizeD(600, 450), MediaBox(pdf));
        // Fonts are embedded (TrueType) with Unicode maps, and the page shows text with text operators.
        Assert.Contains("/FontFile2", text);
        Assert.Contains("Arial-BoldMT", text);
        Assert.Contains("Georgia-Italic", text);
        Assert.Contains("TimesNewRomanPSMT", text);
        var streams = Streams(pdf).ToList();
        Assert.Contains(streams, s => s.Contains("BT") && (s.Contains("Tj") || s.Contains("TJ")));
        Assert.Contains(streams, s => s.Contains("beginbfchar") || s.Contains("beginbfrange"));
        // Fonts are subset to the glyphs used (whole Arial Bold, Georgia Italic and Times New Roman
        // would be over 1 MB), and the cross-reference table still points at every object.
        Assert.True(pdf.Length < 250_000, $"{pdf.Length} bytes");
        AssertValidCrossReferences(pdf);
    }

    /// Every in-use xref entry points at "N 0 obj", and startxref points at the table.
    internal static void AssertValidCrossReferences(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        int startXref = text.LastIndexOf("startxref", StringComparison.Ordinal);
        var xrefOffset = int.Parse(Regex.Match(text[startXref..], @"startxref\s+(\d+)").Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.StartsWith("xref", text[xrefOffset..]);
        var header = Regex.Match(text[xrefOffset..], @"xref\s+0 (\d+)\s+");
        int count = int.Parse(header.Groups[1].Value, CultureInfo.InvariantCulture);
        var entries = Regex.Matches(text[(xrefOffset + header.Length)..], @"(\d{10}) (\d{5}) ([nf])");
        Assert.True(entries.Count >= count);
        for (int i = 1; i < count; i++)
        {
            if (entries[i].Groups[3].Value != "n") continue;
            int offset = int.Parse(entries[i].Groups[1].Value, CultureInfo.InvariantCulture);
            Assert.StartsWith($"{i} 0 obj", text[offset..]);
        }
    }

    [Fact]
    public void PdfRegionAndElements()
    {
        var design = new Design(new SizeD(200, 100), RGBAColor.White);
        design.Elements.Add(Rect(new RectD(0, 0, 50, 50), new RGBAColor(1, 0, 0)));
        var pdf = Renderer.MakePdf(design, region: new RectD(10, 10, 96, 48), transparent: true)!;
        Assert.Equal(new SizeD(72, 36), MediaBox(pdf));
    }
}

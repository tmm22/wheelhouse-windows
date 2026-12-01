using System.Globalization;
using System.Text;
using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Core.Tests;

/// Renders the Mac fixture design and compares it pixel by pixel with the Mac's own renders
/// (Fixtures/mac/everything@1x.png, @2x.png, -transparent.png).
///
/// Renders, difference images (differences ×4 on black) and statistics are written to
/// RenderOutput/ in the test output directory. Text is compared with a looser threshold: glyph
/// rasterisation differs slightly between Core Graphics and Skia even with identical layout.
public class RenderVisualTests
{
    static Guid Id(int n) => Guid.Parse($"00000000-0000-4000-8000-{n:D12}");
    static readonly int[] TextElements = [11, 12, 13];

    internal static string OutputDirectory
    {
        get
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "RenderOutput");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    internal sealed record DiffStats(int Pixels, double MeanAbs, double FractionOver16, double FractionOver64, int MaxDiff)
    {
        public override string ToString() => string.Create(CultureInfo.InvariantCulture,
            $"pixels={Pixels} mean|Δ|={MeanAbs:F3} >16: {FractionOver16 * 100:F3}% >64: {FractionOver64 * 100:F3}% max={MaxDiff}");
    }

    /// Per-pixel statistics over the pixels where <paramref name="include"/> is true (null = all).
    /// Δ for a pixel is the largest absolute channel difference (premultiplied RGBA, 0…255).
    internal static DiffStats Compare(SKBitmap a, SKBitmap b, Func<int, int, bool>? include, SKBitmap? diffImage)
    {
        Assert.Equal(a.Width, b.Width);
        Assert.Equal(a.Height, b.Height);
        long sum = 0, count = 0, over16 = 0, over64 = 0;
        int max = 0;
        var pa = a.GetPixelSpan();
        var pb = b.GetPixelSpan();
        Span<byte> outPixels = diffImage is null ? [] : diffImage.GetPixelSpan();
        for (int y = 0; y < a.Height; y++)
        {
            for (int x = 0; x < a.Width; x++)
            {
                int i = (y * a.Width + x) * 4;
                int d = 0;
                for (int c = 0; c < 4; c++) d = Math.Max(d, Math.Abs(pa[i + c] - pb[i + c]));
                if (!outPixels.IsEmpty)
                {
                    for (int c = 0; c < 3; c++) outPixels[i + c] = (byte)Math.Min(255, Math.Abs(pa[i + c] - pb[i + c]) * 4);
                    outPixels[i + 3] = 255;
                }
                if (include is not null && !include(x, y)) continue;
                sum += d;
                count++;
                if (d > 16) over16++;
                if (d > 64) over64++;
                max = Math.Max(max, d);
            }
        }
        return new DiffStats((int)count, count == 0 ? 0 : (double)sum / count, count == 0 ? 0 : (double)over16 / count,
                             count == 0 ? 0 : (double)over64 / count, max);
    }

    internal static SKBitmap Rgba(SKImage image)
    {
        var bitmap = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb()));
        Assert.True(image.ReadPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes, 0, 0));
        return bitmap;
    }

    internal static SKBitmap LoadPng(string relative)
    {
        using var image = SKImage.FromEncodedData(Fixtures.Bytes(relative));
        return Rgba(image);
    }

    internal static void Save(SKBitmap bitmap, string name)
    {
        using var image = SKImage.FromBitmap(bitmap);
        File.WriteAllBytes(Path.Combine(OutputDirectory, name), ImageImport.EncodePng(image)!);
    }

    /// Text element areas (rotated bounding boxes plus a margin for outlines and underlines), in pixels.
    static Func<int, int, bool> OutsideText(Design design, double scale)
    {
        var boxes = TextElements.Select(n => design.FindElement(Id(n))!.BoundingBox.InsetBy(-12, -12)).ToArray();
        return (x, y) =>
        {
            var p = new PointD((x + 0.5) / scale, (y + 0.5) / scale);
            return !boxes.Any(b => b.Contains(p));
        };
    }

    /// The fixture design as the Mac's PNG export draws it. Core Graphics bitmap contexts report a
    /// y-down device space, so the Mac's conversion of shadow offsets to device space mirrors them
    /// vertically in PNG export (only there: the Mac canvas and PDF draw shadows below, as designed,
    /// and so does this renderer everywhere). Mirroring the offset reproduces the Mac PNG.
    internal static Design MacPngDesign()
    {
        var design = Design.Decode(Fixtures.Bytes("mac/everything.wheelhouse"));
        foreach (var e in design.Elements)
            if (e.Shadow is { } shadow) shadow.OffsetY = -shadow.OffsetY;
        return design;
    }

    /// Areas reported separately (design coordinates, including shadows and stroke overhang).
    static readonly (string Name, int[] Elements)[] Regions =
    [
        ("shapes", [1, 3, 4, 5, 6, 7, 8, 9, 15]),
        ("shadowed translucent ellipse", [2]),
        ("rotated, flipped, cropped, masked image", [10]),
        ("vector", [20]),
        ("text", TextElements),
    ];

    static Func<int, int, bool> Inside(Design design, double scale, int[] elements)
    {
        var boxes = elements.Select(n => design.FindElement(Id(n))!.BoundingBox.InsetBy(-12, -12)).ToArray();
        return (x, y) =>
        {
            var p = new PointD((x + 0.5) / scale, (y + 0.5) / scale);
            return boxes.Any(b => b.Contains(p));
        };
    }

    static (DiffStats All, DiffStats NonText) RenderAndCompare(double scale, bool transparent, string reference, string name)
    {
        var design = MacPngDesign();
        using var image = Renderer.MakeImage(design, scale: scale, transparent: transparent)!;
        using var ours = Rgba(image);
        using var mac = LoadPng(reference);
        using var diff = new SKBitmap(ours.Info);
        var all = Compare(ours, mac, null, diff);
        var nonText = Compare(ours, mac, OutsideText(design, scale), null);
        Save(ours, $"{name}.png");
        Save(diff, $"{name}-diff.png");
        var report = new StringBuilder();
        report.Append($"{name}: all {all}\n{name}: non-text {nonText}\n");
        foreach (var (region, elements) in Regions)
            report.Append($"{name}:   {region}: {Compare(ours, mac, Inside(design, scale, elements), null)}\n");
        File.AppendAllText(Path.Combine(OutputDirectory, "stats.txt"), report.ToString(), Encoding.UTF8);
        return (all, nonText);
    }

    // Thresholds: shapes, vectors, the image and shadows must match the Mac closely (anti-aliasing
    // differences only). Text is looser: the Mac's PNG export snaps glyph origins to whole pixels
    // (Core Graphics bitmap contexts don't position glyphs at subpixel offsets), while this renderer
    // keeps the exact positions the Mac canvas and PDF use.

    static void AssertClose(DiffStats all, DiffStats nonText)
    {
        Assert.True(nonText.MeanAbs < 0.45 && nonText.FractionOver16 < 0.005 && nonText.FractionOver64 < 0.0005, $"non-text: {nonText}");
        Assert.True(all.MeanAbs < 1.25 && all.FractionOver64 < 0.006, $"all: {all}");
    }

    [Fact]
    public void MatchesTheMacAt1x()
    {
        var (all, nonText) = RenderAndCompare(1, false, "mac/everything@1x.png", "everything@1x");
        AssertClose(all, nonText);
    }

    [Fact]
    public void MatchesTheMacAt2x()
    {
        var (all, nonText) = RenderAndCompare(2, false, "mac/everything@2x.png", "everything@2x");
        AssertClose(all, nonText);
    }

    [Fact]
    public void MatchesTheMacTransparent()
    {
        var (all, nonText) = RenderAndCompare(1, true, "mac/everything-transparent.png", "everything-transparent");
        AssertClose(all, nonText);
    }

    /// Mirrors the Swift VisualDumpTests: writes the sample design (with a shadow) as PNG to
    /// WH_RENDER_DIR for eyeballing. Does nothing unless that variable is set.
    [Fact]
    public void DumpSampleRender()
    {
        var dir = Environment.GetEnvironmentVariable("WH_RENDER_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        var design = new Design(new SizeD(400, 300), RGBAColor.White);
        design.Elements.Add(new Element(new RectD(20, 20, 100, 60), new ShapeContent(ShapeKind.Rectangle) { Fill = RGBAColor.BrandBlue, CornerRadius = 8 }) { Rotation = 15 });
        var text = new TextContent("Hello\nWheelhouse") { FontFamily = "Helvetica", PostScriptName = "Helvetica-Bold", FontSize = 32, Color = RGBAColor.BrandOrange, Alignment = TextAlignment.Center };
        var size = new TextLayout(text, 260).Size;
        design.Elements.Add(new Element(new RectD(new PointD(60, 120), size), text) { Shadow = new Shadow() });
        design.Elements.Add(new Element(new RectD(300, 200, 50, 50),
                                        new VectorContent([new VectorPath(PathData.Parse("M0 0 L10 0 L10 10 Z"), RGBAColor.Black)], new RectD(0, 0, 10, 10))));
        using var image = Renderer.MakeImage(design, scale: 2)!;
        File.WriteAllBytes(Path.Combine(dir, "sample.png"), ImageImport.EncodePng(image)!);
        File.WriteAllBytes(Path.Combine(dir, "sample.pdf"), Renderer.MakePdf(design)!);
    }
}

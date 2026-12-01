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
        File.AppendAllText(Path.Combine(OutputDirectory, "stats.txt"),
                           $"{name}: all {all}\n{name}: non-text {nonText}\n", Encoding.UTF8);
        return (all, nonText);
    }

    [Fact]
    public void MatchesTheMacAt1x()
    {
        var (all, nonText) = RenderAndCompare(1, false, "mac/everything@1x.png", "everything@1x");
        Assert.True(nonText.MeanAbs < 0.5 && nonText.FractionOver64 < 0.002, $"non-text: {nonText}");
        Assert.True(all.MeanAbs < 1.5 && all.FractionOver64 < 0.01, $"all: {all}");
    }

    [Fact]
    public void MatchesTheMacAt2x()
    {
        var (all, nonText) = RenderAndCompare(2, false, "mac/everything@2x.png", "everything@2x");
        Assert.True(nonText.MeanAbs < 0.5 && nonText.FractionOver64 < 0.002, $"non-text: {nonText}");
        Assert.True(all.MeanAbs < 1.5 && all.FractionOver64 < 0.01, $"all: {all}");
    }

    [Fact]
    public void MatchesTheMacTransparent()
    {
        var (all, nonText) = RenderAndCompare(1, true, "mac/everything-transparent.png", "everything-transparent");
        Assert.True(nonText.MeanAbs < 0.5 && nonText.FractionOver64 < 0.002, $"non-text: {nonText}");
        Assert.True(all.MeanAbs < 1.5 && all.FractionOver64 < 0.01, $"all: {all}");
    }
}

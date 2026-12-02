using System.Diagnostics;
using System.Reflection;
using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Core.Tests;

/// MaskBitmap details: image conversion, PNG, resizing, and the filters against naive references.
public class MaskBitmapTests
{
    static MaskBitmap RandomMask(int width, int height, int seed)
    {
        var random = new Random(seed);
        var pixels = new byte[width * height];
        random.NextBytes(pixels);
        // Mix in solid regions so morphology has edges to work on.
        for (int i = 0; i < pixels.Length; i++) if (pixels[i] < 90) pixels[i] = 0; else if (pixels[i] > 170) pixels[i] = 255;
        return new MaskBitmap(width, height, pixels);
    }

    [Fact]
    public void PngRoundTripIsGreyscale()
    {
        var mask = RandomMask(37, 23, 1);
        var png = mask.PngData()!;
        Assert.Equal(0, png[25]); // IHDR colour type 0: greyscale without alpha
        Assert.Equal(mask, MaskBitmap.FromPng(png));
        var image = mask.ToImage()!;
        Assert.Equal(SKColorType.Gray8, image.ColorType);
        Assert.Equal(mask, MaskBitmap.FromImage(image));
        Assert.Null(new MaskBitmap(0, 5).ToImage());
        Assert.Null(MaskBitmap.FromPng([1, 2, 3]));
    }

    [Fact]
    public void ImagesWithAlphaUseAlpha()
    {
        using var image = TestImages.Draw(4, 1, canvas =>
        {
            canvas.Clear(SKColors.Transparent);
            for (int x = 0; x < 4; x++)
            {
                using var paint = new SKPaint { Color = new SKColor(255, 0, 0, (byte)(x * 85)) };
                canvas.DrawRect(x, 0, 1, 1, paint);
            }
        });
        var mask = MaskBitmap.FromImage(image)!;
        Assert.Equal([0, 85, 170, 255], mask.Pixels);
    }

    [Fact]
    public void OpaqueColourImagesUseTheirGreyValue()
    {
        using var image = TestImages.Draw(3, 1, canvas =>
        {
            using var paint = new SKPaint();
            paint.Color = SKColors.White; canvas.DrawRect(0, 0, 1, 1, paint);
            paint.Color = new SKColor(128, 128, 128); canvas.DrawRect(1, 0, 1, 1, paint);
            paint.Color = new SKColor(0, 255, 0); canvas.DrawRect(2, 0, 1, 1, paint);
        });
        using var opaque = SKImage.FromPixelCopy(new SKImageInfo(3, 1, SKColorType.Rgba8888, SKAlphaType.Opaque), TestImages.Rgba(image));
        var mask = MaskBitmap.FromImage(opaque)!;
        Assert.Equal(255, mask[0, 0]);
        Assert.Equal(128, mask[1, 0]);
        Assert.InRange(mask[2, 0], 215, 225); // green's luminance (0.7152 linear) in sRGB ≈ 220
    }

    [Fact]
    public void GreyWithAlphaPngsAreDrawnOverBlack()
    {
        // Two pixels: grey 200 at alpha 255, grey 200 at alpha 128.
        var png = TestImages.Png(2, 1, colorType: 4, channels: 2, [200, 255, 200, 128]);
        var mask = MaskBitmap.FromPng(png)!;
        Assert.Equal(200, mask[0, 0]);
        Assert.InRange(mask[1, 0], 99, 101);
        // Plain RGBA PNGs still use alpha.
        using var rgba = TestImages.Solid(2, 2, new SKColor(10, 20, 30, 77));
        using var data = rgba.Encode(SKEncodedImageFormat.Png, 100);
        Assert.All(MaskBitmap.FromPng(data.ToArray())!.Pixels, p => Assert.Equal(77, p));
    }

    [Fact]
    public void DecodingCanScale()
    {
        var mask = new MaskBitmap(8, 8, 255);
        var big = MaskBitmap.FromPng(mask.PngData()!, 32, 24)!;
        Assert.Equal((32, 24), (big.Width, big.Height));
        Assert.True(big.IsFullyOpaque);
        Assert.Null(MaskBitmap.FromPng(mask.PngData()!, 0, 10));
        using var gray = MaskBitmap.GrayImage(TestImages.Solid(5, 5, new SKColor(0, 0, 0, 64)))!;
        Assert.Equal(SKColorType.Gray8, gray.ColorType);
        Assert.Equal(64, MaskBitmap.FromImage(gray)![2, 2]);
    }

    [Fact]
    public void ResizingKeepsLevelsAndAverages()
    {
        var half = new MaskBitmap(64, 64);
        for (int y = 0; y < 64; y++) for (int x = 32; x < 64; x++) half[x, y] = 255;
        var small = half.Resized(2, 2);
        Assert.All(new[] { small[0, 0], small[0, 1] }, p => Assert.InRange(p, 0, 40));
        Assert.All(new[] { small[1, 0], small[1, 1] }, p => Assert.InRange(p, 215, 255));
        var quarter = half.Resized(1, 1);
        Assert.InRange(quarter[0, 0], 120, 135);
        var up = half.Resized(256, 64);
        Assert.Equal(0, up[10, 30]);
        Assert.Equal(255, up[250, 30]);
        // Smooth, monotonic transition across the edge.
        for (int x = 1; x < 256; x++) Assert.True(up[x, 30] >= up[x - 1, 30]);
        var copy = half.Resized(64, 64);
        Assert.Equal(half, copy);
        Assert.NotSame(half, copy);
    }

    [Fact]
    public void CoverageAndOpacity()
    {
        var mask = new MaskBitmap(10, 10);
        for (int i = 0; i < 30; i++) mask.Pixels[i] = 128;
        for (int i = 30; i < 40; i++) mask.Pixels[i] = 127;
        Assert.Equal(0.3, mask.Coverage, 12);
        Assert.False(mask.IsFullyOpaque);
        Assert.True(new MaskBitmap(3, 3, 255).IsFullyOpaque);
        Assert.Equal(0, new MaskBitmap(0, 0).Coverage);
    }

    [Fact]
    public void UnionCombineAndEquality()
    {
        var a = RandomMask(33, 17, 2);
        var b = RandomMask(33, 17, 3);
        var union = MaskBitmap.Union(a, b);
        for (int i = 0; i < union.Pixels.Length; i++) Assert.Equal(Math.Max(a.Pixels[i], b.Pixels[i]), union.Pixels[i]);
        Assert.Throws<ArgumentException>(() => MaskBitmap.Union(a, new MaskBitmap(1, 1)));
        Assert.Throws<ArgumentException>(() => MaskBitmap.Combine(a, new MaskBitmap(1, 1)));
        Assert.Throws<ArgumentException>(() => new MaskBitmap(2, 2, new byte[3]));

        var overrides = new MaskBitmap(33, 17, 128);
        overrides[1, 1] = 200;
        overrides[2, 1] = 10;
        var combined = MaskBitmap.Combine(a, overrides);
        Assert.Equal(255, combined[1, 1]);
        Assert.Equal(0, combined[2, 1]);
        Assert.Equal(a[5, 5], combined[5, 5]);

        Assert.Equal(a, a.Copy());
        Assert.True(a == a.Copy());
        var changed = a.Copy();
        changed[0, 0] ^= 1;
        Assert.NotEqual(a, changed);
    }

    [Fact]
    public void PaintedStrokesHaveRoundCaps()
    {
        var mask = new MaskBitmap(30, 30);
        mask.PaintStroke(new PointD(10, 15), new PointD(20, 15), 3, 255);
        Assert.Equal(255, mask[15, 15]);
        Assert.Equal(255, mask[8, 15]);  // inside the round cap
        Assert.Equal(0, mask[6, 15]);    // beyond it
        Assert.Equal(0, mask[7, 12]);    // where a square cap would reach
        mask.PaintStroke(new PointD(-50, -50), new PointD(-40, -40), 3, 255); // off the mask: no-op
        mask.PaintStroke(new PointD(5, 5), new PointD(5, 5), 0, 255);         // zero radius: no-op
        Assert.Equal(0, mask[5, 5]);
        mask.PaintStroke(new PointD(5, 5), new PointD(5, 5), 1, 99);          // a dot
        Assert.Equal(99, mask[4, 4]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(-2)]
    [InlineData(12)]
    public void MorphologyMatchesNaiveReference(int amount)
    {
        var mask = RandomMask(41, 29, 4);
        var shifted = mask.Shifted(amount);
        int r = Math.Abs(amount);
        for (int y = 0; y < mask.Height; y++)
        {
            for (int x = 0; x < mask.Width; x++)
            {
                int best = amount > 0 ? 0 : 255;
                for (int dy = -r; dy <= r; dy++)
                {
                    for (int dx = -r; dx <= r; dx++)
                    {
                        int v = mask[Math.Clamp(x + dx, 0, mask.Width - 1), Math.Clamp(y + dy, 0, mask.Height - 1)];
                        best = amount > 0 ? Math.Max(best, v) : Math.Min(best, v);
                    }
                }
                Assert.Equal(best, shifted[x, y]);
            }
        }
        Assert.Equal(mask, mask.Shifted(0));
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(2)]
    [InlineData(4.4)]
    public void FeatherMatchesThreeBoxPasses(double radius)
    {
        var mask = RandomMask(45, 31, 5);
        int size = (int)Math.Round(radius, MidpointRounding.AwayFromZero) * 2 + 1, r = size / 2;
        var reference = mask.Pixels;
        for (int pass = 0; pass < 3; pass++)
        {
            var next = new byte[reference.Length];
            for (int y = 0; y < mask.Height; y++)
            {
                for (int x = 0; x < mask.Width; x++)
                {
                    int sum = 0;
                    for (int dy = -r; dy <= r; dy++)
                        for (int dx = -r; dx <= r; dx++)
                            sum += reference[Math.Clamp(y + dy, 0, mask.Height - 1) * mask.Width + Math.Clamp(x + dx, 0, mask.Width - 1)];
                    next[y * mask.Width + x] = (byte)((sum + size * size / 2) / (size * size));
                }
            }
            reference = next;
        }
        Assert.Equal(reference, mask.Feathered(radius).Pixels);
        Assert.Equal(mask, mask.Feathered(0.4));
    }
}

/// Timing checks run on their own, after everything else, so other tests running at the same time
/// (on a shared CI machine with few cores) don't eat into the time being measured.
[CollectionDefinition(nameof(TimingCollection), DisableParallelization = true)]
public sealed class TimingCollection;

[Collection(nameof(TimingCollection))]
public class MaskRefineTimingTests
{
    [Fact]
    public void LargeMasksRefineQuickly()
    {
        // Cut-out Studio refines a 3000-px working mask on every slider change, and a full-size
        // mask when applying; 4000 × 3000 must stay well under a second.
        var mask = new MaskBitmap(4000, 3000);
        var random = new Random(6);
        for (int i = 0; i < 300; i++)
        {
            var start = new PointD(random.Next(4000), random.Next(3000));
            mask.PaintStroke(start, new PointD(start.X + random.Next(-300, 300), start.Y + random.Next(-300, 300)), random.Next(5, 60), 255);
        }
        BackgroundRemover.Refine(mask.Resized(400, 300), 2, 2); // warm up the JIT
        long best = long.MaxValue;
        for (int run = 0; run < 3; run++)
        {
            var stopwatch = Stopwatch.StartNew();
            var refined = BackgroundRemover.Refine(mask, edgeShift: -12, feather: 20); // the sliders' extremes
            best = Math.Min(best, stopwatch.ElapsedMilliseconds);
            Assert.Equal(mask.Width, refined.Width);
        }
        // Release builds take well under 100 ms on an M1; debug builds run without JIT optimisation.
        bool optimized = typeof(MaskBitmap).Assembly.GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled != true;
        long limit = optimized ? 1000 : 4000;
        Assert.True(best < limit, $"Refining took {best} ms");
        TestContext.Current.SendDiagnosticMessage($"4000×3000 refine (shift -12, feather 20): {best} ms");
    }
}

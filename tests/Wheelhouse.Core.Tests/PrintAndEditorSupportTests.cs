using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Core.Tests;

/// What the Windows app needs from the core for vector printing (effects drawn as images) and for
/// putting the in-place text editor's lines where the canvas draws them.
public class PrintAndEditorSupportTests
{
    static Element Rect(RectD frame, RGBAColor fill) => new(frame, new ShapeContent(ShapeKind.Rectangle) { Fill = fill });

    [Fact]
    public void LineSpacingMatchesTheLayoutsBaselines()
    {
        foreach (double lineHeight in new[] { 1.0, 1.4, 0.8 })
        {
            var content = new TextContent("First line\nSecond line\nThird") { FontFamily = "Georgia", PostScriptName = "Georgia", FontSize = 37, LineHeight = lineHeight };
            var layout = new TextLayout(content, 1000);
            var (advance, firstBaseline) = TextLayout.LineSpacing(content);
            Assert.Equal(3, layout.LineCount);
            Assert.Equal(layout.LineOrigins[0].Y, firstBaseline, 6);
            Assert.Equal(layout.LineOrigins[1].Y - layout.LineOrigins[0].Y, advance, 6);
            Assert.Equal(layout.LineOrigins[2].Y - layout.LineOrigins[1].Y, advance, 6);
        }
    }

    [Fact]
    public void OnlyElementsWithEffectsAreFlattened()
    {
        var plain = Rect(new RectD(10, 10, 50, 50), RGBAColor.BrandBlue);
        Assert.False(Renderer.NeedsFlattening(plain));
        Assert.True(Renderer.NeedsFlattening(plain with { Opacity = 0.5 }));
        Assert.True(Renderer.NeedsFlattening(plain with { Shadow = new Shadow() }));
        var text = new Element(new RectD(0, 0, 300, 60), new TextContent("Plain words") { FontFamily = "Arial", PostScriptName = "ArialMT", FontSize = 30 });
        Assert.False(Renderer.NeedsFlattening(text));
    }

    [Fact]
    public void FlattenedEffectsLookTheSameAsNativeOnes()
    {
        var design = new Design(new SizeD(200, 160))
        {
            Elements =
            [
                Rect(new RectD(20, 20, 80, 60), RGBAColor.BrandOrange) with { Shadow = new Shadow { Blur = 8, OffsetX = 6, OffsetY = 6 } },
                Rect(new RectD(70, 50, 100, 80), RGBAColor.BrandBlue) with { Opacity = 0.5, Rotation = 20 },
                Rect(new RectD(10, 120, 60, 30), RGBAColor.Black),
            ],
        };
        using var native = Render(design, null);
        using var flattened = Render(design, 2);
        long difference = 0;
        int samples = 0;
        for (int y = 2; y < 160; y += 3)
        {
            for (int x = 2; x < 200; x += 3)
            {
                var a = RenderTests.Pixel(native, x, y);
                var b = RenderTests.Pixel(flattened, x, y);
                int d = Math.Max(Math.Max(Math.Abs(a.R - b.R), Math.Abs(a.G - b.G)), Math.Max(Math.Abs(a.B - b.B), Math.Abs(a.A - b.A)));
                Assert.True(d <= 40, $"pixel ({x}, {y}) differs by {d}: {a} vs {b}");
                difference += d;
                samples++;
            }
        }
        Assert.True(difference / (double)samples < 2, $"average difference {difference / (double)samples}");
    }

    /// Renders at 1 pixel per design unit, like Renderer.MakeImage, optionally flattening effects.
    static SKImage Render(Design design, double? flattenScale)
    {
        var info = new SKImageInfo(200, 160, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb());
        using var surface = SKSurface.Create(info);
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.ClipRect(design.Bounds.ToSKRect());
        Renderer.Draw(design, surface.Canvas, new RenderOptions { FlattenEffectsScale = flattenScale });
        return surface.Snapshot();
    }
}

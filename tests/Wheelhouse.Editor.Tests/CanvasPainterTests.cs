using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Editor.Tests;

/// Draws the canvas (design plus selection chrome) to PNG files in <see cref="CanvasSnapshots.Folder"/>
/// for looking at, and checks a few pixels so regressions fail the build.
public class CanvasPainterTests
{
    sealed record Scene(CanvasHarness H, Element Logo, Element Text, Element Star, Element Photo);

    /// The Mac walkthrough's demo design with real fonts: the test logo, a tagline, a star and a
    /// cut-out photo, zoomed to fit.
    static Scene MakeScene(double deviceScale, bool transparent = false)
    {
        var design = new Design(new SizeD(1080, 1080), transparent: transparent);
        var h = new CanvasHarness(design, realText: true);
        h.Viewport.DeviceScale = deviceScale;
        var model = h.Model;
        var logoResult = SvgImporter.ImportSvg(Fixtures.PathOf("test-logo.svg"));
        model.Add(model.Place(logoResult, new PointD(540, 300)), logoResult.Assets, "Add Logo");
        model.AddText(TextPreset.BrandCombos[1], new PointD(540, 620), edit: false);
        model.AddShape(ShapeKind.Star, new PointD(880, 880));
        var assetId = Guid.NewGuid();
        var maskId = Guid.NewGuid();
        var photo = new Element(new RectD(110, 760, 300, 225), new ImageContent(assetId, new SizeD(400, 300), maskId), "Photo");
        model.Add([photo], new Dictionary<Guid, byte[]>
        {
            [assetId] = CanvasSnapshots.Photo(400, 300),
            [maskId] = CanvasSnapshots.Mask(400, 300),
        }, "Add Photo");
        var elements = model.Design.Elements;
        var logo = elements[0];
        model.Update(logo.Id, "Rotate", e => e.Rotation = -4);
        h.Canvas.ZoomToFit();
        elements = model.Design.Elements;
        return new Scene(h, elements[0], elements.First(e => e.Kind == ElementKind.Text),
                         elements.First(e => e.Kind == ElementKind.Shape), elements.First(e => e.Kind == ElementKind.Image));
    }

    static SKColor PixelAtDesign(CanvasHarness h, SKImage image, PointD design)
    {
        var view = h.V(design);
        double scale = h.Viewport.DeviceScale;
        return CanvasSnapshots.Pixel(image, (int)Math.Round(view.X * scale), (int)Math.Round(view.Y * scale));
    }

    static void AssertClose(SKColor expected, SKColor actual, int tolerance = 6)
    {
        Assert.True(Math.Abs(expected.Red - actual.Red) <= tolerance && Math.Abs(expected.Green - actual.Green) <= tolerance &&
                    Math.Abs(expected.Blue - actual.Blue) <= tolerance, $"expected {expected}, got {actual}");
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(2.0)]
    public void SelectedStarWithHandlesAndHover(double deviceScale)
    {
        var (h, _, text, star, _) = MakeScene(deviceScale);
        using var _h = h;
        using var painter = new CanvasPainter(h.Canvas);
        h.Click(star.Center);
        h.Move(text.Center);
        using var image = painter.Snapshot();
        CanvasSnapshots.Save(image, $"canvas-selected@{deviceScale:0}x.png");

        Assert.Equal((int)Math.Ceiling(820 * deviceScale), image.Width);
        AssertClose(CanvasTheme.Light.Pasteboard, CanvasSnapshots.Pixel(image, 2, 2));
        AssertClose(SKColors.White, PixelAtDesign(h, image, new PointD(1000, 100)));
        // The bottom-right handle is white inside an accent ring.
        var corner = new PointD(star.Frame.MaxX, star.Frame.MaxY);
        AssertClose(SKColors.White, PixelAtDesign(h, image, corner), 12);
        var ring = h.V(corner);
        var ringPixel = CanvasSnapshots.Pixel(image, (int)Math.Round((ring.X + 6.5) * deviceScale), (int)Math.Round(ring.Y * deviceScale));
        Assert.True(ringPixel.Blue > ringPixel.Red + 40, $"accent ring expected, got {ringPixel}");
        // The rotate knob sits 28 points above the top edge.
        var knob = h.V(h.Canvas.RotateKnobPoint!.Value);
        AssertClose(SKColors.White, CanvasSnapshots.Pixel(image, (int)Math.Round((knob.X + 7) * deviceScale), (int)Math.Round(knob.Y * deviceScale)), 12);
    }

    [Fact]
    public void MovingShowsGuidesAndTheBadgeAndCachedDrawingMatchesAFreshOne()
    {
        var (h, _, _, star, _) = MakeScene(1);
        using var _h = h;
        h.Model.SnappingEnabled = true;
        using var painter = new CanvasPainter(h.Canvas);
        using (painter.Snapshot()) { }
        // Star centre 880 → 542 is within reach of the artboard's centre line.
        h.Drag(star.Center, new PointD(542, star.Center.Y - 100), release: false);
        Assert.NotEmpty(h.Canvas.Guides);
        using var dragging = painter.Snapshot();
        CanvasSnapshots.Save(dragging, "canvas-moving@1x.png");

        using var fresh = new CanvasPainter(h.Canvas);
        using var reference = fresh.Snapshot();
        Assert.Equal(PixelBytes(reference), PixelBytes(dragging));
        h.Up(new PointD(542, star.Center.Y - 100));
        using var after = painter.Snapshot();
        using var afterPainter = new CanvasPainter(h.Canvas);
        using var afterReference = afterPainter.Snapshot();
        Assert.Equal(PixelBytes(afterReference), PixelBytes(after));
    }

    [Fact]
    public void MovingDrawsSpacingLinesAndLabels()
    {
        using var h = new CanvasHarness(realText: true).AtActualSize();
        h.Add(Make.Rect(140, 440, 160, 160));
        h.Add(Make.Rect(400, 440, 160, 160));
        var c = h.Add(Make.Rect(760, 440, 160, 160));
        using var painter = new CanvasPainter(h.Canvas);
        h.Drag(c.Center, new PointD(c.Center.X - 97, c.Center.Y), release: false);
        using var image = painter.Snapshot();
        CanvasSnapshots.Save(image, "canvas-spacing@1x.png");
        // The matching A–B gap: an orange line, with a dark label in the middle.
        var line = PixelAtDesign(h, image, new PointD(310, 520));
        Assert.True(line.Red > 180 && line.Green < 140, $"guide line expected, got {line}");
        var labelRow = Enumerable.Range(330, 41).Select(x => PixelAtDesign(h, image, new PointD(x, 520))).ToList();
        Assert.Contains(labelRow, p => p.Red < 80 && p.Green < 80 && p.Blue < 80);
        // Nothing below the row (the view ends at design y 660).
        AssertClose(SKColors.White, PixelAtDesign(h, image, new PointD(350, 640)));
        h.Up(new PointD(c.Center.X - 97, c.Center.Y));
        using var after = painter.Snapshot();
        AssertClose(SKColors.White, PixelAtDesign(h, after, new PointD(310, 520)));
    }

    [Fact]
    public void LayeredDrawingDuringADragMatchesDrawingEverythingAtOnce()
    {
        var (h, _, text, star, _) = MakeScene(1);
        using var _h = h;
        var design = h.Model.Design;
        var options = new RenderOptions { MaxImagePixelSize = CanvasPainter.MaxImagePixelSize, DrawBackground = false };
        byte[] Draw(IReadOnlySet<Guid> live)
        {
            using var surface = SKSurface.Create(new SKImageInfo(540, 540, SKColorType.Rgba8888, SKAlphaType.Premul))!;
            surface.Canvas.Clear(SKColors.White);
            surface.Canvas.Scale(0.5f);
            new DesignLayerCache().Draw(surface.Canvas, design, live, options);
            using var image = surface.Snapshot();
            return PixelBytes(image);
        }
        var all = Draw(new HashSet<Guid>());
        Assert.Equal(all, Draw(new HashSet<Guid> { star.Id }));
        Assert.Equal(all, Draw(new HashSet<Guid> { text.Id, star.Id }));
    }

    static byte[] PixelBytes(SKImage image)
    {
        using var bitmap = SKBitmap.FromImage(image);
        return bitmap.Bytes;
    }

    [Fact]
    public async Task GroupSelectionLockedTagAndBusyImage()
    {
        var (h, logo, text, star, photo) = MakeScene(2);
        using var _h = h;
        h.Env.Remover.Gate = new TaskCompletionSource();
        var removal = h.Model.RemoveBackgroundQuicklyAsync(photo.Id);
        Assert.Contains(photo.Id, h.Model.BusyElementIds);
        h.Model.Selection = new HashSet<Guid> { text.Id, star.Id };
        using var painter = new CanvasPainter(h.Canvas);
        using (var group = painter.Snapshot())
        {
            CanvasSnapshots.Save(group, "canvas-group-busy@2x.png");
            var veil = PixelAtDesign(h, group, new PointD(photo.Frame.MinX + 4, photo.Frame.MinY + 4));
            Assert.True(veil.Red > 200 && veil.Green > 200, $"busy veil expected, got {veil}");
        }

        h.Model.ToggleLocked(logo.Id);
        h.Model.Selection = new HashSet<Guid> { logo.Id };
        using var locked = painter.Snapshot();
        CanvasSnapshots.Save(locked, "canvas-locked@2x.png");
        h.Env.Remover.Gate.SetResult();
        await removal;
    }

    [Fact]
    public void TransparentDarkCanvasWithOverhangMarqueeAndDropHighlight()
    {
        var (h, _, _, star, _) = MakeScene(1, transparent: true);
        using var _h = h;
        h.Model.Update(star.Id, "Move", e => e.Frame = e.Frame.OffsetBy(140, 0));
        using var painter = new CanvasPainter(h.Canvas) { Theme = CanvasTheme.For(dark: true, accent: new SKColor(0, 120, 215)) };
        h.Model.DeselectAll();
        h.Drag(new PointD(1150, 1150), new PointD(700, 700), release: false);
        h.Canvas.DropHighlight = true;
        using var image = painter.Snapshot();
        CanvasSnapshots.Save(image, "canvas-transparent-dark@1x.png");

        AssertClose(CanvasTheme.Dark.Pasteboard, CanvasSnapshots.Pixel(image, 2, 2));
        // Checkerboard: neighbouring 8-point cells alternate.
        var art = h.V(new PointD(0, 0));
        var a = CanvasSnapshots.Pixel(image, (int)art.X + 20, (int)art.Y + 100);
        var b = CanvasSnapshots.Pixel(image, (int)art.X + 28, (int)art.Y + 100);
        Assert.NotEqual(a, b);
        // The part of the star hanging off the artboard is drawn faintly over the pasteboard.
        var overhang = PixelAtDesign(h, image, new PointD(1090, h.E(star.Id).Center.Y));
        Assert.NotEqual(CanvasTheme.Dark.Pasteboard, overhang);
        Assert.True(overhang.Blue < 180, $"faded overhang expected, got {overhang}");
    }

    [Fact]
    public void CropModeShowsTheWholePictureFadedWithBracketsOnTheCrop()
    {
        using var h = new CanvasHarness().AtActualSize();
        var assetId = Guid.NewGuid();
        var png = CanvasSnapshots.Photo(400, 200);
        var photo = new Element(new RectD(100, 100, 400, 200), new ImageContent(assetId, new SizeD(400, 200)), "Photo");
        h.Model.Add([photo], new Dictionary<Guid, byte[]> { [assetId] = png }, "Add Photo");
        h.Model.BeginCropping(photo.Id);
        // Crop the right quarter away, then hold a slide of the picture (with the thirds grid).
        h.Drag(new PointD(500, 200), new PointD(400, 200));
        using var painter = new CanvasPainter(h.Canvas);
        h.Drag(new PointD(250, 200), new PointD(250, 200), release: false, steps: 1);
        Assert.Equal(CanvasDragKind.Crop, h.Canvas.DragKind);
        using var image = painter.Snapshot();
        CanvasSnapshots.Save(image, "canvas-crop@1x.png");

        // Outside the crop, the hidden part of the picture shows at 45% over the white artboard.
        using var bitmap = SKBitmap.Decode(png);
        var source = bitmap.GetPixel(350, 30);
        byte Faded(byte c) => (byte)Math.Round(255 - 0.45 * (255 - c));
        AssertClose(new SKColor(Faded(source.Red), Faded(source.Green), Faded(source.Blue)), PixelAtDesign(h, image, new PointD(450, 130)), 10);
        // Inside the crop it is drawn as usual.
        AssertClose(bitmap.GetPixel(50, 30), PixelAtDesign(h, image, new PointD(150, 130)), 10);
        // The crop's top-right corner bracket: white, edged with the accent colour.
        AssertClose(SKColors.White, CanvasSnapshots.Pixel(image, 492, 200), 12);
        var edge = CanvasSnapshots.Pixel(image, 492, 197);
        Assert.True(edge.Blue > edge.Red + 40, $"accent edge expected, got {edge}");
        // The picture's own corner (to scale it) is a round handle; the selection handles are gone.
        AssertClose(SKColors.White, PixelAtDesign(h, image, new PointD(500, 300)), 12);
        Assert.Null(h.Canvas.Chrome());

        h.Up(new PointD(250, 200));
        h.Model.EndCropping();
        using var after = painter.Snapshot();
        AssertClose(SKColors.White, PixelAtDesign(h, after, new PointD(450, 130)));
    }

    [Fact]
    public void RotatedSelectionAtTouchSize()
    {
        var (h, _, _, star, _) = MakeScene(1.5);
        using var _h = h;
        h.Model.Update(star.Id, "Rotate", e => e.Rotation = 30);
        h.Click(star.Center, kind: PointerKind.Touch);
        h.Viewport.ZoomAt(1, h.V(star.Center));
        using var painter = new CanvasPainter(h.Canvas);
        using var image = painter.Snapshot();
        CanvasSnapshots.Save(image, "canvas-rotated-touch@1.5x.png");
        var knob = h.Canvas.RotateKnobPoint!.Value;
        var stem = new PointD(h.E(star.Id).Frame.Width / 2, 0).Applying(CanvasGeometry.BoxTransform(h.E(star.Id)));
        Assert.Equal(HandleMetrics.Touch.RotateDistance, knob.DistanceTo(stem) * h.Viewport.Zoom, 1e-6);
        AssertClose(SKColors.White, PixelAtDesign(h, image, knob), 12);
    }
}

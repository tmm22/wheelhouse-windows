using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Editor.Tests;

public class CanvasViewportTests
{
    static void Near(PointD expected, PointD actual, double tolerance = 1e-9)
    {
        Assert.Equal(expected.X, actual.X, tolerance);
        Assert.Equal(expected.Y, actual.Y, tolerance);
    }

    [Fact]
    public void ViewAndDesignCoordinatesRoundTrip()
    {
        var viewport = new CanvasViewport(new SizeD(1080, 1080));
        viewport.SetViewSize(new SizeD(800, 600));
        viewport.ZoomTo(2);
        viewport.SetOrigin(new PointD(100, 50));
        Assert.Equal(new PointD(100, 50), viewport.ToDesign(PointD.Zero));
        Assert.Equal(new PointD(200, 100), viewport.ToView(new PointD(200, 100)));
        Near(new PointD(123.25, 456.5), viewport.ToDesign(viewport.ToView(new PointD(123.25, 456.5))));
        Assert.Equal(new RectD(0, 0, 200, 100), viewport.ToView(new RectD(100, 50, 100, 50)));
        Assert.Equal(new RectD(100, 50, 100, 50), viewport.ToDesign(new RectD(0, 0, 200, 100)));
        Assert.Equal(new PointD(300, 200), viewport.DesignToView.Transform(new PointD(250, 150)));
        viewport.DeviceScale = 1.5;
        Assert.Equal(new PointD(450, 300), viewport.DesignToDevice.Transform(new PointD(250, 150)));
        Assert.Equal(0.5, viewport.OnePixel);
        Assert.Equal(new RectD(100, 50, 400, 300), viewport.VisibleRect);
    }

    [Fact]
    public void TheFirstUsableSizeZoomsToFitWithTheMacsPadding()
    {
        var viewport = new CanvasViewport(new SizeD(1080, 1080));
        viewport.SetViewSize(new SizeD(60, 40));
        Assert.Equal(1, viewport.Zoom);
        viewport.SetViewSize(new SizeD(820, 760));
        // 6% of the longer side around the artboard, plus 24 points on screen.
        double expected = (760 - 48) / (1080 + 2 * 1080 * 0.06);
        Assert.Equal(expected, viewport.Zoom, 1e-9);
        Near(new PointD(410, 380), viewport.ToView(new PointD(540, 540)));
        var art = viewport.ToView(new RectD(0, 0, 1080, 1080));
        Assert.Equal(24 + 1080 * 0.06 * expected, art.MinY, 1e-9);

        // Later size changes keep the centre where it was.
        viewport.ZoomTo(2);
        viewport.SetOrigin(new PointD(100, 100));
        var center = viewport.VisibleRect.Center;
        viewport.SetViewSize(new SizeD(600, 500));
        Assert.Equal(2, viewport.Zoom);
        Near(center, viewport.VisibleRect.Center);
    }

    [Fact]
    public void ZoomToFitWaitsForAViewSize()
    {
        var viewport = new CanvasViewport(new SizeD(2000, 500));
        viewport.ZoomTo(3);
        viewport.ZoomToFit();
        viewport.SetViewSize(new SizeD(1000, 800));
        Assert.Equal((1000 - 48) / (2000 + 2 * 2000 * 0.06), viewport.Zoom, 1e-9);
        Near(new PointD(500, 400), viewport.ToView(new PointD(1000, 250)));
    }

    [Fact]
    public void ZoomingAtAPointKeepsThatPointStill()
    {
        var viewport = new CanvasViewport(new SizeD(1080, 1080));
        viewport.SetViewSize(new SizeD(800, 600));
        viewport.ZoomTo(1);
        var anchor = new PointD(620, 410);
        var design = viewport.ToDesign(anchor);
        viewport.ZoomAt(2.5, anchor);
        Assert.Equal(2.5, viewport.Zoom);
        Near(design, viewport.ToDesign(anchor));
        viewport.ZoomAt(100, anchor);
        Assert.Equal(CanvasViewport.MaxZoom, viewport.Zoom);
        viewport.ZoomAt(0.0001, anchor);
        Assert.Equal(CanvasViewport.MinZoom, viewport.Zoom);
    }

    [Fact]
    public void ScrollingStaysInsideTheArtboardAndItsMarginAndSmallContentIsCentred()
    {
        var viewport = new CanvasViewport(new SizeD(1000, 500));
        viewport.SetViewSize(new SizeD(800, 600));
        Assert.Equal(600, viewport.Margin);
        Assert.Equal(new RectD(-600, -600, 2200, 1700), viewport.ContentBounds);

        viewport.ZoomTo(1);
        viewport.ScrollBy(-10_000, -10_000);
        Assert.Equal(new PointD(-600, -600), viewport.Origin);
        viewport.ScrollBy(10_000, 10_000);
        Assert.Equal(new PointD(1600 - 800, 1100 - 600), viewport.Origin);
        Assert.Equal(2200, viewport.HorizontalExtent);
        Assert.Equal(1400, viewport.HorizontalOffset);
        Assert.True(viewport.CanScrollHorizontally);
        viewport.SetHorizontalOffset(100);
        viewport.SetVerticalOffset(50);
        Assert.Equal(new PointD(-500, -550), viewport.Origin);

        // Zoomed far out the scrollable area is smaller than the view: centred, no scrolling.
        viewport.ZoomTo(0.1);
        Assert.False(viewport.CanScrollHorizontally);
        Assert.False(viewport.CanScrollVertically);
        Near(new PointD(500, 250), viewport.VisibleRect.Center);
        viewport.ScrollBy(500, 500);
        Near(new PointD(500, 250), viewport.VisibleRect.Center);
        // Margins are at least 320 for small artboards.
        Assert.Equal(320, new CanvasViewport(new SizeD(100, 100)).Margin);
    }

    [Fact]
    public void ZoomStepsFollowTheMacLevels()
    {
        var viewport = new CanvasViewport(new SizeD(1080, 1080));
        viewport.SetViewSize(new SizeD(820, 760));
        Assert.True(viewport.StepZoom(up: true));
        Assert.Equal(0.67, viewport.Zoom);
        Assert.True(viewport.StepZoom(up: false));
        Assert.Equal(0.5, viewport.Zoom);
        viewport.ZoomTo(8);
        Assert.False(viewport.StepZoom(up: true));
        viewport.ZoomTo(0.1);
        Assert.False(viewport.StepZoom(up: false));
        viewport.ZoomTo(1);
        viewport.StepZoom(up: true);
        Assert.Equal(1.5, viewport.Zoom);
    }

    [Fact]
    public void ScrollToVisibleMovesAsLittleAsPossible()
    {
        var viewport = new CanvasViewport(new SizeD(1080, 1080));
        viewport.SetViewSize(new SizeD(400, 300));
        viewport.ZoomTo(1);
        viewport.SetOrigin(new PointD(0, 0));
        viewport.ScrollToVisible(new RectD(100, 100, 50, 50));
        Assert.Equal(new PointD(0, 0), viewport.Origin);
        viewport.ScrollToVisible(new RectD(500, 100, 50, 50));
        Assert.Equal(new PointD(150, 0), viewport.Origin);
        viewport.ScrollToVisible(new RectD(-100, -50, 50, 50));
        Assert.Equal(new PointD(-100, -50), viewport.Origin);
    }

    [Fact]
    public void TheControllerMirrorsZoomIntoTheModelAndInstallsCanvasCommands()
    {
        using var h = new CanvasHarness();
        var commands = h.Model.CanvasCommands;
        double reported = 0;
        commands.ZoomDidChange = z => reported = z;
        Assert.Equal(h.Viewport.Zoom, h.Model.Zoom);

        commands.ZoomTo!(2);
        Assert.Equal(2, h.Viewport.Zoom);
        Assert.Equal(2, h.Model.Zoom);
        Assert.Equal(2, reported);
        commands.ZoomIn!();
        Assert.Equal(3, h.Model.Zoom);
        commands.ZoomOut!();
        commands.ZoomOut!();
        Assert.Equal(1.5, h.Model.Zoom);
        commands.ZoomToFit!();
        Assert.True(h.Model.Zoom < 1);
        Near(h.Viewport.VisibleRect.Center, h.Model.VisibleCenterProvider!());
        // New elements go to the middle of what's visible.
        h.Viewport.ZoomTo(4);
        h.Viewport.SetOrigin(new PointD(0, 0));
        h.Model.AddShape(ShapeKind.Rectangle);
        Near(h.Viewport.VisibleRect.Center, h.Model.SingleSelection!.Center, 1e-6);

        h.Canvas.Dispose();
        Assert.Null(commands.ZoomToFit);
        Assert.Null(commands.ZoomTo);
        Assert.Null(commands.CommitTextEditing);
        Assert.Null(h.Model.VisibleCenterProvider);
    }

    [Fact]
    public void ResizingTheArtboardResizesTheScrollableArea()
    {
        using var h = new CanvasHarness();
        h.Model.SetCanvasSize(new SizeD(2000, 1000));
        Assert.Equal(new SizeD(2000, 1000), h.Viewport.DesignSize);
        Assert.Equal(1200, h.Viewport.Margin);
    }

    [Fact]
    public void WheelScrollsAndCtrlWheelOrPinchZoomsAtThePointer()
    {
        using var h = new CanvasHarness().AtActualSize();
        var origin = h.Viewport.Origin;
        h.Canvas.Wheel(new PointD(400, 300), 0, -120, CanvasModifiers.None);
        Assert.Equal(origin.Y + 48, h.Viewport.Origin.Y, 1e-9);
        h.Canvas.Wheel(new PointD(400, 300), 0, -120, CanvasModifiers.Shift);
        Assert.Equal(origin.X + 48, h.Viewport.Origin.X, 1e-9);
        h.Canvas.Wheel(new PointD(400, 300), 240, 0, CanvasModifiers.None);
        Assert.Equal(origin.X + 144, h.Viewport.Origin.X, 1e-9);

        var anchor = new PointD(300, 200);
        var design = h.Canvas.ViewToDesign(anchor);
        h.Canvas.Wheel(anchor, 0, 480, CanvasModifiers.Control);
        Assert.Equal(2, h.Viewport.Zoom, 1e-9);
        Near(design, h.Canvas.ViewToDesign(anchor), 1e-6);

        h.Canvas.Pinch(anchor, 0.5, 0, 0);
        Assert.Equal(1, h.Viewport.Zoom, 1e-9);
        var before = h.Viewport.Origin;
        h.Canvas.Pinch(anchor, 1, 30, -20);
        Near(new PointD(before.X - 30, before.Y + 20), h.Viewport.Origin);
    }

    [Fact]
    public void APinchCancelsAOneFingerDrag()
    {
        using var h = new CanvasHarness().AtActualSize();
        h.Model.SnappingEnabled = false;
        var a = h.Add(Make.Rect(100, 100, 100, 100));
        h.Drag(a.Center, new PointD(400, 400), kind: PointerKind.Touch, release: false);
        Assert.NotEqual(a.Frame, h.E(a.Id).Frame);
        h.Canvas.Pinch(new PointD(300, 300), 1.2, 0, 0);
        Assert.Equal(a.Frame, h.E(a.Id).Frame);
        Assert.Equal(CanvasDragKind.None, h.Canvas.DragKind);
    }
}

using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Core.Tests;

/// Selection geometry (port of the Mac GeometryTests, plus the canvas drag helpers).
public class GeometryTests
{
    readonly Element box = new(new RectD(100, 100, 200, 100), new ShapeContent(ShapeKind.Rectangle));

    [Fact]
    public void CornerResizeKeepsOppositeCornerFixed()
    {
        var resized = CanvasGeometry.Resize(box, Handle.BottomRight, new PointD(350, 260), keepAspect: false, fromCenter: false);
        Assert.Equal(new RectD(100, 100, 250, 160), resized.Frame);
        var fromTopLeft = CanvasGeometry.Resize(box, Handle.TopLeft, new PointD(50, 80), keepAspect: false, fromCenter: false);
        Assert.Equal(new RectD(50, 80, 250, 120), fromTopLeft.Frame);
    }

    [Fact]
    public void SideHandleChangesOneAxis()
    {
        var resized = CanvasGeometry.Resize(box, Handle.Right, new PointD(400, 9999), keepAspect: true, fromCenter: false);
        Assert.Equal(new RectD(100, 100, 300, 100), resized.Frame);
    }

    [Fact]
    public void AspectLockedCorner()
    {
        var resized = CanvasGeometry.Resize(box, Handle.BottomRight, new PointD(500, 150), keepAspect: true, fromCenter: false);
        Assert.True(Math.Abs(resized.Frame.Width / resized.Frame.Height - 2) < 1e-9);
        Assert.Equal(box.Frame.Origin, resized.Frame.Origin);
    }

    [Fact]
    public void ResizeFromCentre()
    {
        var resized = CanvasGeometry.Resize(box, Handle.Right, new PointD(350, 150), keepAspect: false, fromCenter: true);
        Assert.Equal(box.Center, resized.Center);
        Assert.Equal(300, resized.Frame.Width);
    }

    [Fact]
    public void RotatedResizeKeepsAnchorInPlace()
    {
        var rotated = box.Copy();
        rotated.Rotation = 90;
        var anchorBefore = new PointD(0, 0).Applying(CanvasGeometry.BoxTransform(rotated)); // top-left corner
        // Drag the bottom-right handle somewhere; the top-left corner must not move.
        var resized = CanvasGeometry.Resize(rotated, Handle.BottomRight, new PointD(120, 420), keepAspect: false, fromCenter: false);
        var anchorAfter = new PointD(0, 0).Applying(CanvasGeometry.BoxTransform(resized));
        Assert.True(Math.Abs(anchorBefore.X - anchorAfter.X) < 1e-9 && Math.Abs(anchorBefore.Y - anchorAfter.Y) < 1e-9);
    }

    [Fact]
    public void TextCornerScalesFont()
    {
        var text = new Element(new RectD(0, 0, 100, 40), new TextContent("Hi") { FontSize = 20 });
        var resized = CanvasGeometry.Resize(text, Handle.BottomRight, new PointD(200, 80), keepAspect: true, fromCenter: false);
        Assert.Equal(40, ((TextContent)resized.Content).FontSize);
        var widened = CanvasGeometry.Resize(text, Handle.Right, new PointD(200, 20), keepAspect: true, fromCenter: false);
        Assert.Equal(20, ((TextContent)widened.Content).FontSize);
        Assert.Equal(200, widened.Frame.Width);
        // The original is untouched (the Mac version's value semantics).
        Assert.Equal(20, ((TextContent)text.Content).FontSize);
    }

    [Fact]
    public void SnappingPicksClosest()
    {
        var snap = CanvasGeometry.Snap([98, 150], [100, 151], threshold: 5);
        Assert.Equal(1, snap?.Delta);
        Assert.Equal(151, snap?.Guide);
        Assert.Null(CanvasGeometry.Snap([0], [50], threshold: 5));
    }

    [Fact]
    public void DegreesNormalise()
    {
        Assert.Equal(-90, CanvasGeometry.NormalizedDegrees(270));
        Assert.Equal(170, CanvasGeometry.NormalizedDegrees(-190));
        Assert.Equal(0, CanvasGeometry.NormalizedDegrees(360));
    }

    [Fact]
    public void HandlesPerKind()
    {
        var line = new Element(new RectD(0, 0, 10, 2), new ShapeContent(ShapeKind.Line));
        Assert.Equal([Handle.Left, Handle.Right], CanvasGeometry.Handles(line));
        var locked = box.Copy();
        locked.IsLocked = true;
        Assert.Empty(CanvasGeometry.Handles(locked));
        Assert.Equal(8, CanvasGeometry.Handles(box).Count);
        var image = new Element(new RectD(0, 0, 10, 10), new ImageContent(Guid.NewGuid(), new SizeD(10, 10)));
        Assert.All(CanvasGeometry.Handles(image), h => Assert.True(h.IsCorner()));
        Assert.True(CanvasGeometry.KeepsAspect(image));
        Assert.False(CanvasGeometry.KeepsAspect(box));
    }

    [Fact]
    public void HandlePointsSitOnTheBox()
    {
        var size = new SizeD(200, 100);
        Assert.Equal(new PointD(0, 0), CanvasGeometry.HandlePoint(Handle.TopLeft, size));
        Assert.Equal(new PointD(100, 0), CanvasGeometry.HandlePoint(Handle.Top, size));
        Assert.Equal(new PointD(200, 50), CanvasGeometry.HandlePoint(Handle.Right, size));
        Assert.Equal(new PointD(200, 100), CanvasGeometry.HandlePoint(Handle.BottomRight, size));
        Assert.Equal(-45, CanvasGeometry.Angle(new PointD(0, 0), new PointD(1, -1)), 9);
    }

    [Fact]
    public void RotationSnapping()
    {
        Assert.Equal(45, CanvasGeometry.SnapRotation(43, shift: false));
        Assert.Equal(40, CanvasGeometry.SnapRotation(40, shift: false));
        Assert.Equal(-90, CanvasGeometry.SnapRotation(-91.5, shift: false));
        Assert.Equal(45, CanvasGeometry.SnapRotation(40, shift: true));
        Assert.Equal(30, CanvasGeometry.SnapRotation(37, shift: true));
        Assert.Equal(15, CanvasGeometry.SnapRotation(7.5, shift: true)); // halves round away from zero, like Swift
    }

    [Fact]
    public void RotatingAboutAGroupPivot()
    {
        var rotated = CanvasGeometry.Rotated(box, new PointD(0, 0), 90);
        Assert.Equal(90, rotated.Rotation);
        Assert.True(Math.Abs(rotated.Center.X - -150) < 1e-9 && Math.Abs(rotated.Center.Y - 200) < 1e-9);
        var twice = CanvasGeometry.Rotated(CanvasGeometry.Rotated(box, box.Center, 170), box.Center, 30);
        Assert.Equal(-160, twice.Rotation, 9);
        Assert.Equal(box.Center, twice.Center);
    }

    [Fact]
    public void GroupResizeScalesAboutTheOppositeCorner()
    {
        var bounds = new RectD(0, 0, 100, 50);
        var (factor, anchor) = CanvasGeometry.GroupScale(Handle.BottomRight, new PointD(200, 60), bounds);
        Assert.Equal(new PointD(0, 0), anchor);
        Assert.Equal(2, factor);
        var member = new Element(new RectD(10, 10, 20, 20), new TextContent("A") { FontSize = 10 });
        var scaled = CanvasGeometry.ScaledInGroup(member, anchor, factor);
        Assert.Equal(new RectD(20, 20, 40, 40), scaled.Frame);
        Assert.Equal(20, ((TextContent)scaled.Content).FontSize);
        Assert.Equal(0.02, CanvasGeometry.GroupScale(Handle.TopLeft, new PointD(100, 50), bounds).Factor);
    }

    [Fact]
    public void SnapResizeMovesOnlyTheDraggedEdges()
    {
        var (snapped, guides) = CanvasGeometry.SnapResize(box, Handle.BottomRight, [303], [198], threshold: 6);
        Assert.Equal(new RectD(100, 100, 203, 98), snapped.Frame);
        Assert.Equal([new SnapGuide(true, 303), new SnapGuide(false, 198)], guides);
        var (left, _) = CanvasGeometry.SnapResize(box, Handle.Left, [97], [0], threshold: 6);
        Assert.Equal(new RectD(97, 100, 203, 100), left.Frame);
        var text = new Element(new RectD(0, 0, 100, 40), new TextContent("Hi"));
        var (textSnapped, textGuides) = CanvasGeometry.SnapResize(text, Handle.BottomRight, [], [42], threshold: 6);
        Assert.Equal(text.Frame, textSnapped.Frame); // text height follows its content
        Assert.Empty(textGuides);
    }

    [Fact]
    public void ScaledAndOffsetElementsAreCopies()
    {
        var shape = new Element(new RectD(10, 20, 30, 40), new ShapeContent(ShapeKind.Rectangle) { CornerRadius = 4, Stroke = new Stroke(RGBAColor.Black, 2) })
        {
            Shadow = new Shadow { Blur = 10, OffsetX = 2, OffsetY = 4 },
        };
        var scaled = shape.Scaled(2, new PointD(10, 20));
        Assert.Equal(new RectD(10, 20, 60, 80), scaled.Frame);
        var content = (ShapeContent)scaled.Content;
        Assert.Equal(8, content.CornerRadius);
        Assert.Equal(4, content.Stroke!.Width);
        Assert.Equal(20, scaled.Shadow!.Blur);
        Assert.Equal(8, scaled.Shadow.OffsetY);
        Assert.Equal(2, ((ShapeContent)shape.Content).Stroke!.Width);
        Assert.Equal(10, shape.Shadow!.Blur);
        Assert.Equal(new RectD(15, 15, 30, 40), shape.OffsetBy(5, -5).Frame);
        Assert.Equal(shape.Id, scaled.Id);
    }

    [Fact]
    public void PlacingFitsSixtyPercentOfTheArtboard()
    {
        var result = new SvgImportResult
        {
            Size = new SizeD(1000, 500),
            Elements = [new Element(new RectD(0, 0, 1000, 500), new ShapeContent(ShapeKind.Rectangle))],
        };
        var placed = ElementPlacement.Place(result, new SizeD(500, 500), new PointD(250, 250));
        Assert.Equal(new RectD(100, 175, 300, 150), placed.Single().Frame);
        var small = new SvgImportResult { Elements = [new Element(new RectD(5, 5, 10, 10), new ShapeContent(ShapeKind.Ellipse))] };
        Assert.Equal(new RectD(45, 45, 10, 10), ElementPlacement.Place(small, new SizeD(500, 500), new PointD(50, 50)).Single().Frame);
    }
}

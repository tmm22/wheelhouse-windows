using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Core.Tests;

/// The same cases as the Mac's CropGeometryTests.
public class CropGeometryTests
{
    static Element Photo(RectD frame, RectD? crop = null, double rotation = 0, bool flipX = false, bool flipY = false) =>
        new(frame, new ImageContent(Guid.NewGuid(), new SizeD(400, 200)) { Crop = crop ?? RectD.Unit })
        {
            Rotation = rotation, FlipX = flipX, FlipY = flipY,
        };

    static RectD CropOf(Element element) => ((ImageContent)element.Content).Crop;

    /// The whole image's corners on the page (to check the picture itself didn't move).
    static PointD[] ImageCorners(Element element)
    {
        var full = CropGeometry.Layout(element)!.Value.Image;
        return new[] { new PointD(full.MinX, full.MinY), new PointD(full.MaxX, full.MinY),
                       new PointD(full.MaxX, full.MaxY), new PointD(full.MinX, full.MaxY) }
            .Select(p => CropGeometry.ToDesign(p, element)).ToArray();
    }

    static void AssertClose(PointD[] a, PointD[] b)
    {
        Assert.Equal(a.Length, b.Length);
        Assert.True(a.Zip(b).All(p => p.First.DistanceTo(p.Second) < 1e-6),
                    $"{string.Join(", ", a)} vs {string.Join(", ", b)}");
    }

    static void AssertClose(RectD a, RectD b)
    {
        bool close = Math.Abs(a.MinX - b.MinX) < 1e-6 && Math.Abs(a.MinY - b.MinY) < 1e-6 &&
                     Math.Abs(a.Width - b.Width) < 1e-6 && Math.Abs(a.Height - b.Height) < 1e-6;
        Assert.True(close, $"{a} vs {b}");
    }

    [Fact]
    public void LayoutShowsTheWholeImageAroundTheFrame()
    {
        var e = Photo(new RectD(100, 100, 100, 50), crop: new RectD(0.1, 0.2, 0.5, 0.5));
        var layout = CropGeometry.Layout(e)!.Value;
        AssertClose(layout.Crop, new RectD(0, 0, 100, 50));
        AssertClose(layout.Image, new RectD(-20, -20, 200, 100));
        // Flipped, the hidden strip on the image's left shows on the right.
        var flipped = CropGeometry.Layout(Photo(e.Frame, crop: new RectD(0.1, 0.2, 0.5, 0.5), flipX: true))!.Value;
        AssertClose(flipped.Image, new RectD(-80, -20, 200, 100));
        // Applying the layout unchanged gives the element back.
        var again = CropGeometry.Apply(layout, e);
        AssertClose(again.Frame, e.Frame);
        AssertClose(CropOf(again), CropOf(e));
        // Only images have a crop.
        Assert.Null(CropGeometry.Layout(new Element(new RectD(0, 0, 10, 10), new ShapeContent(ShapeKind.Rectangle))));
    }

    [Fact]
    public void DraggingAnEdgeCropsWithoutMovingThePicture()
    {
        var e = Photo(new RectD(100, 100, 200, 100));
        var layout = CropGeometry.Layout(e)!.Value;
        var cropped = CropGeometry.Apply(CropGeometry.ResizeCrop(layout, Handle.Left, new PointD(50, 9), keepAspect: false), e);
        AssertClose(cropped.Frame, new RectD(150, 100, 150, 100));
        AssertClose(CropOf(cropped), new RectD(0.25, 0, 0.75, 1));
        AssertClose(ImageCorners(cropped), ImageCorners(e));
        // The original is untouched.
        AssertClose(CropOf(e), RectD.Unit);

        // On a mirrored image the on-screen left edge is the image's right.
        var flipped = Photo(e.Frame, flipX: true);
        var f = CropGeometry.Apply(CropGeometry.ResizeCrop(layout, Handle.Left, new PointD(50, 0), keepAspect: false), flipped);
        AssertClose(f.Frame, new RectD(150, 100, 150, 100));
        AssertClose(CropOf(f), new RectD(0, 0, 0.75, 1));
    }

    [Fact]
    public void RotatedImagesCropInTheirOwnDirection()
    {
        var e = Photo(new RectD(100, 100, 200, 100), rotation: 90);
        var layout = CropGeometry.Layout(e)!.Value;
        var cropped = CropGeometry.Apply(CropGeometry.ResizeCrop(layout, Handle.Right, new PointD(-100, 0), keepAspect: false), e);
        AssertClose(cropped.Frame, new RectD(150, 50, 100, 100));
        AssertClose(CropOf(cropped), new RectD(0, 0, 0.5, 1));
        AssertClose(ImageCorners(cropped), ImageCorners(e));
        // A point under the pointer maps into the element's space and back.
        var p = new PointD(210, 130);
        var local = CropGeometry.ToLocal(p, e);
        Assert.True(CropGeometry.ToDesign(local, e).DistanceTo(p) < 1e-9);
    }

    [Fact]
    public void CropStaysInsideTheImageAndAboveTheMinimum()
    {
        var layout = new CropLayout(new RectD(0, 0, 200, 100), new RectD(50, 0, 100, 100));
        AssertClose(CropGeometry.ResizeCrop(layout, Handle.Left, new PointD(-500, 0), keepAspect: false).Crop,
                    new RectD(0, 0, 150, 100));
        AssertClose(CropGeometry.ResizeCrop(layout, Handle.Right, new PointD(-1000, 0), keepAspect: false).Crop,
                    new RectD(50, 0, CropGeometry.MinimumSize, 100));
        AssertClose(CropGeometry.ResizeCrop(layout, Handle.Bottom, new PointD(0, 300), keepAspect: false).Crop, layout.Crop);
    }

    [Fact]
    public void CornersCanKeepProportions()
    {
        var layout = new CropLayout(new RectD(0, 0, 200, 100), new RectD(0, 0, 200, 100));
        AssertClose(CropGeometry.ResizeCrop(layout, Handle.BottomRight, new PointD(-100, -10), keepAspect: true).Crop,
                    new RectD(0, 0, 180, 90));
        // Growing is limited by the image.
        var small = new CropLayout(layout.Image, new RectD(100, 50, 40, 20));
        AssertClose(CropGeometry.ResizeCrop(small, Handle.TopLeft, new PointD(-500, -500), keepAspect: true).Crop,
                    new RectD(0, 0, 140, 70));
        // Without keeping proportions, a corner moves both edges freely.
        AssertClose(CropGeometry.ResizeCrop(layout, Handle.BottomRight, new PointD(-100, -10), keepAspect: false).Crop,
                    new RectD(0, 0, 100, 90));
    }

    [Fact]
    public void SlidingTheImageKeepsTheCropCovered()
    {
        var layout = new CropLayout(new RectD(0, 0, 200, 100), new RectD(50, 0, 100, 100));
        AssertClose(CropGeometry.MoveImage(layout, new PointD(-30, 0)).Image, new RectD(-30, 0, 200, 100));
        AssertClose(CropGeometry.MoveImage(layout, new PointD(100, 30)).Image, new RectD(50, 0, 200, 100));
        AssertClose(CropGeometry.MoveImage(layout, new PointD(-100, 0)).Image, new RectD(-50, 0, 200, 100));

        // On the page the frame stays put and the picture moves under it.
        var e = Photo(new RectD(100, 100, 100, 100), crop: new RectD(0.25, 0, 0.5, 1));
        var moved = CropGeometry.Apply(CropGeometry.MoveImage(CropGeometry.Layout(e)!.Value, new PointD(25, 0)), e);
        AssertClose(moved.Frame, e.Frame);
        AssertClose(CropOf(moved), new RectD(0.125, 0, 0.5, 1));
    }

    [Fact]
    public void ScalingTheImageKeepsItsShapeAndCoversTheCrop()
    {
        var layout = new CropLayout(new RectD(0, 0, 200, 100), new RectD(50, 25, 100, 50));
        AssertClose(CropGeometry.ScaleImage(layout, Handle.BottomRight, new PointD(200, 0)).Image,
                    new RectD(0, 0, 400, 200));
        AssertClose(CropGeometry.ScaleImage(layout, Handle.BottomRight, new PointD(-150, -80)).Image,
                    new RectD(0, 0, 150, 75));
        AssertClose(CropGeometry.ScaleImage(layout, Handle.TopLeft, new PointD(-200, 0)).Image,
                    new RectD(-200, -100, 400, 200));
        // Scaling up makes the picture bigger on the page, so less of it shows in the same frame.
        var e = Photo(new RectD(0, 0, 200, 100));
        var start = CropGeometry.ResizeCrop(CropGeometry.Layout(e)!.Value, Handle.Right, new PointD(-100, 0), keepAspect: false);
        var zoomed = CropGeometry.Apply(CropGeometry.ScaleImage(start, Handle.BottomRight, new PointD(200, 0)), e);
        AssertClose(zoomed.Frame, new RectD(0, 0, 100, 100));
        AssertClose(CropOf(zoomed), new RectD(0, 0, 0.25, 0.5));
    }

    [Fact]
    public void AspectRatios()
    {
        var layout = new CropLayout(new RectD(0, 0, 200, 100), new RectD(0, 0, 200, 100));
        AssertClose(CropGeometry.Fitting(layout, 1).Crop, new RectD(50, 0, 100, 100));
        AssertClose(CropGeometry.Fitting(layout, 4).Crop, new RectD(0, 25, 200, 50));
        var offCentre = new CropLayout(layout.Image, new RectD(0, 0, 20, 20));
        AssertClose(CropGeometry.Fitting(offCentre, 1).Crop, new RectD(0, 0, 100, 100));
        AssertClose(CropGeometry.Reset(offCentre).Crop, layout.Image);
        Assert.Null(CropAspect.Free.Ratio(new SizeD(400, 300)));
        Assert.Equal(4.0 / 3, CropAspect.Original.Ratio(new SizeD(400, 300)));
        Assert.Equal(9.0 / 16, CropAspect.Story9x16.Ratio(SizeD.Zero));
        Assert.Equal(11, CropAspectExtensions.AllCases.Count);
        Assert.Equal("Square (1:1)", CropAspect.Square.DisplayName());
    }
}

using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Editor.Tests;

/// Cropping on the canvas, as on the Mac (and in Canva): double-click or Enter starts it, the crop's
/// corners and edges crop, the photo slides and scales behind the crop, and Enter, Escape or a
/// click elsewhere finishes. Every drag is one "Crop" undo step.
public class CanvasCropTests
{
    /// A 400 × 200 photo at (100, 100) on a canvas at 100% (view = design + 100).
    static (CanvasHarness H, Element Photo) Setup(Action<Element>? change = null)
    {
        var h = new CanvasHarness().AtActualSize();
        var photo = Make.Image(Guid.NewGuid(), 100, 100, 400, 200);
        change?.Invoke(photo);
        h.Add(photo);
        return (h, photo);
    }

    static RectD CropOf(Element element) => ((ImageContent)element.Content).Crop;

    /// The whole picture's corners on the page (to check it didn't move).
    static PointD[] ImageCorners(Element element)
    {
        var full = CropGeometry.Layout(element)!.Value.Image;
        return CropGeometry.Corners.Select(c => CropGeometry.ToDesign(CropGeometry.HandlePoint(c, full), element)).ToArray();
    }

    static void AssertClose(RectD expected, RectD actual)
    {
        bool close = Math.Abs(expected.X - actual.X) < 1e-6 && Math.Abs(expected.Y - actual.Y) < 1e-6 &&
                     Math.Abs(expected.Width - actual.Width) < 1e-6 && Math.Abs(expected.Height - actual.Height) < 1e-6;
        Assert.True(close, $"expected {expected}, got {actual}");
    }

    static void AssertClose(PointD[] expected, PointD[] actual) =>
        Assert.True(expected.Zip(actual).All(p => p.First.DistanceTo(p.Second) < 1e-6),
                    $"expected {string.Join(", ", expected)}, got {string.Join(", ", actual)}");

    [Fact]
    public void DoubleClickStartsCroppingAndDraggingAnEdgeCropsWithoutMovingThePicture()
    {
        var (h, photo) = Setup();
        using var _ = h;
        h.Click(photo.Center);
        h.Click(photo.Center, clicks: 2);
        Assert.Equal(photo.Id, h.Model.CroppingImageId);
        Assert.Null(h.Model.CutoutElementId);
        Assert.Equal([photo.Id], h.Model.Selection);
        Assert.Equal(CropAspect.Free, h.Model.CropAspect);
        Assert.Contains("Press Enter when done", h.Model.Toast);
        // The crop's own handles replace the selection handles.
        Assert.Null(h.Canvas.Chrome());
        Assert.Null(h.Canvas.HandleAt(new PointD(500, 300)));
        Assert.Equal(CropHit.Resize(Handle.BottomRight), h.Canvas.CropHitAt(new PointD(500, 300)));
        Assert.Equal(CropHit.Resize(Handle.Right), h.Canvas.CropHitAt(new PointD(502, 200)));
        h.Move(new PointD(500, 200));
        Assert.Equal(CanvasCursor.ResizeHorizontal, h.Canvas.Cursor);

        h.Drag(new PointD(500, 200), new PointD(400, 215), release: false);
        Assert.Equal(CanvasDragKind.Crop, h.Canvas.DragKind);
        Assert.Contains(photo.Id, h.Canvas.LiveElementIds);
        Assert.Equal("300 × 200 px", h.Canvas.Badge?.Text);
        Assert.Equal(CanvasCursor.ResizeHorizontal, h.Canvas.Cursor);
        h.Up(new PointD(400, 215));
        var cropped = h.E(photo.Id);
        AssertClose(new RectD(100, 100, 300, 200), cropped.Frame);
        AssertClose(new RectD(0, 0, 0.75, 1), CropOf(cropped));
        AssertClose(ImageCorners(photo), ImageCorners(cropped));
        Assert.Equal("Crop", h.Undo.UndoActionName);
        Assert.Null(h.Canvas.Badge);
        Assert.Equal(photo.Id, h.Model.CroppingImageId);

        // Undo puts the photo back and keeps cropping; redo crops again.
        h.Model.Undo();
        Assert.Equal(photo.Frame, h.E(photo.Id).Frame);
        Assert.Equal(RectD.Unit, CropOf(h.E(photo.Id)));
        Assert.Equal(photo.Id, h.Model.CroppingImageId);
        h.Model.Redo();
        AssertClose(new RectD(100, 100, 300, 200), h.E(photo.Id).Frame);
    }

    [Fact]
    public void EnterStartsAndFinishesCroppingAndEscapeOrAClickElsewhereFinishesToo()
    {
        var (h, photo) = Setup();
        using var _ = h;
        var other = h.Add(Make.Rect(700, 600, 100, 100));
        h.Click(photo.Center);
        Assert.True(h.Key(CanvasKey.Enter));
        Assert.Equal(photo.Id, h.Model.CroppingImageId);
        Assert.True(h.Key(CanvasKey.Enter));
        Assert.Null(h.Model.CroppingImageId);
        Assert.Equal([photo.Id], h.Model.Selection);

        // Escape finishes, keeping the photo selected and the crop as it is.
        h.Key(CanvasKey.Enter);
        h.Drag(new PointD(100, 200), new PointD(150, 200));
        Assert.True(h.Key(CanvasKey.Escape));
        Assert.Null(h.Model.CroppingImageId);
        Assert.Equal([photo.Id], h.Model.Selection);
        AssertClose(new RectD(150, 100, 350, 200), h.E(photo.Id).Frame);

        // Double-clicking the photo while cropping finishes.
        h.Key(CanvasKey.Enter);
        h.Click(h.E(photo.Id).Center);
        h.Click(h.E(photo.Id).Center, clicks: 2);
        Assert.Null(h.Model.CroppingImageId);
        Assert.Equal([photo.Id], h.Model.Selection);

        // A click on empty canvas finishes and deselects; a click on another element selects it.
        h.Key(CanvasKey.Enter);
        h.Click(new PointD(900, 300));
        Assert.Null(h.Model.CroppingImageId);
        Assert.Empty(h.Model.Selection);
        h.Model.BeginCropping(photo.Id);
        h.Click(other.Center);
        Assert.Null(h.Model.CroppingImageId);
        Assert.Equal([other.Id], h.Model.Selection);
        // Enter on a shape does nothing.
        Assert.False(h.Key(CanvasKey.Enter));
    }

    [Fact]
    public void EscapeDuringACropDragPutsItBackAndKeepsCropping()
    {
        var (h, photo) = Setup();
        using var _ = h;
        h.Model.BeginCropping(photo.Id);
        h.Drag(new PointD(300, 300), new PointD(300, 250), release: false);
        Assert.Equal(150, h.E(photo.Id).Frame.Height, 1e-9);
        Assert.True(h.Key(CanvasKey.Escape));
        Assert.Equal(photo.Frame, h.E(photo.Id).Frame);
        Assert.Equal(photo.Id, h.Model.CroppingImageId);
        Assert.False(h.Undo.CanUndo && h.Undo.UndoActionName == "Crop");
    }

    [Fact]
    public void RotatedPhotosCropAlongTheirOwnEdges()
    {
        var (h, photo) = Setup(p => { p.Frame = new RectD(100, 100, 200, 100); p.Rotation = 90; });
        using var _ = h;
        h.Model.BeginCropping(photo.Id);
        // Rotated a quarter turn, the photo's right edge is at the bottom on screen.
        var edge = CropGeometry.ToDesign(new PointD(200, 50), photo);
        Assert.Equal(new PointD(200, 250), new PointD(Math.Round(edge.X, 9), Math.Round(edge.Y, 9)));
        h.Move(edge);
        Assert.Equal(CanvasCursor.ResizeVertical, h.Canvas.Cursor);
        h.Drag(edge, new PointD(200, 150));
        var cropped = h.E(photo.Id);
        AssertClose(new RectD(150, 50, 100, 100), cropped.Frame);
        AssertClose(new RectD(0, 0, 0.5, 1), CropOf(cropped));
        AssertClose(ImageCorners(photo), ImageCorners(cropped));
    }

    [Fact]
    public void MirroredPhotosCropTheEdgeThatIsOnScreen()
    {
        var (h, photo) = Setup(p => p.FlipX = true);
        using var _ = h;
        h.Model.BeginCropping(photo.Id);
        h.Drag(new PointD(100, 200), new PointD(200, 200));
        var cropped = h.E(photo.Id);
        AssertClose(new RectD(200, 100, 300, 200), cropped.Frame);
        // The screen's left edge is the image's right.
        AssertClose(new RectD(0, 0, 0.75, 1), CropOf(cropped));
        AssertClose(ImageCorners(photo), ImageCorners(cropped));
    }

    [Fact]
    public void DraggingThePhotoSlidesItBehindTheCrop()
    {
        var (h, photo) = Setup();
        using var _ = h;
        h.Model.BeginCropping(photo.Id);
        h.Drag(new PointD(500, 200), new PointD(300, 200));
        var cropped = h.E(photo.Id);
        AssertClose(new RectD(100, 100, 200, 200), cropped.Frame);

        // Outside the crop but on the picture still grabs the picture; beyond it is outside.
        Assert.Equal(CropHit.Pan, h.Canvas.CropHitAt(new PointD(420, 200)));
        Assert.Null(h.Canvas.CropHitAt(new PointD(600, 200)));
        h.Move(new PointD(200, 200));
        Assert.Equal(CanvasCursor.Pan, h.Canvas.Cursor);

        h.Drag(new PointD(200, 200), new PointD(150, 230), release: false);
        Assert.Null(h.Canvas.Badge);
        Assert.Equal(CanvasCursor.Pan, h.Canvas.Cursor);
        h.Up(new PointD(150, 230));
        var slid = h.E(photo.Id);
        AssertClose(cropped.Frame, slid.Frame);
        // 50 to the left of 400 is 1/8 of the picture; it can't move down (no picture above the crop).
        AssertClose(new RectD(0.125, 0, 0.5, 1), CropOf(slid));
        Assert.Equal("Crop", h.Undo.UndoActionName);

        // It never uncovers the crop.
        h.Drag(new PointD(200, 200), new PointD(700, 200));
        AssertClose(new RectD(0, 0, 0.5, 1), CropOf(h.E(photo.Id)));
    }

    [Fact]
    public void ThePicturesCornersScaleIt()
    {
        var (h, photo) = Setup();
        using var _ = h;
        h.Model.BeginCropping(photo.Id);
        h.Drag(new PointD(500, 200), new PointD(300, 200));
        // The picture's bottom-right corner is outside the crop now.
        Assert.Equal(CropHit.Scale(Handle.BottomRight), h.Canvas.CropHitAt(new PointD(500, 300)));
        h.Move(new PointD(500, 300));
        Assert.Equal(CanvasCursor.ResizeDiagonalDown, h.Canvas.Cursor);
        h.Drag(new PointD(500, 300), new PointD(700, 300), release: false);
        Assert.Equal("600 × 300 px", h.Canvas.Badge?.Text);
        h.Up(new PointD(700, 300));
        var zoomed = h.E(photo.Id);
        AssertClose(new RectD(100, 100, 200, 200), zoomed.Frame);
        AssertClose(new RectD(0, 0, 1.0 / 3, 2.0 / 3), CropOf(zoomed));
        // Scaling down stops once the picture just covers the crop.
        h.Drag(new PointD(700, 400), new PointD(100, 100));
        var smallest = CropGeometry.Layout(h.E(photo.Id))!.Value;
        AssertClose(new RectD(0, 0, 400, 200), smallest.Image);
    }

    [Fact]
    public void ShiftKeepsTheCropsProportionsOnCorners()
    {
        var (h, photo) = Setup();
        using var _ = h;
        h.Model.BeginCropping(photo.Id);
        h.Drag(new PointD(500, 300), new PointD(400, 290), release: false);
        AssertClose(new RectD(100, 100, 300, 190), h.E(photo.Id).Frame);
        // Pressing Shift during the drag re-applies it straight away.
        h.Canvas.ModifiersChanged(CanvasModifiers.Shift);
        AssertClose(new RectD(100, 100, 380, 190), h.E(photo.Id).Frame);
        h.Up(new PointD(400, 290), CanvasModifiers.Shift);
        AssertClose(new RectD(100, 100, 380, 190), h.E(photo.Id).Frame);
        Assert.Equal("Crop", h.Undo.UndoActionName);
    }

    [Fact]
    public void AspectRatiosFitTheLargestCropAndKeepItsShape()
    {
        var (h, photo) = Setup();
        using var _ = h;
        h.Model.BeginCropping(photo.Id);
        h.Model.SetCropAspect(CropAspect.Square);
        Assert.Equal(CropAspect.Square, h.Model.CropAspect);
        var square = h.E(photo.Id);
        AssertClose(new RectD(200, 100, 200, 200), square.Frame);
        AssertClose(new RectD(0.25, 0, 0.5, 1), CropOf(square));
        Assert.Equal("Crop", h.Undo.UndoActionName);

        // With a fixed shape there are no edge bars, and corners keep the shape without Shift.
        Assert.Equal(CropHit.Pan, h.Canvas.CropHitAt(new PointD(200, 200)));
        h.Drag(new PointD(200, 100), new PointD(250, 150));
        AssertClose(new RectD(250, 150, 150, 150), h.E(photo.Id).Frame);

        // Starting again goes back to freeform; Reset shows the whole picture.
        h.Model.EndCropping();
        h.Model.BeginCropping(photo.Id);
        Assert.Equal(CropAspect.Free, h.Model.CropAspect);
        h.Model.SetCropAspect(CropAspect.Square);
        Assert.Equal(CropAspect.Square, h.Model.CropAspect);
        h.Model.ResetCrop(photo.Id);
        Assert.Equal(CropAspect.Free, h.Model.CropAspect);
        AssertClose(photo.Frame, h.E(photo.Id).Frame);
        Assert.Equal(RectD.Unit, CropOf(h.E(photo.Id)));
        Assert.Equal("Reset Crop", h.Undo.UndoActionName);
    }

    [Fact]
    public void ArrowKeysSlideThePhotoInOneUndoStep()
    {
        var (h, photo) = Setup();
        using var _ = h;
        h.Model.BeginCropping(photo.Id);
        h.Model.SetCropAspect(CropAspect.Square);
        var square = h.E(photo.Id);
        Assert.True(h.Key(CanvasKey.Left));
        Assert.True(h.Key(CanvasKey.Right, CanvasModifiers.Shift));
        var nudged = h.E(photo.Id);
        Assert.Equal(square.Frame, nudged.Frame);
        // The picture moved 9 to the right, so 9/400 less shows on its left.
        AssertClose(new RectD(0.25 - 9.0 / 400, 0, 0.5, 1), CropOf(nudged));
        Assert.Equal("Crop", h.Undo.UndoActionName);
        h.Model.Undo();
        Assert.Equal(CropOf(square), CropOf(h.E(photo.Id)));
        // Without crop mode, the arrows move the photo as usual.
        h.Model.EndCropping();
        h.Key(CanvasKey.Right);
        Assert.Equal(square.Frame.X + 1, h.E(photo.Id).Frame.X, 1e-9);
    }

    [Fact]
    public void CroppingEndsWhenThePhotoCanNoLongerBeCropped()
    {
        var (h, photo) = Setup();
        using var _ = h;
        var other = h.Add(Make.Rect(700, 600, 100, 100));
        h.Model.BeginCropping(photo.Id);
        h.Model.Select(other.Id);
        Assert.Null(h.Model.CroppingImageId);

        h.Model.BeginCropping(photo.Id);
        h.Model.ToggleLocked(photo.Id);
        Assert.Null(h.Model.CroppingImageId);
        // Locked photos don't crop: double-clicking just selects them.
        h.Model.BeginCropping(photo.Id);
        Assert.Null(h.Model.CroppingImageId);
        h.Model.DeselectAll();
        h.Click(photo.Center, clicks: 2);
        Assert.Null(h.Model.CroppingImageId);
        Assert.Equal([photo.Id], h.Model.Selection);
        Assert.False(h.Key(CanvasKey.Enter));
        h.Model.ToggleLocked(photo.Id);

        h.Model.BeginCropping(photo.Id);
        h.Model.Update(photo.Id, "Hide", e => e.IsHidden = true);
        Assert.Null(h.Model.CroppingImageId);
        h.Model.Undo();

        h.Model.BeginCropping(photo.Id);
        h.Key(CanvasKey.Delete);
        Assert.Null(h.Model.CroppingImageId);
        h.Model.Undo();

        // Shapes and text can't be cropped.
        h.Model.BeginCropping(other.Id);
        Assert.Null(h.Model.CroppingImageId);
        Assert.False(EditorModel.CanCrop(other));
    }

    [Fact]
    public void FingersGetBiggerCropTargets()
    {
        var (h, photo) = Setup();
        using var _ = h;
        h.Model.BeginCropping(photo.Id);
        var near = new PointD(500 + 16, 300 + 3);
        Assert.Null(h.Canvas.CropHitAt(near, PointerKind.Mouse));
        Assert.Equal(CropHit.Resize(Handle.BottomRight), h.Canvas.CropHitAt(near, PointerKind.Touch));
        // The edge band is wider for fingers too.
        Assert.Equal(CropHit.Pan, h.Canvas.CropHitAt(new PointD(300, 290), PointerKind.Mouse));
        Assert.Equal(CropHit.Resize(Handle.Bottom), h.Canvas.CropHitAt(new PointD(300, 290), PointerKind.Touch));
    }

    [Fact]
    public void ContextMenuOffersCropAndDoneCropping()
    {
        var (h, photo) = Setup();
        using var _ = h;
        var menu = h.Canvas.ContextMenu(h.V(photo.Center));
        Assert.Equal(("Crop", CanvasMenuCommand.Crop), (menu[0].Title, menu[0].Command!.Value));
        h.Model.BeginCropping(photo.Id);
        menu = CanvasMenu.Items(h.Model);
        Assert.Equal("Done Cropping", menu[0].Title);
    }
}

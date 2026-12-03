using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Editor.Tests;

/// Frames on the canvas, as on the Mac: dragging a photo onto a frame puts it in (one undo step),
/// photo files and bitmaps dropped on a frame go in, and double-click or Enter adjusts the photo
/// (drag to slide, corners or + and − to zoom, arrows to nudge; Enter, Escape, a double-click or a
/// click elsewhere finishes). An empty frame asks for a photo instead.
public class CanvasFrameTests
{
    /// A 400 × 400 circle frame at (100, 100) on a canvas at 100% (view = design + 100); with a
    /// photo, a 200 × 100 one (so it fills the circle as 800 × 400 and can slide sideways).
    static (CanvasHarness H, Element Frame) Setup(bool withPhoto)
    {
        var h = new CanvasHarness().AtActualSize();
        var asset = Guid.NewGuid();
        var photo = withPhoto ? new FramePhoto(asset, new SizeD(200, 100)) : null;
        if (withPhoto) h.Model.Perform("Asset", d => d.Assets[asset] = [1, 2, 3]);
        var frame = h.Add(new Element(new RectD(100, 100, 400, 400), new FrameContent(new FrameShape(FrameShapeKind.Circle), photo), "Circle Frame"));
        return (h, frame);
    }

    static FrameContent F(CanvasHarness h, Guid id) => (FrameContent)h.E(id).Content;

    static RectD PhotoRect(CanvasHarness h, Guid id)
    {
        var element = h.E(id);
        var frame = (FrameContent)element.Content;
        return FrameGeometry.PhotoRect(frame.Photo!, FrameGeometry.LayoutFor(frame, element.Frame.Size).WindowBox);
    }

    [Fact]
    public void DraggingAPhotoOntoAFramePutsItInAsOneStep()
    {
        var (h, frame) = Setup(withPhoto: false);
        using var _ = h;
        var asset = Guid.NewGuid();
        var image = h.Add(Make.Image(asset, 600, 600, 200, 100));
        var announced = new List<string>();
        h.Canvas.Announced += (_, text) => announced.Add(text);
        var token = h.Undo.StateToken;

        h.Click(image.Center);
        h.Drag(image.Center, frame.Center, release: false);
        Assert.Equal(frame.Id, h.Canvas.FrameDropTargetId);
        // While dragging, the frame shows the photo and the photo itself fades.
        var shown = h.Canvas.DisplayedDesign;
        Assert.Equal(asset, ((FrameContent)shown.FindElement(frame.Id)!.Content).Photo!.AssetId);
        Assert.Equal(0.35, shown.FindElement(image.Id)!.Opacity, 6);
        Assert.Null(F(h, frame.Id).Photo); // the model hasn't changed yet

        h.Up(frame.Center);
        Assert.Null(h.Canvas.FrameDropTargetId);
        Assert.Null(h.Model.Design.FindElement(image.Id));
        Assert.Equal(asset, F(h, frame.Id).Photo!.AssetId);
        Assert.Equal([frame.Id], h.Model.Selection);
        Assert.Equal("Put Photo in Frame", h.Undo.UndoActionName);
        Assert.Contains(announced, a => a.Contains("frame", StringComparison.OrdinalIgnoreCase));

        // One undo puts the photo back where it was and empties the frame.
        h.Model.Undo();
        Assert.Equal(token, h.Undo.StateToken);
        Assert.Equal(image.Frame, h.E(image.Id).Frame);
        Assert.Null(F(h, frame.Id).Photo);
    }

    [Fact]
    public void DraggingAPhotoAwayFromFramesJustMovesIt()
    {
        var (h, frame) = Setup(withPhoto: false);
        using var _ = h;
        var image = h.Add(Make.Image(Guid.NewGuid(), 600, 600, 200, 100));
        h.Click(image.Center);
        h.Drag(image.Center, frame.Center, release: false);
        Assert.Equal(frame.Id, h.Canvas.FrameDropTargetId);
        h.DragTo(frame.Center, new PointD(700, 100));
        Assert.Null(h.Canvas.FrameDropTargetId);
        h.Up(new PointD(700, 100));
        Assert.Equal(ElementKind.Image, h.E(image.Id).Kind);
        Assert.Equal("Move", h.Undo.UndoActionName);

        // Locked frames and shapes don't take photos.
        h.Model.Update(frame.Id, "Lock", e => e.IsLocked = true);
        Assert.Null(h.Canvas.FrameTarget(frame.Center));
    }

    [Fact]
    public void DoubleClickAdjustsThePhotoWhichSlidesZoomsAndNudges()
    {
        var (h, frame) = Setup(withPhoto: true);
        using var _ = h;
        h.Click(frame.Center);
        h.Click(frame.Center, clicks: 2);
        Assert.Equal(frame.Id, h.Model.AdjustingFrameId);
        Assert.Null(h.Canvas.Chrome()); // the photo's own handles replace the selection handles
        Assert.Equal(FramePhotoHit.Pan, h.Canvas.FramePhotoHitAt(frame.Center));

        // Dragging slides the photo: one "Move Photo" step.
        var before = PhotoRect(h, frame.Id);
        h.Drag(new PointD(300, 300), new PointD(350, 300), release: false);
        Assert.Equal(CanvasDragKind.FramePhoto, h.Canvas.DragKind);
        h.Up(new PointD(350, 300));
        Assert.Equal(before.X + 50, PhotoRect(h, frame.Id).X, 6);
        Assert.Equal("Move Photo", h.Undo.UndoActionName);
        h.Model.Undo();
        Assert.Equal(before.X, PhotoRect(h, frame.Id).X, 6);
        Assert.Equal(frame.Id, h.Model.AdjustingFrameId);

        // Dragging a corner of the photo zooms it, showing the zoom.
        var corner = h.Canvas.FramePhotoCorner(Handle.BottomRight)!.Value;
        Assert.Equal(FramePhotoHit.Scale(Handle.BottomRight), h.Canvas.FramePhotoHitAt(corner));
        h.Drag(corner, new PointD(corner.X + 80, corner.Y + 40), release: false);
        Assert.EndsWith("%", h.Canvas.Badge?.Text);
        h.Up(new PointD(corner.X + 80, corner.Y + 40));
        Assert.True(F(h, frame.Id).Photo!.Zoom > 1.05);
        Assert.Equal("Move Photo", h.Undo.UndoActionName);
        h.Model.Undo();

        // + and − zoom (one step while pressed in a row); Ctrl or Alt leave them to the window.
        Assert.True(h.Key(CanvasKey.Plus));
        Assert.True(h.Key(CanvasKey.Plus));
        Assert.Equal(1.21, F(h, frame.Id).Photo!.Zoom, 6);
        Assert.True(h.Key(CanvasKey.Minus));
        Assert.Equal(1.1, F(h, frame.Id).Photo!.Zoom, 6);
        Assert.Equal("Zoom Photo", h.Undo.UndoActionName);
        h.Model.Undo();
        Assert.Equal(1, F(h, frame.Id).Photo!.Zoom, 6);
        Assert.False(h.Key(CanvasKey.Plus, CanvasModifiers.Control));

        // The arrow keys slide the photo, not the frame.
        Assert.True(h.Key(CanvasKey.Right, CanvasModifiers.Shift));
        Assert.Equal(before.X + 10, PhotoRect(h, frame.Id).X, 6);
        Assert.Equal(frame.Frame, h.E(frame.Id).Frame);
        Assert.Equal("Move Photo", h.Undo.UndoActionName);

        // Enter finishes; then + and − are the window's again.
        Assert.True(h.Key(CanvasKey.Enter));
        Assert.Null(h.Model.AdjustingFrameId);
        Assert.NotNull(h.Canvas.Chrome());
        Assert.False(h.Key(CanvasKey.Plus));
    }

    [Fact]
    public void AdjustingEndsWithEscapeADoubleClickOrAClickElsewhere()
    {
        var (h, frame) = Setup(withPhoto: true);
        using var _ = h;
        h.Model.Select(frame.Id);
        Assert.True(h.Key(CanvasKey.Enter));
        Assert.Equal(frame.Id, h.Model.AdjustingFrameId);
        Assert.True(h.Key(CanvasKey.Escape));
        Assert.Null(h.Model.AdjustingFrameId);
        Assert.Equal([frame.Id], h.Model.Selection);

        h.Model.BeginAdjustingFrame(frame.Id);
        h.Click(frame.Center, clicks: 2);
        Assert.Null(h.Model.AdjustingFrameId);

        h.Model.BeginAdjustingFrame(frame.Id);
        h.Click(new PointD(800, 800));
        Assert.Null(h.Model.AdjustingFrameId);
        Assert.Empty(h.Model.Selection);
    }

    [Fact]
    public void AnEmptyFrameAsksForAPhoto()
    {
        var (h, frame) = Setup(withPhoto: false);
        using var _ = h;
        var asked = new List<Guid>();
        h.Model.CanvasCommands.ChoosePhotoForFrame = asked.Add;
        h.Click(frame.Center);
        h.Click(frame.Center, clicks: 2);
        Assert.Equal([frame.Id], asked);
        Assert.Null(h.Model.AdjustingFrameId);
        Assert.True(h.Key(CanvasKey.Enter));
        Assert.Equal([frame.Id, frame.Id], asked);

        // Not for locked frames.
        h.Model.Update(frame.Id, "Lock", e => e.IsLocked = true);
        h.Model.Select(frame.Id);
        Assert.False(h.Key(CanvasKey.Enter));
        Assert.Equal(2, asked.Count);
    }

    [Fact]
    public void PhotoFilesAndBitmapsDroppedOnAFrameGoIn()
    {
        var (h, frame) = Setup(withPhoto: false);
        using var _ = h;
        var path = h.Env.PathFor("beach.jpg");
        File.WriteAllBytes(path, [7, 7, 7]);
        var file = new MemoryPasteboard { Files = [path] };

        // Hovering a frame outlines it; elsewhere, only the canvas is highlighted.
        h.Canvas.DragOver(h.V(frame.Center), file);
        Assert.Equal(frame.Id, h.Canvas.FrameDropTargetId);
        Assert.True(h.Canvas.DropHighlight);
        h.Canvas.DragOver(h.V(new PointD(800, 800)), file);
        Assert.Null(h.Canvas.FrameDropTargetId);
        h.Canvas.DragOver(h.V(frame.Center), file);
        h.Canvas.DropHighlight = false; // the drag left the canvas
        Assert.Null(h.Canvas.FrameDropTargetId);

        int count = h.Model.Design.Elements.Count;
        Assert.True(h.Canvas.Drop(h.V(frame.Center), file));
        Assert.Equal(count, h.Model.Design.Elements.Count);
        Assert.Equal([7, 7, 7], h.Model.Design.Assets[F(h, frame.Id).Photo!.AssetId]);
        Assert.Equal("Put Photo in Frame", h.Undo.UndoActionName);

        var bitmap = new MemoryPasteboard { Image = [8, 8] };
        Assert.True(h.Canvas.Drop(h.V(frame.Center), bitmap));
        Assert.Equal([8, 8], h.Model.Design.Assets[F(h, frame.Id).Photo!.AssetId]);
        Assert.Equal("Replace Photo", h.Undo.UndoActionName);

        // An SVG isn't a photo: it is added as artwork where it lands.
        var svg = new MemoryPasteboard { Svg = [1] };
        h.Canvas.DragOver(h.V(frame.Center), svg);
        Assert.Null(h.Canvas.FrameDropTargetId);
    }

    /// The canvas draws outside borders beyond the frame, the placeholder of an empty frame, the
    /// outline of the frame a photo is dragged over, and, while adjusting, the rest of the photo
    /// faded outside the frame.
    [Fact]
    public void FramesPaintOnTheCanvas()
    {
        using var h = new CanvasHarness().AtActualSize();
        var orange = RGBAColor.BrandOrange;
        var bordered = h.Add(new Element(new RectD(100, 100, 300, 300),
            new FrameContent(new FrameShape(FrameShapeKind.Circle), border: new FrameBorder(orange, 20, FrameBorderPosition.Outside)), "Bordered"));
        var empty = h.Add(new Element(new RectD(500, 100, 200, 200), new FrameContent(new FrameShape(FrameShapeKind.Rectangle)), "Empty"));
        var asset = Guid.NewGuid();
        var filled = h.Add(new Element(new RectD(200, 500, 200, 200),
            new FrameContent(new FrameShape(FrameShapeKind.Rectangle), new FramePhoto(asset, new SizeD(200, 100))), "Filled"));
        h.Model.Perform("Photo", d => d.Assets[asset] = CanvasSnapshots.Photo(200, 100));

        SKColor At(SKImage image, PointD design)
        {
            var view = h.V(design);
            return CanvasSnapshots.Pixel(image, (int)Math.Round(view.X), (int)Math.Round(view.Y));
        }
        static bool IsWhite(SKColor c) => c.Red > 250 && c.Green > 250 && c.Blue > 250;

        using var painter = new CanvasPainter(h.Canvas);
        using (var image = painter.Snapshot())
        {
            CanvasSnapshots.Save(image, "frames-canvas.png");
            var border = At(image, new PointD(250, 90)); // 10 px above the circle, inside its outside border
            Assert.True(Math.Abs(border.Red - 227) < 8 && Math.Abs(border.Green - 94) < 8 && Math.Abs(border.Blue - 65) < 8, $"{border}");
            Assert.False(IsWhite(At(image, empty.Center)), "an empty frame shows its placeholder on the canvas");
            Assert.True(IsWhite(At(image, new PointD(filled.Frame.MinX - 20, filled.Center.Y))));
        }

        // A photo dragged over the empty frame outlines it.
        h.Canvas.DragOver(h.V(empty.Center), new MemoryPasteboard { Image = [1] });
        using (var image = painter.Snapshot())
        {
            var edge = At(image, new PointD(empty.Frame.MinX, empty.Center.Y));
            Assert.True(edge.Blue > edge.Red + 40, $"drop outline {edge}");
        }
        h.Canvas.DropHighlight = false;

        // Adjusting: the photo that doesn't show (it fills 400 × 200 across the 200 px frame) is drawn faded outside.
        h.Model.BeginAdjustingFrame(filled.Id);
        using (var image = painter.Snapshot())
        {
            CanvasSnapshots.Save(image, "frames-adjust.png");
            Assert.False(IsWhite(At(image, new PointD(filled.Frame.MinX - 50, filled.Center.Y))), "the hidden part of the photo shows faded");
        }
        Assert.NotNull(bordered);
    }

    [Fact]
    public void TheCanvasMenuOffersFrameCommands()
    {
        var (h, frame) = Setup(withPhoto: true);
        using var _ = h;
        var menu = h.Canvas.ContextMenu(h.V(frame.Center));
        Assert.Equal(["Adjust Photo", "Replace Photo…", "Detach Photo", "Add Cut Line", "-"], menu.Take(5).Select(i => i.Title));
        h.Model.BeginAdjustingFrame(frame.Id);
        Assert.Equal("Done Adjusting", h.Canvas.ContextMenu(h.V(frame.Center))[0].Title);
        h.Model.EndAdjustingFrame();
        h.Model.RemovePhoto(frame.Id);
        Assert.Equal(["Choose Photo…", "Add Cut Line", "-"], h.Canvas.ContextMenu(h.V(frame.Center)).Take(3).Select(i => i.Title));

        var image = h.Add(Make.Image(Guid.NewGuid(), 600, 600));
        h.Model.Selection = new HashSet<Guid> { frame.Id, image.Id };
        var both = h.Canvas.ContextMenu(h.V(image.Center));
        Assert.Equal(CanvasMenuCommand.PutPhotoInFrame, both[0].Command);
        Assert.Equal("frame", CanvasDescriptions.KindName(ElementKind.Frame));
    }
}

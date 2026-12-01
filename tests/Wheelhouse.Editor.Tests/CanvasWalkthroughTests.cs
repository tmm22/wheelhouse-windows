using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Editor.Tests;

/// The canvas checks of the Mac's DebugAutomation walkthrough, driven through the controller with
/// simulated pointer and keyboard input on the same demo design (logo, tagline, star, photo),
/// zoomed to fit a 1440 × 900 window's canvas area, with snapping off.
public class CanvasWalkthroughTests
{
    sealed record Demo(CanvasHarness H, Element Logo, Element Text, Element Star, Element Photo);

    static Demo MakeDemo()
    {
        var h = new CanvasHarness();
        var model = h.Model;
        var logo = FakeImporter.Vector(300, 150).Elements[0];
        logo.Frame = new RectD(540 - 150, 300 - 75, 300, 150);
        model.Add([logo], null, "Add Logo");
        model.AddText(TextPreset.BrandCombos[1], new PointD(540, 620), edit: false);
        model.AddShape(ShapeKind.Star, new PointD(880, 880));
        model.ImportData([1, 2, 3], "photo", new PointD(260, 860));
        model.Selection = new HashSet<Guid> { logo.Id };
        model.Update(logo.Id, "Rotate", e => e.Rotation = -4);
        model.SnappingEnabled = false;
        model.CanvasCommands.ZoomToFit!();
        var elements = model.Design.Elements;
        return new Demo(h, elements[0], elements.First(e => e.Kind == ElementKind.Text),
                        elements.First(e => e.Kind == ElementKind.Shape), elements.First(e => e.Kind == ElementKind.Image));
    }

    [Fact]
    public void ClickSelects()
    {
        var (h, _, _, star, _) = MakeDemo();
        using var _h = h;
        h.Model.DeselectAll();
        h.Click(star.Center);
        Assert.Equal([star.Id], h.Model.Selection);
    }

    [Fact]
    public void DragMovesAndUndoRestoresAndRedoReapplies()
    {
        var (h, _, _, star, _) = MakeDemo();
        using var _h = h;
        h.Model.DeselectAll();
        h.Drag(star.Center, new PointD(star.Center.X - 120, star.Center.Y - 60));
        var moved = h.E(star.Id);
        Assert.Equal(star.Frame.MinX - 120, moved.Frame.MinX, 1e-6);
        Assert.Equal(star.Frame.MinY - 60, moved.Frame.MinY, 1e-6);
        Assert.Equal("Move", h.Undo.UndoActionName);

        h.Model.Undo();
        Assert.Equal(star.Frame, h.E(star.Id).Frame);
        h.Model.Redo();
        Assert.Equal(moved.Frame, h.E(star.Id).Frame);
        h.Model.Undo();
    }

    [Fact]
    public void HandleResizes()
    {
        var (h, _, _, star, _) = MakeDemo();
        using var _h = h;
        h.Model.Selection = new HashSet<Guid> { star.Id };
        var corner = new PointD(star.Frame.MaxX, star.Frame.MaxY);
        h.Drag(corner, new PointD(corner.X + 60, corner.Y + 30));
        var resized = h.E(star.Id);
        Assert.Equal(star.Frame.Width + 60, resized.Frame.Width, 1e-6);
        Assert.Equal(star.Frame.Origin, resized.Frame.Origin);
        Assert.Equal("Resize", h.Undo.UndoActionName);
        h.Model.Undo();
        Assert.Equal(star.Frame, h.E(star.Id).Frame);
    }

    [Fact]
    public void RotateHandleRotatesTo90Degrees()
    {
        var (h, _, _, star, _) = MakeDemo();
        using var _h = h;
        h.Model.Selection = new HashSet<Guid> { star.Id };
        // The rotate knob sits 28 points above the top edge, as on the Mac.
        var top = new PointD(star.Frame.MidX, star.Frame.MinY);
        var knob = new PointD(top.X, top.Y - 28 / h.Viewport.Zoom);
        Assert.Equal(knob.Y, h.Canvas.RotateKnobPoint!.Value.Y, 1e-6);
        h.Drag(knob, new PointD(star.Frame.MaxX + 200, star.Frame.MidY));
        Assert.Equal(90, h.E(star.Id).Rotation, 0.5);
        Assert.Equal("Rotate", h.Undo.UndoActionName);
        h.Model.Undo();
        Assert.Equal(0, h.E(star.Id).Rotation);
    }

    [Fact]
    public void MarqueeFromThePasteboardSelectsWhatItTouches()
    {
        var (h, _, _, star, _) = MakeDemo();
        using var _h = h;
        h.Model.DeselectAll();
        var start = new PointD(h.Model.Design.Size.Width + 40, h.Model.Design.Size.Height + 40);
        h.Drag(start, star.Center, release: false);
        Assert.NotNull(h.Canvas.MarqueeRect);
        Assert.Contains(star.Id, h.Model.Selection);
        h.Up(star.Center);
        Assert.Null(h.Canvas.MarqueeRect);
        Assert.Contains(star.Id, h.Model.Selection);
    }

    [Fact]
    public void ShiftArrowNudgesTen()
    {
        var (h, _, _, star, _) = MakeDemo();
        using var _h = h;
        h.Model.Selection = new HashSet<Guid> { star.Id };
        Assert.True(h.Key(CanvasKey.Right, CanvasModifiers.Shift));
        Assert.Equal(star.Frame.MinX + 10, h.E(star.Id).Frame.MinX, 1e-9);
        Assert.True(h.Key(CanvasKey.Left));
        Assert.Equal(star.Frame.MinX + 9, h.E(star.Id).Frame.MinX, 1e-9);
        h.Model.Undo();
        Assert.Equal(star.Frame, h.E(star.Id).Frame);
    }

    [Fact]
    public void DoubleClickEditsTextTypingUpdatesItAndUndoTakesItBack()
    {
        var (h, _, text, _, _) = MakeDemo();
        using var _h = h;
        h.Click(text.Center);
        h.Click(text.Center, clicks: 2);
        Assert.Equal(text.Id, h.Model.EditingTextId);
        var editor = h.Canvas.TextEditing;
        Assert.NotNull(editor);
        Assert.Equal(text.Id, editor.ElementId);
        Assert.Equal("Made for every chair", editor.Text);

        editor.SetText("Built for you");
        Assert.Equal("Built for you", ((TextContent)h.E(text.Id).Content).Text);
        h.Model.EndTextEditing(commit: true);
        Assert.Null(h.Canvas.TextEditing);
        Assert.False(editor.IsActive);
        Assert.Equal("Built for you", ((TextContent)h.E(text.Id).Content).Text);
        Assert.Equal("Built for you", h.E(text.Id).Name);
        Assert.Equal("Edit Text", h.Undo.UndoActionName);

        h.Model.Undo();
        Assert.Equal("Made for every chair", ((TextContent)h.E(text.Id).Content).Text);
    }

    [Fact]
    public void PasteAddsAndSelectsAndUndoRemoves()
    {
        var (h, _, _, star, _) = MakeDemo();
        using var _h = h;
        int count = h.Model.Design.Elements.Count;
        var contents = ElementClipboard.Copy([star], h.Model.Design, h.Env.Preferences)!;
        var board = new MemoryPasteboard { Elements = contents.Elements };
        Assert.True(ElementClipboard.Paste(h.Model, board));
        Assert.Equal(count + 1, h.Model.Design.Elements.Count);
        Assert.Single(h.Model.Selection);
        Assert.DoesNotContain(star.Id, h.Model.Selection);
        h.Model.Undo();
        Assert.Equal(count, h.Model.Design.Elements.Count);

        // Dropping the same payload on the canvas places it where it lands.
        var target = new PointD(300, 300);
        Assert.True(h.Canvas.Drop(h.V(target), board));
        var dropped = h.Model.SingleSelection!;
        Assert.Equal(target.X, dropped.Frame.MidX, 1e-6);
        Assert.Equal(target.Y, dropped.Frame.MidY, 1e-6);
        Assert.Equal("Paste", h.Undo.UndoActionName);
    }
}

using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Editor.Tests;

public class CanvasSelectionTests
{
    [Fact]
    public void ShiftAndCtrlClickToggleAndPlainClickNarrowsAMultipleSelection()
    {
        using var h = new CanvasHarness().AtActualSize();
        var a = h.Add(Make.Rect(100, 100, 100, 100, "A"));
        var b = h.Add(Make.Rect(300, 100, 100, 100, "B"));
        var c = h.Add(Make.Rect(500, 100, 100, 100, "C"));

        h.Click(a.Center);
        h.Click(b.Center, CanvasModifiers.Shift);
        h.Click(c.Center, CanvasModifiers.Control);
        Assert.Equal(new HashSet<Guid> { a.Id, b.Id, c.Id }, h.Model.Selection);

        // Toggling off happens on release…
        h.Down(b.Center, CanvasModifiers.Control);
        Assert.Contains(b.Id, h.Model.Selection);
        h.Up(b.Center, CanvasModifiers.Control);
        Assert.Equal(new HashSet<Guid> { a.Id, c.Id }, h.Model.Selection);

        // …so Shift-dragging a selected element moves the whole selection instead.
        h.Model.SnappingEnabled = false;
        h.Drag(a.Center, new PointD(a.Center.X, a.Center.Y + 50), CanvasModifiers.Shift);
        Assert.Equal(new HashSet<Guid> { a.Id, c.Id }, h.Model.Selection);
        Assert.Equal(150, h.E(a.Id).Frame.Y, 1e-9);
        Assert.Equal(150, h.E(c.Id).Frame.Y, 1e-9);

        // A plain click on one member selects just that one.
        h.Click(h.E(c.Id).Center);
        Assert.Equal([c.Id], h.Model.Selection);
    }

    [Fact]
    public void ClickingEmptySpaceDeselectsUnlessExtending()
    {
        using var h = new CanvasHarness().AtActualSize();
        var a = h.Add(Make.Rect(100, 100, 100, 100));
        h.Click(a.Center);
        h.Click(new PointD(700, 700), CanvasModifiers.Shift);
        Assert.Equal([a.Id], h.Model.Selection);
        h.Click(new PointD(700, 700));
        Assert.Empty(h.Model.Selection);
    }

    [Fact]
    public void HitTestingFollowsRotationAndTolerance()
    {
        using var h = new CanvasHarness().AtActualSize();
        var bar = h.Add(Make.Rect(340, 520, 400, 40));
        h.Model.Update(bar.Id, "Rotate", e => e.Rotation = 45);
        // Inside the unrotated box but outside the rotated bar…
        Assert.Null(h.Canvas.ElementAt(new PointD(360, 530)));
        // …and on the rotated bar's diagonal.
        Assert.Equal(bar.Id, h.Canvas.ElementAt(new PointD(450, 450))?.Id);

        var box = h.Add(Make.Rect(100, 100, 200, 200));
        Assert.Equal(box.Id, h.Canvas.ElementAt(new PointD(98, 150))?.Id);
        Assert.Null(h.Canvas.ElementAt(new PointD(95, 150)));
        // Fingers get a wider target.
        Assert.Equal(box.Id, h.Canvas.ElementAt(new PointD(95, 150), PointerKind.Touch)?.Id);
        // At 50% the same screen tolerance covers twice the design distance.
        h.Viewport.ZoomTo(0.5);
        Assert.Equal(box.Id, h.Canvas.ElementAt(new PointD(95, 150))?.Id);
    }

    [Fact]
    public void ThinLinesGetALargerTarget()
    {
        using var h = new CanvasHarness().AtActualSize();
        var line = h.Add(new Element(new RectD(100, 100, 300, 4), new ShapeContent(ShapeKind.Line)));
        Assert.Equal(line.Id, h.Canvas.ElementAt(new PointD(200, 112))?.Id);
        Assert.Null(h.Canvas.ElementAt(new PointD(200, 115)));
    }

    [Fact]
    public void HiddenElementsAreSkippedAndLockedOnesSelectButDontMove()
    {
        using var h = new CanvasHarness().AtActualSize();
        h.Model.SnappingEnabled = false;
        var below = h.Add(Make.Rect(100, 100, 200, 200, "Below"));
        var hidden = h.Add(Make.Rect(100, 100, 200, 200, "Hidden"));
        h.Model.ToggleHidden(hidden.Id);
        h.Click(below.Center);
        Assert.Equal([below.Id], h.Model.Selection);

        // Marquees skip hidden elements too.
        h.Drag(new PointD(50, 50), new PointD(350, 350));
        Assert.Equal([below.Id], h.Model.Selection);

        var locked = h.Add(Make.Rect(500, 500, 100, 100, "Locked"));
        h.Model.ToggleLocked(locked.Id);
        h.Click(locked.Center);
        Assert.Equal([locked.Id], h.Model.Selection);
        var chrome = h.Canvas.Chrome()!;
        Assert.Empty(chrome.Handles);
        Assert.Null(chrome.RotateKnob);
        Assert.Equal(locked.Id, chrome.LockedElement?.Id);
        Assert.Null(h.Canvas.HandleAt(new PointD(600, 600)));

        h.Drag(locked.Center, new PointD(locked.Center.X + 80, locked.Center.Y));
        Assert.Equal(locked.Frame, h.E(locked.Id).Frame);
        Assert.Equal(CanvasDragKind.None, h.Canvas.DragKind);
    }

    [Fact]
    public void SeeThroughPartsOfCutOutImagesLetClicksThrough()
    {
        using var h = new CanvasHarness().AtActualSize();
        var under = h.Add(Make.Rect(100, 100, 50, 50, "Under"));
        var maskId = Guid.NewGuid();
        var image = new Element(new RectD(100, 100, 200, 100), new ImageContent(Guid.NewGuid(), new SizeD(40, 20), maskId));
        h.Model.Add([image], new Dictionary<Guid, byte[]> { [maskId] = CanvasSnapshots.Mask(40, 20, rightHalf: true) }, "Add");

        Assert.Equal(under.Id, h.Canvas.ElementAt(new PointD(120, 120))?.Id);   // transparent, something below
        Assert.Equal(image.Id, h.Canvas.ElementAt(new PointD(120, 180))?.Id);   // transparent, nothing below: picked by its box
        Assert.Equal(image.Id, h.Canvas.ElementAt(new PointD(250, 150))?.Id);   // the kept half
    }

    [Fact]
    public void TabStepsThroughVisibleElementsAndWraps()
    {
        using var h = new CanvasHarness().AtActualSize();
        var a = h.Add(Make.Rect(100, 100, 50, 50, "A"));
        var hidden = h.Add(Make.Rect(200, 100, 50, 50, "Hidden"));
        var c = h.Add(Make.Rect(300, 100, 50, 50, "C"));
        h.Model.ToggleHidden(hidden.Id);
        var said = new List<string>();
        h.Canvas.Announced += (_, text) => said.Add(text);

        Assert.True(h.Key(CanvasKey.Tab));
        Assert.Equal([a.Id], h.Model.Selection);
        Assert.True(h.Key(CanvasKey.Tab));
        Assert.Equal([c.Id], h.Model.Selection);
        Assert.True(h.Key(CanvasKey.Tab));
        Assert.Equal([a.Id], h.Model.Selection);
        Assert.True(h.Key(CanvasKey.Tab, CanvasModifiers.Shift));
        Assert.Equal([c.Id], h.Model.Selection);
        Assert.StartsWith("C, shape, x 300 px, y 100 px, 50 by 50 px", said[^1]);
        Assert.EndsWith(", selected", said[^1]);

        // Ctrl+Tab is left alone so it can move focus out of the canvas.
        Assert.False(h.Key(CanvasKey.Tab, CanvasModifiers.Control));
        h.Model.DeselectAll();
        Assert.True(h.Key(CanvasKey.Tab, CanvasModifiers.Shift));
        Assert.Equal([c.Id], h.Model.Selection);
    }

    [Fact]
    public void TabScrollsTheNewSelectionIntoView()
    {
        using var h = new CanvasHarness().AtActualSize();
        h.Viewport.ZoomTo(2);
        h.Viewport.SetOrigin(new PointD(0, 0));
        var far = h.Add(Make.Rect(900, 900, 100, 100));
        Assert.False(h.Viewport.VisibleRect.Contains(far.BoundingBox));
        h.Key(CanvasKey.Tab);
        Assert.True(h.Viewport.VisibleRect.Contains(far.BoundingBox));
    }

    [Fact]
    public void EscapeAndDeleteAndArrowsWithoutSelection()
    {
        using var h = new CanvasHarness().AtActualSize();
        var a = h.Add(Make.Rect(100, 100, 50, 50));
        Assert.False(h.Key(CanvasKey.Escape));
        Assert.False(h.Key(CanvasKey.Delete));
        // With nothing selected the arrow keys scroll the view.
        var origin = h.Viewport.Origin;
        Assert.True(h.Key(CanvasKey.Down));
        Assert.Equal(origin.Y + 40, h.Viewport.Origin.Y, 1e-9);
        Assert.True(h.Key(CanvasKey.PageDown));
        Assert.True(h.Viewport.Origin.Y > origin.Y + 40);

        h.Click(a.Center);
        Assert.True(h.Key(CanvasKey.Escape));
        Assert.Empty(h.Model.Selection);
        h.Click(a.Center);
        Assert.True(h.Key(CanvasKey.Backspace));
        Assert.Empty(h.Model.Design.Elements);
        Assert.Equal("Delete", h.Undo.UndoActionName);
        Assert.False(h.Key(CanvasKey.Left, CanvasModifiers.Control));
    }

    [Fact]
    public void ArrowNudgesMergeIntoOneMoveAndSkipLockedElements()
    {
        using var h = new CanvasHarness().AtActualSize();
        var a = h.Add(Make.Rect(100, 100, 50, 50));
        var locked = h.Add(Make.Rect(300, 100, 50, 50));
        h.Model.ToggleLocked(locked.Id);
        h.Model.Selection = new HashSet<Guid> { a.Id, locked.Id };
        h.Key(CanvasKey.Right);
        h.Key(CanvasKey.Down, CanvasModifiers.Shift);
        h.Key(CanvasKey.Up);
        Assert.Equal(new RectD(101, 109, 50, 50), h.E(a.Id).Frame);
        Assert.Equal(locked.Frame, h.E(locked.Id).Frame);
        h.Model.Undo();
        Assert.Equal(a.Frame, h.E(a.Id).Frame);
    }
}

public class CanvasDragTests
{
    [Fact]
    public void DragNeedsToPassTheThresholdAndUsesOneUndoStep()
    {
        using var h = new CanvasHarness().AtActualSize();
        h.Model.SnappingEnabled = false;
        var a = h.Add(Make.Rect(100, 100, 100, 100));
        h.Down(a.Center);
        h.Move(new PointD(a.Center.X + 2, a.Center.Y + 1));
        Assert.Equal(CanvasDragKind.Pending, h.Canvas.DragKind);
        Assert.Equal(a.Frame, h.E(a.Id).Frame);
        h.Move(new PointD(a.Center.X + 30, a.Center.Y));
        Assert.Equal(CanvasDragKind.Move, h.Canvas.DragKind);
        Assert.Equal(CanvasCursor.Move, h.Canvas.Cursor);
        Assert.Equal("130, 100", h.Canvas.Badge?.Text);
        Assert.Contains(a.Id, h.Canvas.LiveElementIds);
        h.Up(new PointD(a.Center.X + 30, a.Center.Y));
        Assert.Equal(130, h.E(a.Id).Frame.X, 1e-9);
        Assert.Null(h.Canvas.Badge);
        Assert.Empty(h.Canvas.LiveElementIds);

        Assert.Equal("Move", h.Undo.UndoActionName);
        h.Model.Undo();
        Assert.Equal(a.Frame, h.E(a.Id).Frame);
    }

    [Fact]
    public void ShiftConstrainsToTheLongerAxisAndCanBePressedMidDrag()
    {
        using var h = new CanvasHarness().AtActualSize();
        h.Model.SnappingEnabled = false;
        var a = h.Add(Make.Rect(100, 100, 100, 100));
        h.Drag(a.Center, new PointD(a.Center.X + 80, a.Center.Y + 20), release: false);
        Assert.Equal(new PointD(180, 120), h.E(a.Id).Frame.Origin);
        h.Canvas.ModifiersChanged(CanvasModifiers.Shift);
        Assert.Equal(new PointD(180, 100), h.E(a.Id).Frame.Origin);
        h.Up(new PointD(a.Center.X + 80, a.Center.Y + 20), CanvasModifiers.Shift);
        Assert.Equal(new PointD(180, 100), h.E(a.Id).Frame.Origin);
    }

    [Theory]
    [InlineData(CanvasModifiers.Alt)]
    [InlineData(CanvasModifiers.Control)]
    public void CtrlOrAltDragDuplicatesAsOneUndoStep(CanvasModifiers modifier)
    {
        using var h = new CanvasHarness().AtActualSize();
        h.Model.SnappingEnabled = false;
        var a = h.Add(Make.Rect(100, 100, 100, 100));
        h.Click(a.Center);
        h.Undo.RemoveAllActions();
        h.Drag(a.Center, new PointD(a.Center.X + 200, a.Center.Y), modifier);

        Assert.Equal(2, h.Model.Design.Elements.Count);
        Assert.Equal(a.Frame, h.E(a.Id).Frame);
        var copy = h.Model.SingleSelection!;
        Assert.NotEqual(a.Id, copy.Id);
        Assert.Equal(300, copy.Frame.X, 1e-9);
        Assert.Equal("Duplicate", h.Undo.UndoActionName);

        h.Model.Undo();
        Assert.Single(h.Model.Design.Elements);
        Assert.Equal([a.Id], h.Model.Selection);
        Assert.False(h.Undo.CanUndo);
    }

    [Fact]
    public void EscapeMidDragPutsEverythingBack()
    {
        using var h = new CanvasHarness().AtActualSize();
        h.Model.SnappingEnabled = false;
        var a = h.Add(Make.Rect(100, 100, 100, 100));
        var b = h.Add(Make.Rect(600, 600, 50, 50));
        h.Click(a.Center);
        h.Undo.RemoveAllActions();

        h.Drag(a.Center, new PointD(400, 400), CanvasModifiers.Alt, release: false);
        Assert.Equal(3, h.Model.Design.Elements.Count);
        Assert.True(h.Key(CanvasKey.Escape));
        Assert.Equal(CanvasDragKind.None, h.Canvas.DragKind);
        Assert.Equal(2, h.Model.Design.Elements.Count);
        Assert.Equal(a.Frame, h.E(a.Id).Frame);
        Assert.Equal([a.Id], h.Model.Selection);
        Assert.False(h.Undo.CanUndo);
        // The release after cancelling does nothing.
        h.Up(new PointD(400, 400));
        Assert.Equal(a.Frame, h.E(a.Id).Frame);

        // Cancelling a marquee restores the selection it started from.
        h.Drag(new PointD(700, 700), new PointD(580, 580), CanvasModifiers.Shift, release: false);
        Assert.Equal(new HashSet<Guid> { a.Id, b.Id }, h.Model.Selection);
        Assert.True(h.Canvas.CancelDrag());
        Assert.Equal([a.Id], h.Model.Selection);
        Assert.Null(h.Canvas.MarqueeRect);
    }

    [Fact]
    public void MovesSnapToTheArtboardAndOtherElementsUnlessCtrlIsPressedDuringTheDrag()
    {
        using var h = new CanvasHarness().AtActualSize();
        var a = h.Add(Make.Rect(100, 100, 200, 200));
        // Centre 538 is within 6 points of the artboard's centre line (540).
        h.Drag(a.Center, new PointD(a.Center.X + 338, a.Center.Y), release: false);
        Assert.Equal(440, h.E(a.Id).Frame.X, 1e-9);
        Assert.Contains(new SnapGuide(true, 540), h.Canvas.Guides);
        h.Canvas.ModifiersChanged(CanvasModifiers.Control);
        Assert.Equal(438, h.E(a.Id).Frame.X, 1e-9);
        Assert.Empty(h.Canvas.Guides);
        h.Up(new PointD(a.Center.X + 338, a.Center.Y), CanvasModifiers.Control);
        Assert.Empty(h.Canvas.Guides);

        // A Ctrl-drag duplicate still snaps while Ctrl stays down from the start…
        h.Model.Undo();
        h.Drag(a.Center, new PointD(a.Center.X + 338, a.Center.Y), CanvasModifiers.Control, release: false);
        Assert.Equal(440, h.Model.SingleSelection!.Frame.X, 1e-9);
        // …and releasing then pressing Ctrl again turns snapping off.
        h.Canvas.ModifiersChanged(CanvasModifiers.None);
        h.Canvas.ModifiersChanged(CanvasModifiers.Control);
        Assert.Equal(438, h.Model.SingleSelection!.Frame.X, 1e-9);
        h.Up(new PointD(a.Center.X + 338, a.Center.Y), CanvasModifiers.Control);
        Assert.Equal(100, h.E(a.Id).Frame.X, 1e-9);

        // Snapping to other elements' edges, at the current zoom's distance.
        h.Model.Undo();
        var b = h.Add(Make.Rect(600, 600, 100, 100));
        h.Drag(a.Center, new PointD(a.Center.X + 397, a.Center.Y), release: false); // centre 597 → 600, right edge 697 → 700
        Assert.Equal(500, h.E(a.Id).Frame.X, 1e-9);
        Assert.Contains(h.Canvas.Guides, g => g.IsVertical && (g.Position == b.Frame.MinX || g.Position == b.Frame.MaxX));
        h.Up(new PointD(a.Center.X + 397, a.Center.Y));
    }

    [Fact]
    public void MovingShowsDistancesAndSnapsToMatchingGaps()
    {
        using var h = new CanvasHarness().AtActualSize();
        h.Add(Make.Rect(140, 440, 160, 160));
        h.Add(Make.Rect(400, 440, 160, 160));
        var c = h.Add(Make.Rect(760, 440, 160, 160));
        // 97 left takes the gap beside B to 103; the A–B gap is 100, so it snaps to that.
        h.Drag(c.Center, new PointD(c.Center.X - 97, c.Center.Y), release: false);
        Assert.Equal(660, h.E(c.Id).Frame.X, 1e-9);
        var spacing = h.Canvas.Spacing;
        Assert.Contains(new SpacingMeasurement(true, 560, 660, 520, SpacingKind.Neighbour), spacing);
        Assert.Contains(new SpacingMeasurement(true, 300, 400, 520, SpacingKind.MatchingGap), spacing);
        Assert.Contains(new SpacingMeasurement(true, 820, 1080, 520, SpacingKind.Edge), spacing);
        Assert.Contains(new SpacingMeasurement(false, 0, 440, 740, SpacingKind.Edge), spacing);
        Assert.Equal("100 px", h.Canvas.SpacingLabel(spacing.First(m => m.Kind == SpacingKind.Neighbour)));

        // Ctrl turns snapping off; the distances still show, but the gaps no longer match.
        h.Canvas.ModifiersChanged(CanvasModifiers.Control);
        Assert.Equal(663, h.E(c.Id).Frame.X, 1e-9);
        Assert.Contains(new SpacingMeasurement(true, 560, 663, 520, SpacingKind.Neighbour), h.Canvas.Spacing);
        Assert.DoesNotContain(h.Canvas.Spacing, m => m.Kind == SpacingKind.MatchingGap);
        h.Up(new PointD(c.Center.X - 97, c.Center.Y), CanvasModifiers.Control);
        Assert.Empty(h.Canvas.Spacing);

        // Resizing doesn't show them.
        h.Click(h.E(c.Id).Center);
        h.Drag(new PointD(823, 520), new PointD(850, 520), release: false);
        Assert.Empty(h.Canvas.Spacing);
        h.Up(new PointD(850, 520));
    }

    [Fact]
    public void ResizeKeepsProportionsByKindShiftInvertsAndAltResizesFromTheCentre()
    {
        using var h = new CanvasHarness().AtActualSize();
        h.Model.SnappingEnabled = false;
        var rect = h.Add(Make.Rect(100, 100, 200, 100));
        h.Click(rect.Center);
        h.Drag(new PointD(300, 150), new PointD(350, 150), CanvasModifiers.Alt);
        Assert.Equal(new RectD(50, 100, 300, 100), h.E(rect.Id).Frame);
        Assert.Equal("Resize", h.Undo.UndoActionName);

        var image = h.Add(Make.Image(Guid.NewGuid(), 500, 500, 200, 100));
        h.Click(image.Center);
        Assert.Equal(CanvasCursor.ResizeDiagonalDown, CanvasController.ResizeCursor(Handle.BottomRight, 0));
        h.Drag(new PointD(700, 600), new PointD(800, 600));
        Assert.Equal(new SizeD(300, 150), h.E(image.Id).Frame.Size);
        h.Model.Undo();
        h.Drag(new PointD(700, 600), new PointD(800, 600), CanvasModifiers.Shift);
        Assert.Equal(new SizeD(300, 100), h.E(image.Id).Frame.Size);
    }

    [Fact]
    public void ResizeSnapsMovingEdges()
    {
        using var h = new CanvasHarness().AtActualSize();
        var rect = h.Add(Make.Rect(100, 100, 200, 100));
        h.Click(rect.Center);
        h.Drag(new PointD(300, 150), new PointD(537, 150), release: false);
        Assert.Equal(440, h.E(rect.Id).Frame.Width, 1e-9);
        Assert.Contains(new SnapGuide(true, 540), h.Canvas.Guides);
        Assert.Equal("440 × 100 px", h.Canvas.Badge?.Text);
        h.Up(new PointD(537, 150));
    }

    [Fact]
    public void ShiftRotatesInFifteenDegreeSteps()
    {
        using var h = new CanvasHarness().AtActualSize();
        var a = h.Add(Make.Rect(300, 300, 200, 100));
        h.Click(a.Center);
        var knob = h.Canvas.RotateKnobPoint!.Value;
        var pivot = a.Center;
        // 20° clockwise from straight up.
        double angle = (-90 + 20) * Math.PI / 180;
        var target = new PointD(pivot.X + Math.Cos(angle) * 200, pivot.Y + Math.Sin(angle) * 200);
        h.Down(knob);
        h.DragTo(knob, target, CanvasModifiers.Shift);
        Assert.Equal(15, h.E(a.Id).Rotation, 1e-6);
        Assert.Equal("15°", h.Canvas.Badge?.Text);
        h.Canvas.ModifiersChanged(CanvasModifiers.None);
        Assert.Equal(20, h.E(a.Id).Rotation, 1e-6);
        h.Up(target);
    }

    [Fact]
    public void GroupHandlesScaleAndRotateTheUnlockedMembers()
    {
        using var h = new CanvasHarness().AtActualSize();
        h.Model.SnappingEnabled = false;
        var a = h.Add(Make.Rect(100, 100, 100, 100, "A"));
        var b = h.Add(Make.Rect(300, 300, 100, 100, "B"));
        h.Model.Selection = new HashSet<Guid> { a.Id, b.Id };
        var chrome = h.Canvas.Chrome()!;
        Assert.True(chrome.IsGroup);
        Assert.Equal(4, chrome.Handles.Count);

        h.Drag(new PointD(400, 400), new PointD(700, 700));
        Assert.Equal(new RectD(100, 100, 200, 200), h.E(a.Id).Frame);
        Assert.Equal(new RectD(500, 500, 200, 200), h.E(b.Id).Frame);
        Assert.Equal("Resize", h.Undo.UndoActionName);
        h.Model.Undo();

        var knob = h.Canvas.RotateKnobPoint!.Value;
        h.Drag(knob, new PointD(800, 250));
        Assert.Equal(90, h.E(a.Id).Rotation, 1e-6);
        Assert.Equal(new PointD(350, 150), h.E(a.Id).Center);
        h.Model.Undo();

        // Locked members stay put.
        h.Model.ToggleLocked(a.Id);
        h.Model.Selection = new HashSet<Guid> { a.Id, b.Id };
        h.Drag(new PointD(400, 400), new PointD(700, 700));
        Assert.Equal(a.Frame, h.E(a.Id).Frame);
        Assert.Equal(new RectD(500, 500, 200, 200), h.E(b.Id).Frame);
    }

    [Fact]
    public void NearestHandleWinsOnSmallElements()
    {
        using var h = new CanvasHarness().AtActualSize();
        var tiny = h.Add(Make.Rect(100, 100, 16, 16));
        h.Click(tiny.Center);
        Assert.Equal(CanvasHandleHit.Resize(Handle.TopLeft), h.Canvas.HandleAt(new PointD(101, 101)));
        Assert.Equal(CanvasHandleHit.Resize(Handle.Right), h.Canvas.HandleAt(new PointD(116, 108)));
        Assert.Equal(CanvasHandleHit.Rotate, h.Canvas.HandleAt(new PointD(108, 72)));
        // With a finger the rotate knob sits further out.
        Assert.Equal(CanvasHandleHit.Rotate, h.Canvas.HandleAt(new PointD(108, 60), PointerKind.Touch));
    }

    [Fact]
    public void ShiftHeldBeforeGrabbingAHandleStillResizesButCtrlClicksThrough()
    {
        using var h = new CanvasHarness().AtActualSize();
        h.Model.SnappingEnabled = false;
        var a = h.Add(Make.Rect(100, 100, 200, 100));
        h.Click(a.Center);
        h.Undo.RemoveAllActions();
        // Shift first (or latched by Sticky Keys), then drag the top-right corner: proportional.
        h.Drag(new PointD(300, 100), new PointD(400, 50), CanvasModifiers.Shift);
        Assert.Equal(new RectD(100, 50, 300, 150), h.E(a.Id).Frame);
        Assert.Equal([a.Id], h.Model.Selection);
        h.Model.Undo();
        // A Shift-click that doesn't move changes nothing and adds no undo step.
        h.Click(new PointD(300, 100), CanvasModifiers.Shift);
        Assert.False(h.Undo.CanUndo);
        Assert.Equal([a.Id], h.Model.Selection);
        // Ctrl-clicking the corner is a selection click: it toggles the element off.
        h.Click(new PointD(300, 100), CanvasModifiers.Control);
        Assert.Empty(h.Model.Selection);
        Assert.Equal(a.Frame, h.E(a.Id).Frame);
    }

    [Fact]
    public void AutoscrollFollowsThePointerOutsideTheView()
    {
        using var h = new CanvasHarness().AtActualSize();
        h.Model.SnappingEnabled = false;
        h.Viewport.ZoomTo(2);
        h.Viewport.SetOrigin(new PointD(0, 0));
        var a = h.Add(Make.Rect(50, 50, 50, 50));
        h.Down(a.Center);
        var outside = new PointD(h.Viewport.ViewSize.Width + 30, 100);
        h.Canvas.PointerMove(outside, CanvasModifiers.None);
        Assert.True(h.Canvas.WantsAutoscroll);
        double before = h.Viewport.Origin.X;
        Assert.True(h.Canvas.Autoscroll());
        Assert.True(h.Viewport.Origin.X > before);
        // The element stays under the pointer as the view scrolls.
        Assert.Equal(h.Canvas.ViewToDesign(outside).X - 25, h.E(a.Id).Frame.X, 1e-6);
        h.Canvas.PointerUp(outside, CanvasModifiers.None);
        Assert.False(h.Canvas.WantsAutoscroll);
        Assert.False(h.Canvas.Autoscroll());
    }

    [Fact]
    public void MiddleButtonAndSpacePan()
    {
        using var h = new CanvasHarness().AtActualSize();
        var origin = h.Viewport.Origin;
        h.Canvas.PointerDown(new PointD(300, 300), CanvasModifiers.None, button: CanvasPointerButton.Middle);
        Assert.Equal(CanvasDragKind.Pan, h.Canvas.DragKind);
        Assert.Equal(CanvasCursor.Pan, h.Canvas.Cursor);
        h.Canvas.PointerMove(new PointD(200, 250), CanvasModifiers.None);
        Assert.Equal(new PointD(origin.X + 100, origin.Y + 50), h.Viewport.Origin);
        h.Canvas.PointerUp(new PointD(200, 250), CanvasModifiers.None);

        Assert.True(h.Key(CanvasKey.Space));
        Assert.Equal(CanvasCursor.Pan, h.Canvas.Cursor);
        h.Canvas.PointerDown(new PointD(300, 300), CanvasModifiers.None);
        h.Canvas.PointerMove(new PointD(350, 300), CanvasModifiers.None);
        h.Canvas.PointerUp(new PointD(350, 300), CanvasModifiers.None);
        Assert.Equal(origin.X + 50, h.Viewport.Origin.X, 1e-9);
        Assert.True(h.Canvas.KeyUp(CanvasKey.Space, CanvasModifiers.None));
        Assert.NotEqual(CanvasCursor.Pan, h.Canvas.Cursor);
    }
}

public class CanvasHoverAndCursorTests
{
    [Fact]
    public void HoverOutlinesAndCursorsFollowThePointer()
    {
        using var h = new CanvasHarness().AtActualSize();
        var a = h.Add(Make.Rect(100, 100, 200, 100));
        var locked = h.Add(Make.Rect(500, 100, 100, 100));
        h.Model.ToggleLocked(locked.Id);

        h.Move(a.Center);
        Assert.Equal(a.Id, h.Canvas.HoverId);
        Assert.Equal(CanvasCursor.Move, h.Canvas.Cursor);
        h.Move(locked.Center);
        Assert.Equal(CanvasCursor.Arrow, h.Canvas.Cursor);
        h.Move(new PointD(700, 700));
        Assert.Null(h.Canvas.HoverId);

        h.Click(a.Center);
        h.Move(new PointD(300, 200));
        Assert.Equal(CanvasCursor.ResizeDiagonalDown, h.Canvas.Cursor);
        h.Move(new PointD(300, 150));
        Assert.Equal(CanvasCursor.ResizeHorizontal, h.Canvas.Cursor);
        h.Move(h.Canvas.RotateKnobPoint!.Value);
        Assert.Equal(CanvasCursor.Rotate, h.Canvas.Cursor);

        // Turned a quarter, the right-hand side handle points down.
        h.Model.Update(a.Id, "Rotate", e => e.Rotation = 90);
        h.Move(h.Canvas.HandlePoint(Handle.Right)!.Value);
        Assert.Equal(CanvasCursor.ResizeVertical, h.Canvas.Cursor);
        Assert.Equal(CanvasCursor.ResizeDiagonalUp, CanvasController.ResizeCursor(Handle.TopRight, 0));
        Assert.Equal(CanvasCursor.ResizeHorizontal, CanvasController.ResizeCursor(Handle.TopRight, 45));

        h.Canvas.PointerExited();
        Assert.Null(h.Canvas.HoverId);
        Assert.Equal(CanvasCursor.Arrow, h.Canvas.Cursor);
    }

    [Fact]
    public void TouchUsesBiggerHandlesAndNoHover()
    {
        using var h = new CanvasHarness().AtActualSize();
        var a = h.Add(Make.Rect(100, 100, 200, 100));
        h.Click(a.Center, kind: PointerKind.Touch);
        Assert.Equal(PointerKind.Touch, h.Canvas.PointerKind);
        Assert.Same(HandleMetrics.Touch, h.Canvas.Metrics);
        Assert.Null(h.Canvas.HoverId);
        Assert.Equal(CanvasHandleHit.Resize(Handle.BottomRight), h.Canvas.HandleAt(new PointD(314, 214), PointerKind.Touch));
        Assert.Null(h.Canvas.HandleAt(new PointD(314, 214), PointerKind.Mouse));
        // A small wobble of the finger is still a tap, not a drag.
        h.Down(a.Center, kind: PointerKind.Touch);
        h.Move(new PointD(a.Center.X + 6, a.Center.Y), kind: PointerKind.Touch);
        Assert.Equal(CanvasDragKind.Pending, h.Canvas.DragKind);
        h.Up(new PointD(a.Center.X + 6, a.Center.Y), kind: PointerKind.Touch);
        Assert.Equal(a.Frame, h.E(a.Id).Frame);
    }

    [Fact]
    public void ClickCounterCountsNearbyQuickTaps()
    {
        var counter = new ClickCounter();
        Assert.Equal(1, counter.Register(new PointD(10, 10), 1000, 500, 20));
        Assert.Equal(2, counter.Register(new PointD(15, 12), 1300, 500, 20));
        Assert.Equal(3, counter.Register(new PointD(15, 12), 1500, 500, 20));
        Assert.Equal(1, counter.Register(new PointD(15, 12), 2100, 500, 20));
        Assert.Equal(1, counter.Register(new PointD(80, 12), 2200, 500, 20));
        counter.Reset();
        Assert.Equal(1, counter.Register(new PointD(80, 12), 2300, 500, 20));
    }
}

public class CanvasTextEditingTests
{
    [Fact]
    public void EnterStartsEditingAndClickingElsewhereFinishesIt()
    {
        using var h = new CanvasHarness().AtActualSize();
        var text = h.Add(Make.Text("Hello"));
        var other = h.Add(Make.Rect(600, 600, 100, 100));
        var said = new List<string>();
        h.Canvas.Announced += (_, s) => said.Add(s);
        int changes = 0;
        h.Canvas.TextEditingChanged += (_, _) => changes++;

        h.Click(text.Center);
        Assert.True(h.Key(CanvasKey.Enter));
        Assert.Equal(text.Id, h.Canvas.TextEditing?.ElementId);
        Assert.Equal(1, changes);
        Assert.Contains("Editing text. Press Escape or Ctrl+Enter to finish.", said);
        // No handles on the text being edited.
        Assert.Null(h.Canvas.Chrome());

        bool commitAsked = false;
        h.Canvas.TextEditing!.CommitRequested += (_, _) =>
        {
            commitAsked = true;
            h.Canvas.TextEditing!.SetText("Hello there");
        };
        h.Click(other.Center);
        Assert.True(commitAsked);
        Assert.Null(h.Model.EditingTextId);
        Assert.Equal(2, changes);
        Assert.Equal("Hello there", ((TextContent)h.E(text.Id).Content).Text);
        Assert.Equal("Edit Text", h.Undo.UndoActionName);
        Assert.Equal([other.Id], h.Model.Selection);
    }

    [Fact]
    public void FinishingKeepsTheTextAndEmptyTextBoxesAreRemoved()
    {
        using var h = new CanvasHarness().AtActualSize();
        var text = h.Add(Make.Text("Hello"));
        h.Click(text.Center);
        h.Click(text.Center, clicks: 2);
        var session = h.Canvas.TextEditing!;
        session.SetText("   ");
        session.Finish();
        Assert.Null(h.Model.Design.FindElement(text.Id));
        h.Model.Undo();
        Assert.Equal("Hello", ((TextContent)h.E(text.Id).Content).Text);
        // A finished session ignores late updates.
        session.SetText("late");
        Assert.Equal("Hello", ((TextContent)h.E(text.Id).Content).Text);
    }

    [Fact]
    public void LockedTextIsNotEditedAndDoubleClickingAnImageCropsIt()
    {
        using var h = new CanvasHarness().AtActualSize();
        var text = h.Add(Make.Text("Locked"));
        h.Model.ToggleLocked(text.Id);
        h.Click(text.Center);
        h.Click(text.Center, clicks: 2);
        Assert.Null(h.Model.EditingTextId);
        Assert.False(h.Key(CanvasKey.Enter));

        var image = h.Add(Make.Image(Guid.NewGuid(), 500, 500));
        h.Click(image.Center);
        h.Click(image.Center, clicks: 2);
        // As in Canva (and on the Mac): Cut-out Studio stays in the inspector and the Image menu.
        Assert.Equal(image.Id, h.Model.CroppingImageId);
        Assert.Null(h.Model.CutoutElementId);
        Assert.Equal([image.Id], h.Model.Selection);
    }

    [Fact]
    public void UndoWhileEditingCancelsTheEdit()
    {
        using var h = new CanvasHarness().AtActualSize();
        var text = h.Add(Make.Text("Hello"));
        h.Model.BeginTextEditing(text.Id);
        h.Canvas.TextEditing!.SetText("Changed");
        h.Model.EndTextEditing(commit: false);
        Assert.Null(h.Canvas.TextEditing);
        Assert.Equal("Hello", ((TextContent)h.E(text.Id).Content).Text);
    }
}

public class CanvasMenuAndDropTests
{
    [Fact]
    public void ContextMenuSelectsWhatWasClickedAndMatchesTheMac()
    {
        using var h = new CanvasHarness().AtActualSize();
        var text = h.Add(Make.Text("Hello"));
        var image = h.Add(Make.Image(Guid.NewGuid(), 500, 500));

        var empty = h.Canvas.ContextMenu(h.V(new PointD(900, 900)));
        Assert.Equal(["Paste"], empty.Select(i => i.Title));

        var forText = h.Canvas.ContextMenu(h.V(text.Center));
        Assert.Equal([text.Id], h.Model.Selection);
        Assert.Equal(["Edit Text", "-", "Turn into Frame", "-", "Cut", "Copy", "Paste", "Duplicate", "Delete", "-", "Arrange", "Lock", "-",
                      "Copy as PNG", "Save to Logo Library…"],
                     forText.Select(i => i.Title));
        Assert.Equal(["Bring to Front", "Bring Forward", "Send Backward", "Send to Back"],
                     forText.Single(i => i.Title == "Arrange").Submenu!.Select(i => i.Title));
        Assert.All(forText.Where(i => i.Title == "-"), i => Assert.True(i.IsSeparator));

        var forImage = h.Canvas.ContextMenu(h.V(image.Center));
        Assert.Equal(CanvasMenuCommand.Crop, forImage[0].Command);
        Assert.Equal(CanvasMenuCommand.RemoveBackground, forImage[1].Command);
        Assert.Equal(CanvasMenuCommand.OpenCutoutStudio, forImage[2].Command);
        Assert.Equal(CanvasMenuCommand.TurnIntoFrame, forImage[3].Command);
        Assert.True(forImage[4].IsSeparator);

        // Right-clicking inside the current selection keeps it.
        h.Model.Selection = new HashSet<Guid> { text.Id, image.Id };
        h.Model.ToggleLock();
        var forBoth = h.Canvas.ContextMenu(h.V(image.Center));
        Assert.Equal(2, h.Model.Selection.Count);
        Assert.Contains(forBoth, i => i.Title == "Unlock" && i.Command == CanvasMenuCommand.ToggleLock);
        Assert.DoesNotContain(forBoth, i => i.Command == CanvasMenuCommand.EditText);
    }

    [Fact]
    public void SidebarItemsAndFilesDropWhereTheyLand()
    {
        using var h = new CanvasHarness().AtActualSize();
        var point = new PointD(250, 700);
        Assert.True(CanvasController.CanAcceptDrop(new MemoryPasteboard { PlainText = DragPayload.Shape(ShapeKind.Ellipse) }));
        Assert.True(h.Canvas.Drop(h.V(point), new MemoryPasteboard { PlainText = DragPayload.Shape(ShapeKind.Ellipse) }));
        var ellipse = h.Model.SingleSelection!;
        Assert.Equal(ElementKind.Shape, ellipse.Kind);
        Assert.Equal(point, ellipse.Center);

        Directory.CreateDirectory(h.Env.LogoFolder);
        var inLibrary = Path.Combine(h.Env.LogoFolder, "logo.svg");
        var elsewhere = h.Env.PathFor("other.svg");
        h.Env.Importer.Files[inLibrary] = () => FakeImporter.Vector();
        h.Env.Importer.Files[elsewhere] = () => FakeImporter.Vector();
        Assert.True(h.Canvas.Drop(h.V(point), new MemoryPasteboard { Files = [inLibrary] }));
        Assert.Equal((inLibrary, true), h.Env.Importer.FileRequests[^1]);
        Assert.Equal(point, h.Model.SingleSelection!.Center);
        Assert.True(h.Canvas.Drop(h.V(point), new MemoryPasteboard { Files = [elsewhere] }));
        Assert.Equal((elsewhere, false), h.Env.Importer.FileRequests[^1]);

        // Designs are opened by the window, not added.
        int count = h.Model.Design.Elements.Count;
        var design = new MemoryPasteboard { Files = [h.Env.PathFor("poster.wheelhouse")] };
        Assert.False(CanvasController.CanAcceptDrop(design));
        Assert.False(h.Canvas.Drop(h.V(point), design));
        Assert.Equal(count, h.Model.Design.Elements.Count);

        h.Canvas.DropHighlight = true;
        Assert.True(h.Canvas.Drop(h.V(point), new MemoryPasteboard { PlainText = "Hello" }));
        Assert.False(h.Canvas.DropHighlight);
        Assert.Equal(ElementKind.Text, h.Model.SingleSelection!.Kind);
        Assert.False(CanvasController.CanAcceptDrop(new MemoryPasteboard()));
    }

    [Fact]
    public void DescriptionsReadNameKindStateAndPosition()
    {
        var star = new Element(new RectD(96, 48, 192, 96), new ShapeContent(ShapeKind.Star)) { Rotation = 15, IsLocked = true };
        Assert.Equal("Star, shape, locked, x 96 px, y 48 px, 192 by 96 px, rotated 15°", CanvasDescriptions.Describe(star, MeasurementUnit.Px));
        Assert.Equal("x 1 in, y 0.5 in, 2 by 1 in, rotated 15°", CanvasDescriptions.Geometry(star, MeasurementUnit.Inch));
        Assert.Equal("vector graphic", CanvasDescriptions.KindName(ElementKind.Vector));
    }
}

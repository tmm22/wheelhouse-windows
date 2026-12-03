using System.ComponentModel;
using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// What the current canvas drag is doing.
public enum CanvasDragKind
{
    None,
    /// Pressed on an element; becomes a move once the pointer travels past the drag threshold.
    Pending,
    Move,
    Resize,
    Rotate,
    Marquee,
    Pan,
    /// Cropping an image on the canvas: a crop edge or corner, the picture's corner, or the picture itself.
    Crop,
    /// Moving or zooming the photo in a frame (adjust mode).
    FramePhoto,
}

/// What a press does while a frame's photo is being adjusted (see <see cref="CanvasController.FramePhotoHitAt"/>).
public readonly record struct FramePhotoHit(bool IsScale, Handle Corner)
{
    /// One of the photo's round corner handles: zooms it, keeping the opposite corner in place.
    public static FramePhotoHit Scale(Handle corner) => new(true, corner);
    /// Anywhere on the photo or the frame: slides the photo.
    public static FramePhotoHit Pan => new(false, default);
}

/// What a press does in crop mode.
public enum CropHitKind
{
    /// Moves a corner or edge of the crop.
    Resize,
    /// Scales the picture from one of its corners.
    Scale,
    /// Slides the picture behind the crop.
    Pan,
}

/// A grabbable part of the crop chrome (see <see cref="CanvasController.CropHitAt"/>).
public readonly record struct CropHit(CropHitKind Kind, Handle Handle)
{
    public static CropHit Resize(Handle handle) => new(CropHitKind.Resize, handle);
    public static CropHit Scale(Handle corner) => new(CropHitKind.Scale, corner);
    public static CropHit Pan => new(CropHitKind.Pan, default);
}

/// A grabbable part of the selection chrome: a resize handle, or the rotate knob.
public readonly record struct CanvasHandleHit(bool IsRotate, Handle Handle)
{
    public static CanvasHandleHit Rotate => new(true, default);
    public static CanvasHandleHit Resize(Handle handle) => new(false, handle);
}

/// The small measurement label that follows the pointer while dragging ("120, 40", "300 × 200 px", "45°").
public readonly record struct CanvasBadge(string Text, PointD ViewPoint);

/// Selection chrome in design coordinates: where the handles and the rotate knob are. Shared by
/// drawing and hit testing so they always agree.
public sealed record SelectionChrome(
    IReadOnlyList<Element> Selected,
    bool IsGroup,
    RectD GroupBounds,
    IReadOnlyList<(Handle Handle, PointD Point)> Handles,
    /// Rotation used to draw side handles and pick resize cursors (0 for groups).
    double Angle,
    /// Top centre of the box, where the rotate knob's stem starts (null when it can't be rotated).
    PointD? RotateStem,
    PointD? RotateKnob,
    /// A single locked element: drawn with a "Locked" tag instead of handles.
    Element? LockedElement);

/// The canvas's interaction model, ported from the Mac's CanvasView: hit testing (rotated elements,
/// see-through parts of cut-out images, hidden and locked rules), click / Shift-click / Ctrl-click
/// selection, marquee selection, moving with snapping guides and Shift to constrain, resizing from
/// eight handles (proportions by kind, Shift inverts, Alt from the centre), rotating with 45° detents
/// and Shift for 15° steps, scaling a multiple selection, duplicate-dragging, keyboard nudges, Tab
/// through elements, in-place text editing, drops and the context menu.
///
/// It takes platform-neutral input in view coordinates (see <see cref="CanvasViewport"/>), changes
/// the <see cref="EditorModel"/>, and exposes what the painter needs to draw: hover, guides, marquee,
/// badge and the selection chrome. The host redraws on <see cref="NeedsDisplay"/>.
public sealed class CanvasController : IDisposable
{
    static readonly IReadOnlySet<Guid> NoIds = new HashSet<Guid>();
    /// Snapping distance on screen (the Mac's 6 points).
    public const double SnapDistance = 6;
    /// Autoscroll step per pointer event or timer tick, at most.
    const double AutoscrollStep = 40;

    abstract record DragState;
    sealed record PendingDrag(PointD Start, PointD StartView, Guid HitId, bool DeferredToggle) : DragState;
    sealed record MoveDrag(PointD Start, Dictionary<Guid, RectD> Originals, RectD Bounds, bool Duplicated) : DragState
    {
        /// Ctrl started this drag as a duplicate and hasn't been released since; pressing it again
        /// later turns snapping off (the Mac's ⌘-drag).
        public bool ControlLatched { get; set; }
    }
    /// Group drags scale or rotate every unlocked member; single drags use the element's own maths.
    sealed record ResizeDrag(Handle Handle, PointD Start, Dictionary<Guid, Element> Originals, RectD Bounds, bool IsGroup) : DragState;
    sealed record RotateDrag(PointD Pivot, double StartAngle, Dictionary<Guid, Element> Originals, bool IsGroup) : DragState;
    sealed record MarqueeDrag(PointD Start, PointD StartView, IReadOnlySet<Guid> Base) : DragState
    {
        public bool Started { get; set; }
    }
    sealed record PanDrag(PointD StartView, PointD StartOrigin) : DragState;
    /// Cropping: <paramref name="Start"/> is in the element's own space, <paramref name="Layout"/>
    /// is the crop when the drag began.
    sealed record CropDrag(CropHit Hit, PointD Start, Element Original, CropLayout Layout) : DragState;
    /// Moving or zooming a frame's photo: <paramref name="Start"/> is in the frame's own space,
    /// <paramref name="Rect"/> is where the whole photo was and <paramref name="Box"/> the window box it is placed in.
    sealed record FramePhotoDrag(FramePhotoHit Hit, PointD Start, Element Original, RectD Rect, RectD Box) : DragState;

    readonly Action _zoomToFit, _zoomIn, _zoomOut, _commitText;
    readonly Action<double> _zoomTo;
    readonly Func<PointD> _visibleCenter;

    DragState? _drag;
    Guid? _hoverId;
    readonly List<SnapGuide> _guides = [];
    RectD? _marquee;
    CanvasBadge? _badge;
    List<double> _snapXs = [];
    List<double> _snapYs = [];
    /// Bounding boxes of the visible elements that aren't being moved.
    List<RectD> _snapRects = [];
    readonly List<SpacingMeasurement> _spacing = [];
    bool _dropHighlight;
    /// Frame a dragged photo would go into if dropped now.
    Guid? _frameDropTargetId;
    /// The photo being dragged over a frame (from the canvas), shown inside it as a preview.
    Guid? _frameDropImageId;
    bool _spaceHeld;
    PointD _lastView;
    bool _hasLastView;
    CanvasModifiers _lastModifiers;
    PointerKind _pointerKind = PointerKind.Mouse;
    CanvasCursor _cursor = CanvasCursor.Arrow;
    CanvasTextSession? _textSession;
    IReadOnlySet<Guid> _liveIds = NoIds;
    readonly Dictionary<Guid, MaskBitmap?> _maskCache = [];
    SizeD _lastDesignSize;
    bool _disposed;

    public CanvasController(EditorModel model)
    {
        Model = model;
        _lastDesignSize = model.Design.Size;
        Viewport = new CanvasViewport(model.Design.Size);
        Viewport.Changed += ViewportChanged;
        model.PropertyChanged += ModelPropertyChanged;

        _zoomToFit = ZoomToFit;
        _zoomTo = ZoomTo;
        _zoomIn = () => Viewport.StepZoom(up: true);
        _zoomOut = () => Viewport.StepZoom(up: false);
        _commitText = () => _textSession?.RequestCommit();
        _visibleCenter = () => Viewport.VisibleRect.Center;
        var commands = model.CanvasCommands;
        commands.ZoomToFit = _zoomToFit;
        commands.ZoomTo = _zoomTo;
        commands.ZoomIn = _zoomIn;
        commands.ZoomOut = _zoomOut;
        commands.CommitTextEditing = _commitText;
        model.VisibleCenterProvider = _visibleCenter;
        SyncTextSession();
    }

    public EditorModel Model { get; }

    /// Zoom and scroll position. The controller keeps <see cref="EditorModel.Zoom"/> in step with it.
    public CanvasViewport Viewport { get; }

    /// The canvas needs redrawing (the Mac's needsDisplay = true).
    public event EventHandler? NeedsDisplay;

    /// <see cref="Cursor"/> changed.
    public event EventHandler? CursorChanged;

    /// In-place text editing started or ended (<see cref="TextEditing"/>): show or remove the text box.
    public event EventHandler? TextEditingChanged;

    /// Something a screen reader should say (selection changes made on the canvas, where things
    /// moved to, how to finish text editing).
    public event EventHandler<string>? Announced;

    // MARK: - State for drawing

    /// Element under the pointer (outlined while nothing is being dragged).
    public Guid? HoverId => _hoverId;

    public CanvasDragKind DragKind => _drag switch
    {
        PendingDrag => CanvasDragKind.Pending,
        MoveDrag => CanvasDragKind.Move,
        ResizeDrag => CanvasDragKind.Resize,
        RotateDrag => CanvasDragKind.Rotate,
        MarqueeDrag => CanvasDragKind.Marquee,
        PanDrag => CanvasDragKind.Pan,
        CropDrag => CanvasDragKind.Crop,
        FramePhotoDrag => CanvasDragKind.FramePhoto,
        _ => CanvasDragKind.None,
    };

    /// True from pointer down to pointer up while the canvas tracks the pointer (the host captures it).
    public bool IsTracking => _drag is not null;

    /// Snapping guides to draw, in design coordinates.
    public IReadOnlyList<SnapGuide> Guides => _guides;

    /// Distances shown while moving: from the selection to its nearest neighbours (or the artboard's
    /// edges), and other gaps that match them. Design coordinates.
    public IReadOnlyList<SpacingMeasurement> Spacing => _spacing;

    /// The text on a spacing measurement, in the document's unit ("100 px").
    public string SpacingLabel(SpacingMeasurement measurement)
    {
        var unit = Model.Unit;
        return $"{Format(unit.FromPixels(measurement.Distance), unit)} {unit.Symbol()}";
    }

    /// Marquee rectangle in design coordinates.
    public RectD? MarqueeRect => _marquee;

    public CanvasBadge? Badge => _badge;

    /// Elements changing in the current drag. The painter caches everything else.
    public IReadOnlySet<Guid> LiveElementIds => _liveIds;

    /// Something is being dragged over the canvas (outlines the artboard). Turning it off also
    /// forgets the frame a dragged photo was over.
    public bool DropHighlight
    {
        get => _dropHighlight;
        set
        {
            if (!value && _frameDropImageId is null && _frameDropTargetId is not null)
            {
                _frameDropTargetId = null;
                Invalidate();
            }
            if (_dropHighlight == value) return;
            _dropHighlight = value;
            Invalidate();
        }
    }

    /// The frame a dragged photo (from the canvas, Explorer or another app) goes into if dropped
    /// now: outlined, with a hint.
    public Guid? FrameDropTargetId => _frameDropTargetId;

    /// The design as the canvas shows it: while a photo on the canvas is dragged over a frame, the
    /// frame shows it inside and the photo itself fades.
    public Design DisplayedDesign
    {
        get
        {
            var design = Model.Design;
            if (_frameDropTargetId is not { } target || _frameDropImageId is not { } imageId ||
                design.FindElement(target) is not { Content: FrameContent frame } ||
                design.FindElement(imageId) is not { Content: ImageContent image })
            {
                return design;
            }
            var preview = design.Copy();
            preview.FindElement(target)!.Content = FrameConversion.Filling(frame, FrameConversion.PhotoFrom(image));
            preview.FindElement(imageId)!.Opacity *= 0.35;
            return preview;
        }
    }

    /// The kind of pointer used last; handles are drawn and hit-tested at its size.
    public PointerKind PointerKind => _pointerKind;

    public HandleMetrics Metrics => HandleMetrics.For(_pointerKind);

    /// Least movement (view units) before a Ctrl-drag duplicates. Ctrl-click also adds to the
    /// selection, so a small tremor during the click must not make a copy; Alt-drag (and Ctrl+Alt)
    /// duplicate after the normal threshold.
    public const double ControlDuplicateDistance = 8;

    /// The system's drag distance in view units (Windows' SM_CXDRAG, possibly raised in
    /// accessibility settings); the host sets it. Ctrl-drags wait for the larger of this and
    /// <see cref="ControlDuplicateDistance"/>.
    public double SystemDragDistance { get; set; } = 4;

    /// How far the pointer must move before pressing on an element becomes a move (or a duplicate).
    public double DragThreshold(CanvasModifiers modifiers) =>
        modifiers.HasFlag(CanvasModifiers.Control) && !modifiers.HasFlag(CanvasModifiers.Alt)
            ? Math.Max(Metrics.DragThreshold, Math.Max(SystemDragDistance, ControlDuplicateDistance))
            : Metrics.DragThreshold;

    public CanvasCursor Cursor => _cursor;

    /// The text edit in progress, or null.
    public CanvasTextSession? TextEditing => _textSession;

    /// Distance the mouse wheel scrolls per notch (120 units), in view units.
    public double WheelScrollAmount { get; set; } = 48;

    /// Whether the pointer is outside the view during a drag, so the host should keep calling
    /// <see cref="Autoscroll"/> on a timer.
    public bool WantsAutoscroll =>
        _drag is MoveDrag or ResizeDrag or RotateDrag or MarqueeDrag or CropDrag or FramePhotoDrag && _hasLastView && IsOutsideView(_lastView);

    // MARK: - Coordinates and geometry (also used by the automated walkthrough)

    public PointD ViewToDesign(PointD viewPoint) => Viewport.ToDesign(viewPoint);

    public PointD DesignToView(PointD designPoint) => Viewport.ToView(designPoint);

    /// Selection handles and rotate knob for the current selection, at the size for <paramref name="kind"/>.
    public SelectionChrome? Chrome(PointerKind? kind = null)
    {
        var metrics = HandleMetrics.For(kind ?? _pointerKind);
        double px = Viewport.OnePixel;
        var selected = Model.SelectedElements;
        if (selected.Count == 1)
        {
            var element = selected[0];
            if (element.Id == Model.EditingTextId) return null;
            // The image being cropped shows the crop's own handles instead (see CropHitAt), and a
            // frame being adjusted its photo's (see FramePhotoHitAt).
            if (element.Id == Model.CroppingImage?.Id || element.Id == Model.AdjustingFrame?.Id) return null;
            if (element.IsLocked) return new SelectionChrome(selected, false, element.BoundingBox, [], element.Rotation, null, null, element);
            var t = CanvasGeometry.BoxTransform(element);
            var handles = CanvasGeometry.Handles(element)
                .Select(h => (h, CanvasGeometry.HandlePoint(h, element.Frame.Size).Applying(t)))
                .ToList();
            double theta = element.Rotation * Math.PI / 180;
            var stem = new PointD(element.Frame.Width / 2, 0).Applying(t);
            var knob = new PointD(stem.X + Math.Sin(theta) * metrics.RotateDistance * px, stem.Y - Math.Cos(theta) * metrics.RotateDistance * px);
            return new SelectionChrome(selected, false, element.BoundingBox, handles, element.Rotation, stem, knob, null);
        }
        if (selected.Count > 1 && Model.SelectionBounds is { } bounds)
        {
            if (selected.All(e => e.IsLocked)) return new SelectionChrome(selected, true, bounds, [], 0, null, null, null);
            var handles = new[] { Handle.TopLeft, Handle.TopRight, Handle.BottomRight, Handle.BottomLeft }
                .Select(h =>
                {
                    var p = CanvasGeometry.HandlePoint(h, bounds.Size);
                    return (h, new PointD(bounds.MinX + p.X, bounds.MinY + p.Y));
                })
                .ToList();
            var stem = new PointD(bounds.MidX, bounds.MinY);
            var knob = new PointD(stem.X, stem.Y - metrics.RotateDistance * px);
            return new SelectionChrome(selected, true, bounds, handles, 0, stem, knob, null);
        }
        return null;
    }

    /// Top-most visible element at a design point. Transparent parts of cut-out images let clicks
    /// through to whatever is underneath; if nothing else is there, the image is still picked by its
    /// box. Thin elements (lines) get a larger target.
    public Element? ElementAt(PointD designPoint, PointerKind? kind = null)
    {
        var metrics = HandleMetrics.For(kind ?? _pointerKind);
        double px = Viewport.OnePixel;
        double tolerance = metrics.Tolerance * px;
        Element? boxHit = null;
        var elements = Model.Design.Elements;
        for (int i = elements.Count - 1; i >= 0; i--)
        {
            var element = elements[i];
            if (element.IsHidden) continue;
            double extra = element.Frame.Height < 12 * px || element.Frame.Width < 12 * px ? metrics.ThinExtra * px : 0;
            if (!element.Contains(designPoint, tolerance + extra)) continue;
            if (IsTransparent(element, designPoint))
            {
                boxHit ??= element;
                continue;
            }
            return element;
        }
        return boxHit;
    }

    /// The handle or rotate knob at a design point, if any. When targets overlap (small elements,
    /// finger-sized targets) the nearest wins, corners before sides.
    public CanvasHandleHit? HandleAt(PointD designPoint, PointerKind? kind = null)
    {
        var metrics = HandleMetrics.For(kind ?? _pointerKind);
        if (Chrome(kind) is not { } chrome) return null;
        double px = Viewport.OnePixel;
        CanvasHandleHit? best = null;
        double bestDistance = double.MaxValue;
        bool bestIsCorner = false;
        if (chrome.RotateKnob is { } knob)
        {
            double d = knob.DistanceTo(designPoint);
            if (d <= metrics.RotateHitRadius * px)
            {
                best = CanvasHandleHit.Rotate;
                bestDistance = d;
            }
        }
        foreach (var (handle, point) in chrome.Handles)
        {
            double d = point.DistanceTo(designPoint);
            if (d > metrics.HitRadius * px) continue;
            bool corner = handle.IsCorner();
            if (d < bestDistance - 1e-9 || (Math.Abs(d - bestDistance) <= 1e-9 && corner && !bestIsCorner))
            {
                best = CanvasHandleHit.Resize(handle);
                bestDistance = d;
                bestIsCorner = corner;
            }
        }
        return best;
    }

    /// What a press at a design point does in crop mode: the crop's corners first, then its edges
    /// (freeform only), the picture's round corner handles (to scale it), and anywhere on the picture
    /// to slide it. Null outside the picture, or when nothing is being cropped. Where targets
    /// overlap, the nearest corner wins.
    public CropHit? CropHitAt(PointD designPoint, PointerKind? kind = null)
    {
        if (Model.CroppingImage is not { } element || CropGeometry.Layout(element) is not { } layout) return null;
        var metrics = HandleMetrics.For(kind ?? _pointerKind);
        double px = Viewport.OnePixel;
        // The Mac's 10-point corner radius and 6-point edge band, at Windows' (larger) handle sizes.
        double radius = metrics.HitRadius * px, band = 2 * metrics.Tolerance * px;
        var local = CropGeometry.ToLocal(designPoint, element);
        var crop = layout.Crop;
        var full = layout.Image;

        Handle? Nearest(RectD rect)
        {
            Handle? best = null;
            double bestDistance = double.MaxValue;
            foreach (var corner in CropGeometry.Corners)
            {
                double d = CropGeometry.HandlePoint(corner, rect).DistanceTo(local);
                if (d <= radius && d < bestDistance)
                {
                    best = corner;
                    bestDistance = d;
                }
            }
            return best;
        }

        if (Nearest(crop) is { } cropCorner) return CropHit.Resize(cropCorner);
        if (Model.CropAspect == CropAspect.Free)
        {
            bool alongX = local.X > crop.MinX && local.X < crop.MaxX, alongY = local.Y > crop.MinY && local.Y < crop.MaxY;
            if (alongY && Math.Abs(local.X - crop.MinX) <= band) return CropHit.Resize(Handle.Left);
            if (alongY && Math.Abs(local.X - crop.MaxX) <= band) return CropHit.Resize(Handle.Right);
            if (alongX && Math.Abs(local.Y - crop.MinY) <= band) return CropHit.Resize(Handle.Top);
            if (alongX && Math.Abs(local.Y - crop.MaxY) <= band) return CropHit.Resize(Handle.Bottom);
        }
        if (Nearest(full) is { } imageCorner) return CropHit.Scale(imageCorner);
        return full.Contains(local) ? CropHit.Pan : null;
    }

    /// What a press at a design point does while a frame's photo is being adjusted: the photo's
    /// round corner handles zoom it, anywhere on the photo or the frame slides it. Null outside
    /// (which finishes adjusting), or when nothing is being adjusted.
    public FramePhotoHit? FramePhotoHitAt(PointD designPoint, PointerKind? kind = null)
    {
        if (Model.AdjustingFrame is not { Content: FrameContent { Photo: { } photo } frame } element) return null;
        var metrics = HandleMetrics.For(kind ?? _pointerKind);
        double radius = metrics.HitRadius * Viewport.OnePixel;
        var local = designPoint.Applying(element.Transform.Inverted());
        var rect = FrameGeometry.PhotoRect(photo, FrameGeometry.LayoutFor(frame, element.Frame.Size).WindowBox);
        Handle? best = null;
        double bestDistance = double.MaxValue;
        foreach (var corner in CropGeometry.Corners)
        {
            // Corner distances are measured on the page, so a flipped or scaled frame doesn't change them.
            double d = CropGeometry.HandlePoint(corner, rect).Applying(element.Transform).DistanceTo(designPoint);
            if (d <= radius && d < bestDistance)
            {
                best = corner;
                bestDistance = d;
            }
        }
        if (best is { } scale) return FramePhotoHit.Scale(scale);
        return rect.Contains(local) || element.Contains(designPoint) ? FramePhotoHit.Pan : null;
    }

    /// Where a corner handle of the adjusted photo is, in design coordinates (null when no frame's photo is being adjusted).
    public PointD? FramePhotoCorner(Handle corner)
    {
        if (Model.AdjustingFrame is not { Content: FrameContent { Photo: { } photo } frame } element) return null;
        var rect = FrameGeometry.PhotoRect(photo, FrameGeometry.LayoutFor(frame, element.Frame.Size).WindowBox);
        return CropGeometry.HandlePoint(corner, rect).Applying(element.Transform);
    }

    /// The top-most frame under a design point that a photo can go into.
    public Element? FrameTarget(PointD designPoint, Guid? excluding = null)
    {
        var elements = Model.Design.Elements;
        for (int i = elements.Count - 1; i >= 0; i--)
        {
            var element = elements[i];
            if (element is { Kind: ElementKind.Frame, IsHidden: false, IsLocked: false } && element.Id != excluding &&
                element.Contains(designPoint))
            {
                return element;
            }
        }
        return null;
    }

    /// Where a handle of the selection is, in design coordinates (null if it isn't shown).
    public PointD? HandlePoint(Handle handle) =>
        Chrome()?.Handles.Where(h => h.Handle == handle).Select(h => (PointD?)h.Point).FirstOrDefault();

    /// Where the rotate knob is, in design coordinates (null if it isn't shown).
    public PointD? RotateKnobPoint => Chrome()?.RotateKnob;

    // MARK: - Pointer input

    /// A button, pen or finger went down at <paramref name="viewPoint"/>.
    public void PointerDown(PointD viewPoint, CanvasModifiers modifiers, int clickCount = 1, PointerKind kind = PointerKind.Mouse,
                            CanvasPointerButton button = CanvasPointerButton.Primary)
    {
        SetPointerKind(kind);
        if (_drag is not null) CancelDrag();
        Remember(viewPoint, modifiers);
        var p = Viewport.ToDesign(viewPoint);

        if (button == CanvasPointerButton.Middle || _spaceHeld)
        {
            _drag = new PanDrag(viewPoint, Viewport.Origin);
            UpdateCursor();
            return;
        }

        // Clicking the canvas finishes in-place text editing (the Mac's text view resigning first responder).
        _textSession?.Finish();

        // Crop mode: the crop's handles, the picture's corners and the picture itself; a double-click
        // on them or a click anywhere else finishes.
        if (Model.CroppingImage is { } cropping && CropGeometry.Layout(cropping) is { } layout)
        {
            if (CropHitAt(p, kind) is { } cropHit)
            {
                if (clickCount >= 2)
                {
                    Model.EndCropping();
                    return;
                }
                Model.BeginInteraction();
                _drag = new CropDrag(cropHit, CropGeometry.ToLocal(p, cropping), cropping, layout);
                _liveIds = new HashSet<Guid> { cropping.Id };
                UpdateCursor();
                Invalidate();
                return;
            }
            Model.EndCropping();
        }

        // Adjusting a frame's photo: its corners zoom, dragging slides it; a double-click or a click
        // anywhere else finishes.
        if (Model.AdjustingFrame is { Content: FrameContent { Photo: { } photo } frame } adjusting)
        {
            if (FramePhotoHitAt(p, kind) is { } photoHit)
            {
                if (clickCount >= 2)
                {
                    Model.EndAdjustingFrame();
                    return;
                }
                var box = FrameGeometry.LayoutFor(frame, adjusting.Frame.Size).WindowBox;
                Model.BeginInteraction();
                _drag = new FramePhotoDrag(photoHit, p.Applying(adjusting.Transform.Inverted()), adjusting,
                                           FrameGeometry.PhotoRect(photo, box), box);
                _liveIds = new HashSet<Guid> { adjusting.Id };
                UpdateCursor();
                Invalidate();
                return;
            }
            Model.EndAdjustingFrame();
        }

        bool extending = modifiers.HasFlag(CanvasModifiers.Shift) || modifiers.HasFlag(CanvasModifiers.Control);

        if (clickCount == 2 && ElementAt(p, kind) is { } target)
        {
            if (target.Kind == ElementKind.Text)
            {
                Model.BeginTextEditing(target.Id);
                return;
            }
            // Double-clicking a photo crops it, as in Canva (Cut-out Studio is in the inspector and
            // the Image menu).
            if (target.Kind == ElementKind.Image)
            {
                if (EditorModel.CanCrop(target)) Model.BeginCropping(target.Id);
                else Model.Select(target.Id);
                return;
            }
            // Double-clicking a frame adjusts its photo, or asks for one when it's empty.
            if (target is { Kind: ElementKind.Frame, IsLocked: false })
            {
                if (EditorModel.CanAdjustFrame(target))
                {
                    Model.BeginAdjustingFrame(target.Id);
                }
                else
                {
                    Model.Select(target.Id);
                    Model.ChoosePhoto(target.Id);
                }
                return;
            }
        }

        // Shift may already be down when a handle is grabbed (to keep proportions, or latched by
        // Sticky Keys), so only Ctrl turns a press on a handle into a selection click. The Mac
        // extends the selection on Shift here too.
        if (!modifiers.HasFlag(CanvasModifiers.Control) && HandleAt(p, kind) is { } handle)
        {
            var selected = Model.SelectedElements;
            var originals = selected.Where(e => selected.Count == 1 || !e.IsLocked).ToDictionary(e => e.Id, e => e);
            var bounds = Model.SelectionBounds ?? RectD.Zero;
            Model.BeginInteraction();
            PrepareSnapTargets();
            if (handle.IsRotate)
            {
                var pivot = selected.Count == 1 ? selected[0].Center : bounds.Center;
                _drag = new RotateDrag(pivot, CanvasGeometry.Angle(pivot, p), originals, selected.Count > 1);
            }
            else
            {
                _drag = new ResizeDrag(handle.Handle, p, originals, bounds, selected.Count > 1);
            }
            _liveIds = originals.Keys.ToHashSet();
            UpdateCursor();
            Invalidate();
            return;
        }

        if (ElementAt(p, kind) is { } hit)
        {
            bool deferred = false;
            if (extending)
            {
                // Toggling off an already-selected element waits for the release, so Shift- or
                // Ctrl-dragging it still moves (or duplicates) the whole selection.
                if (Model.Selection.Contains(hit.Id)) deferred = true;
                else Model.Select(hit.Id, extending: true);
            }
            else if (!Model.Selection.Contains(hit.Id))
            {
                Model.Select(hit.Id);
            }
            _drag = new PendingDrag(p, viewPoint, hit.Id, deferred);
        }
        else
        {
            if (!extending) Model.DeselectAll();
            _drag = new MarqueeDrag(p, viewPoint, extending ? Model.Selection : NoIds);
        }
        UpdateCursor();
        Invalidate();
    }

    /// The pointer moved (hovering, or dragging after <see cref="PointerDown"/>).
    public void PointerMove(PointD viewPoint, CanvasModifiers modifiers, PointerKind kind = PointerKind.Mouse)
    {
        Remember(viewPoint, modifiers);
        if (_drag is null)
        {
            SetPointerKind(kind);
            if (kind != PointerKind.Touch) UpdateHover(viewPoint);
            return;
        }
        if (_drag is not (PendingDrag or PanDrag)) ScrollTowards(viewPoint);
        ApplyDrag(viewPoint, modifiers);
    }

    /// The button, pen or finger was released: finishes the drag as one undo step.
    public void PointerUp(PointD viewPoint, CanvasModifiers modifiers, PointerKind kind = PointerKind.Mouse)
    {
        if (_drag is not null && (!_hasLastView || viewPoint != _lastView))
        {
            Remember(viewPoint, modifiers);
            ApplyDrag(viewPoint, modifiers);
        }
        Remember(viewPoint, modifiers);
        var state = _drag;
        var (dropTarget, dropImage) = (_frameDropTargetId, _frameDropImageId);
        ClearDrag();
        bool shift = modifiers.HasFlag(CanvasModifiers.Shift), control = modifiers.HasFlag(CanvasModifiers.Control);
        switch (state)
        {
            case MoveDrag when dropTarget is { } target && dropImage is { } image:
                // Dropped on a frame: the photo goes in (one undo step) instead of moving.
                Model.CancelInteraction();
                Model.PutImage(image, target);
                Announced?.Invoke(this, "Photo put in frame");
                break;
            case MoveDrag move:
                Model.EndInteraction(move.Duplicated ? "Duplicate" : "Move");
                AnnounceGeometry(move.Duplicated ? "Duplicated" : "Moved");
                break;
            case FramePhotoDrag:
                Model.EndInteraction("Move Photo");
                break;
            case ResizeDrag:
                Model.EndInteraction("Resize");
                AnnounceGeometry("Resized");
                break;
            case RotateDrag:
                Model.EndInteraction("Rotate");
                AnnounceGeometry("Rotated");
                break;
            case CropDrag:
                Model.EndInteraction("Crop");
                AnnounceGeometry("Cropped");
                break;
            case PendingDrag pending:
                if (pending.DeferredToggle)
                {
                    Model.Select(pending.HitId, extending: true);
                }
                else if (!shift && !control && Model.Selection.Count > 1)
                {
                    // Plain click on an already-selected item in a multi-selection selects just that item.
                    Model.Select(pending.HitId);
                }
                AnnounceSelection();
                break;
            case MarqueeDrag:
                AnnounceSelection();
                break;
        }
        if (kind != PointerKind.Touch) UpdateHover(viewPoint);
        UpdateCursor();
        Invalidate();
    }

    /// The pointer left the canvas.
    public void PointerExited()
    {
        _hasLastView = _drag is not null && _hasLastView;
        if (_drag is not null) return;
        if (_hoverId is not null)
        {
            _hoverId = null;
            Invalidate();
        }
        SetCursor(_spaceHeld ? CanvasCursor.Pan : CanvasCursor.Arrow);
    }

    /// Abandons the current drag and puts everything back (Escape, or the pointer capture being
    /// lost). Returns false when nothing was being dragged.
    public bool CancelDrag()
    {
        var state = _drag;
        if (state is null) return false;
        ClearDrag();
        switch (state)
        {
            case MoveDrag or ResizeDrag or RotateDrag or CropDrag or FramePhotoDrag:
                Model.CancelInteraction();
                break;
            case MarqueeDrag marquee:
                Model.Selection = marquee.Base;
                break;
        }
        UpdateCursor();
        Invalidate();
        return true;
    }

    /// Modifier keys changed during a drag (Shift pressed to constrain, Alt to resize from the
    /// centre…): the drag is re-applied at the last pointer position straight away.
    public void ModifiersChanged(CanvasModifiers modifiers)
    {
        if (modifiers == _lastModifiers) return;
        _lastModifiers = modifiers;
        if (_drag is MoveDrag or ResizeDrag or RotateDrag or CropDrag or FramePhotoDrag && _hasLastView) ApplyDrag(_lastView, modifiers);
    }

    /// Scrolls towards the pointer while it is outside the view during a drag and re-applies the
    /// drag (the Mac's autoscroll). The host calls it on a timer while <see cref="WantsAutoscroll"/>.
    public bool Autoscroll()
    {
        if (!WantsAutoscroll || !ScrollTowards(_lastView)) return false;
        ApplyDrag(_lastView, _lastModifiers);
        return true;
    }

    /// Mouse wheel or touchpad scrolling, in wheel units (120 per notch; positive deltaY = away from
    /// the user, positive deltaX = right). Ctrl zooms at the pointer (precision-touchpad pinches
    /// arrive this way too); Shift turns vertical scrolling into horizontal.
    public void Wheel(PointD viewPoint, double deltaX, double deltaY, CanvasModifiers modifiers)
    {
        if (modifiers.HasFlag(CanvasModifiers.Control))
        {
            Viewport.ZoomAt(Viewport.Zoom * Math.Pow(2, deltaY / 480), viewPoint);
        }
        else
        {
            double perUnit = WheelScrollAmount / 120;
            double dx = deltaX * perUnit, dy = -deltaY * perUnit;
            if (modifiers.HasFlag(CanvasModifiers.Shift))
            {
                dx -= deltaY * perUnit;
                dy = 0;
            }
            Viewport.ScrollBy(dx, dy);
        }
        if (_drag is MoveDrag or ResizeDrag or RotateDrag or MarqueeDrag or CropDrag or FramePhotoDrag && _hasLastView) ApplyDrag(_lastView, _lastModifiers);
    }

    /// Two-finger gesture: pans by the fingers' movement and zooms by <paramref name="scale"/> about
    /// their centre. Any one-finger drag in progress is cancelled first.
    public void Pinch(PointD viewCenter, double scale, double translateX, double translateY)
    {
        if (_drag is not null and not PanDrag) CancelDrag();
        Viewport.ScrollBy(-translateX, -translateY);
        if (scale > 0 && Math.Abs(scale - 1) > 1e-6) Viewport.ZoomAt(Viewport.Zoom * scale, viewCenter);
    }

    void Remember(PointD viewPoint, CanvasModifiers modifiers)
    {
        _lastView = viewPoint;
        _hasLastView = true;
        _lastModifiers = modifiers;
    }

    void SetPointerKind(PointerKind kind)
    {
        if (kind == _pointerKind) return;
        _pointerKind = kind;
        Invalidate();
    }

    void ClearDrag()
    {
        _drag = null;
        _guides.Clear();
        _spacing.Clear();
        _marquee = null;
        _badge = null;
        _liveIds = NoIds;
        _frameDropTargetId = null;
        _frameDropImageId = null;
    }

    // MARK: - Dragging

    void ApplyDrag(PointD viewPoint, CanvasModifiers modifiers)
    {
        var p = Viewport.ToDesign(viewPoint);
        bool shift = modifiers.HasFlag(CanvasModifiers.Shift);
        bool alt = modifiers.HasFlag(CanvasModifiers.Alt);
        bool control = modifiers.HasFlag(CanvasModifiers.Control);
        double px = Viewport.OnePixel;

        switch (_drag)
        {
            case PendingDrag pending:
            {
                if (viewPoint.DistanceTo(pending.StartView) <= DragThreshold(modifiers)) return;
                if (!Model.SelectedElements.Any(e => !e.IsLocked))
                {
                    ClearDrag();
                    UpdateCursor();
                    return;
                }
                bool duplicate = alt || control;
                Model.BeginInteraction();
                // Ctrl- or Alt-drag duplicates. The copies go into this drag's undo step, so one Undo
                // (or Escape while dragging) removes them again.
                if (duplicate) Model.DuplicateSelection(offset: 0);
                PrepareSnapTargets();
                var originals = Model.SelectedElements.Where(e => !e.IsLocked).ToDictionary(e => e.Id, e => e.Frame);
                _drag = new MoveDrag(pending.Start, originals, Model.SelectionBounds ?? RectD.Zero, duplicate) { ControlLatched = control };
                _liveIds = originals.Keys.ToHashSet();
                UpdateCursor();
                ApplyDrag(viewPoint, modifiers);
                return;
            }

            case MoveDrag move:
            {
                if (!control) move.ControlLatched = false;
                double dx = p.X - move.Start.X, dy = p.Y - move.Start.Y;
                if (shift)
                {
                    if (Math.Abs(dx) > Math.Abs(dy)) dy = 0; else dx = 0;
                }
                _guides.Clear();
                bool snapping = Model.SnappingEnabled && !(control && !move.ControlLatched);
                if (snapping)
                {
                    // Line up with an edge or centre, or make a gap match another (whichever is nearer).
                    double threshold = SnapDistance * px;
                    if (!(shift && dx == 0))
                    {
                        var moved = move.Bounds.OffsetBy(dx, dy);
                        var align = CanvasGeometry.Snap([moved.MinX, moved.MidX, moved.MaxX], _snapXs, threshold);
                        var even = SpacingGuides.Snap(moved, _snapRects, horizontal: true, threshold);
                        if (align is { } sx && (even is not { } ex || Math.Abs(sx.Delta) <= Math.Abs(ex)))
                        {
                            dx += sx.Delta;
                            _guides.Add(new SnapGuide(true, sx.Guide));
                        }
                        else if (even is { } evenX)
                        {
                            dx += evenX;
                        }
                    }
                    if (!(shift && dy == 0))
                    {
                        var moved = move.Bounds.OffsetBy(dx, dy);
                        var align = CanvasGeometry.Snap([moved.MinY, moved.MidY, moved.MaxY], _snapYs, threshold);
                        var even = SpacingGuides.Snap(moved, _snapRects, horizontal: false, threshold);
                        if (align is { } sy && (even is not { } ey || Math.Abs(sy.Delta) <= Math.Abs(ey)))
                        {
                            dy += sy.Delta;
                            _guides.Add(new SnapGuide(false, sy.Guide));
                        }
                        else if (even is { } evenY)
                        {
                            dy += evenY;
                        }
                    }
                }
                Model.UpdateInteraction(design =>
                {
                    foreach (var (id, frame) in move.Originals)
                    {
                        if (design.FindElement(id) is { } element) element.Frame = frame.OffsetBy(dx, dy);
                    }
                });
                _spacing.Clear();
                _spacing.AddRange(SpacingGuides.Measurements(move.Bounds.OffsetBy(dx, dy), _snapRects, Model.Design.Bounds, 0.5 * px));
                // A single photo dragged over a frame goes into it on release.
                if (move.Originals.Count == 1 && !move.Duplicated && move.Originals.Keys.First() is var movingId &&
                    Model.Design.FindElement(movingId)?.Kind == ElementKind.Image && FrameTarget(p, excluding: movingId) is { } frameTarget)
                {
                    _frameDropTargetId = frameTarget.Id;
                    _frameDropImageId = movingId;
                    _guides.Clear();
                    _spacing.Clear();
                }
                else
                {
                    _frameDropTargetId = null;
                    _frameDropImageId = null;
                }
                var unit = Model.Unit;
                _badge = new CanvasBadge($"{Format(unit.FromPixels(move.Bounds.MinX + dx), unit)}, {Format(unit.FromPixels(move.Bounds.MinY + dy), unit)}", viewPoint);
                break;
            }

            case ResizeDrag resize:
            {
                _guides.Clear();
                var unit = Model.Unit;
                if (!resize.IsGroup && resize.Originals.Count == 1)
                {
                    var original = resize.Originals.Values.First();
                    bool keep = CanvasGeometry.KeepsAspect(original) != shift;
                    var resized = CanvasGeometry.Resize(original, resize.Handle, p, keep, fromCenter: alt);
                    // Snap the moving edges of unrotated elements.
                    if (Model.SnappingEnabled && original.Rotation == 0 && (!keep || !resize.Handle.IsCorner()) && !alt)
                    {
                        var (snapped, guides) = CanvasGeometry.SnapResize(resized, resize.Handle, _snapXs, _snapYs, SnapDistance * px);
                        resized = snapped;
                        _guides.AddRange(guides);
                    }
                    Model.UpdateInteraction(design =>
                    {
                        if (design.IndexOf(original.Id) is { } i) design.Elements[i] = resized.Copy();
                    });
                    _badge = new CanvasBadge($"{Format(unit.FromPixels(resized.Frame.Width), unit)} × {Format(unit.FromPixels(resized.Frame.Height), unit)} {unit.Symbol()}", viewPoint);
                }
                else
                {
                    // Group resize: uniform scale about the opposite corner.
                    var (factor, anchor) = CanvasGeometry.GroupScale(resize.Handle, p, resize.Bounds);
                    Model.UpdateInteraction(design =>
                    {
                        foreach (var (id, original) in resize.Originals)
                        {
                            if (design.IndexOf(id) is { } i) design.Elements[i] = CanvasGeometry.ScaledInGroup(original, anchor, factor);
                        }
                    });
                    _badge = new CanvasBadge($"{(int)Math.Round(factor * 100, MidpointRounding.AwayFromZero)}%", viewPoint);
                }
                break;
            }

            case RotateDrag rotate:
            {
                double delta = CanvasGeometry.Angle(rotate.Pivot, p) - rotate.StartAngle;
                double baseAngle = !rotate.IsGroup && rotate.Originals.Count == 1 ? rotate.Originals.Values.First().Rotation : 0;
                double target = CanvasGeometry.SnapRotation(baseAngle + delta, shift);
                delta = target - baseAngle;
                Model.UpdateInteraction(design =>
                {
                    foreach (var (id, original) in rotate.Originals)
                    {
                        if (design.IndexOf(id) is { } i) design.Elements[i] = CanvasGeometry.Rotated(original, rotate.Pivot, delta);
                    }
                });
                _badge = new CanvasBadge($"{(int)Math.Round(CanvasGeometry.NormalizedDegrees(target), MidpointRounding.AwayFromZero)}°", viewPoint);
                break;
            }

            case CropDrag crop:
            {
                // Crop mode ended some other way mid-drag (the inspector's Done, a menu): stop changing the photo.
                if (Model.CroppingImage?.Id != crop.Original.Id) break;
                var local = CropGeometry.ToLocal(p, crop.Original);
                var delta = local - crop.Start;
                var changed = crop.Hit.Kind switch
                {
                    CropHitKind.Resize => CropGeometry.ResizeCrop(crop.Layout, crop.Hit.Handle, delta,
                                                                  keepAspect: Model.CropAspect != CropAspect.Free || shift),
                    CropHitKind.Scale => CropGeometry.ScaleImage(crop.Layout, crop.Hit.Handle, delta),
                    _ => CropGeometry.MoveImage(crop.Layout, delta),
                };
                var updated = CropGeometry.Apply(changed, crop.Original);
                Model.UpdateInteraction(design =>
                {
                    if (design.IndexOf(updated.Id) is { } i) design.Elements[i] = updated.Copy();
                });
                var unit = Model.Unit;
                string Size(RectD r) => $"{Format(unit.FromPixels(r.Width), unit)} × {Format(unit.FromPixels(r.Height), unit)} {unit.Symbol()}";
                _badge = crop.Hit.Kind switch
                {
                    CropHitKind.Resize => new CanvasBadge(Size(changed.Crop), viewPoint),
                    CropHitKind.Scale => new CanvasBadge(Size(changed.Image), viewPoint),
                    _ => null,
                };
                break;
            }

            case FramePhotoDrag photoDrag:
            {
                // Adjusting ended some other way mid-drag (the inspector's Done, a menu): stop changing the photo.
                if (Model.AdjustingFrame?.Id != photoDrag.Original.Id) break;
                if (photoDrag.Original.Content is not FrameContent { Photo: { } photo } frame) break;
                var rect = photoDrag.Rect;
                if (!(rect.Width > 0 && rect.Height > 0)) break;
                var local = p.Applying(photoDrag.Original.Transform.Inverted());
                RectD target;
                if (photoDrag.Hit.IsScale)
                {
                    // The opposite corner stays put; the photo keeps its proportions.
                    var s = photoDrag.Hit.Corner.Signs();
                    var anchor = new PointD(s.X < 0 ? rect.MaxX : rect.MinX, s.Y < 0 ? rect.MaxY : rect.MinY);
                    double f = Math.Max(0.05, Math.Max(Math.Abs(local.X - anchor.X) / rect.Width, Math.Abs(local.Y - anchor.Y) / rect.Height));
                    double w = rect.Width * f, h = rect.Height * f;
                    target = new RectD(s.X < 0 ? anchor.X - w : anchor.X, s.Y < 0 ? anchor.Y - h : anchor.Y, w, h);
                }
                else
                {
                    target = rect.OffsetBy(local.X - photoDrag.Start.X, local.Y - photoDrag.Start.Y);
                }
                var placed = FrameGeometry.Placing(photo, target, photoDrag.Box);
                var id = photoDrag.Original.Id;
                Model.UpdateInteraction(design =>
                {
                    if (design.FindElement(id) is { Content: FrameContent current }) current.Photo = placed.Copy();
                });
                _badge = photoDrag.Hit.IsScale
                    ? new CanvasBadge($"{(int)Math.Round(placed.Zoom * 100, MidpointRounding.AwayFromZero)}%", viewPoint)
                    : null;
                break;
            }

            case MarqueeDrag marquee:
            {
                if (!marquee.Started && viewPoint.DistanceTo(marquee.StartView) <= Metrics.DragThreshold) return;
                marquee.Started = true;
                var start = marquee.Start;
                var rect = new RectD(Math.Min(start.X, p.X), Math.Min(start.Y, p.Y), Math.Abs(p.X - start.X), Math.Abs(p.Y - start.Y));
                _marquee = rect;
                var selection = new HashSet<Guid>(marquee.Base);
                foreach (var element in Model.Design.Elements)
                {
                    if (!element.IsHidden && rect.Intersects(element.BoundingBox)) selection.Add(element.Id);
                }
                Model.Selection = selection;
                break;
            }

            case PanDrag pan:
            {
                double zoom = Viewport.Zoom;
                Viewport.SetOrigin(new PointD(pan.StartOrigin.X - (viewPoint.X - pan.StartView.X) / zoom,
                                              pan.StartOrigin.Y - (viewPoint.Y - pan.StartView.Y) / zoom));
                break;
            }
        }
        Invalidate();
    }

    static string Format(double value, MeasurementUnit unit) => NumberFormat.Format(value, unit.Decimals());

    /// Edges and centres of the artboard and of every other visible element, and those elements' boxes
    /// for spacing guides.
    void PrepareSnapTargets()
    {
        var art = Model.Design.Bounds;
        var xs = new List<double> { art.MinX, art.MidX, art.MaxX };
        var ys = new List<double> { art.MinY, art.MidY, art.MaxY };
        var rects = new List<RectD>();
        var selection = Model.Selection;
        foreach (var element in Model.Design.Elements)
        {
            if (element.IsHidden || selection.Contains(element.Id)) continue;
            var b = element.BoundingBox;
            xs.AddRange([b.MinX, b.MidX, b.MaxX]);
            ys.AddRange([b.MinY, b.MidY, b.MaxY]);
            rects.Add(b);
        }
        _snapXs = xs;
        _snapYs = ys;
        _snapRects = rects;
    }

    bool IsOutsideView(PointD viewPoint)
    {
        var size = Viewport.ViewSize;
        return viewPoint.X < 0 || viewPoint.Y < 0 || viewPoint.X > size.Width || viewPoint.Y > size.Height;
    }

    /// Scrolls a little towards a point outside the view. True if the view moved.
    bool ScrollTowards(PointD viewPoint)
    {
        var size = Viewport.ViewSize;
        double dx = viewPoint.X < 0 ? viewPoint.X : viewPoint.X > size.Width ? viewPoint.X - size.Width : 0;
        double dy = viewPoint.Y < 0 ? viewPoint.Y : viewPoint.Y > size.Height ? viewPoint.Y - size.Height : 0;
        if (dx == 0 && dy == 0) return false;
        var before = Viewport.Origin;
        Viewport.ScrollBy(Math.Clamp(dx, -AutoscrollStep, AutoscrollStep), Math.Clamp(dy, -AutoscrollStep, AutoscrollStep));
        return Viewport.Origin != before;
    }

    // MARK: - Hover and cursor

    void UpdateHover(PointD viewPoint)
    {
        var hit = ElementAt(Viewport.ToDesign(viewPoint))?.Id;
        if (hit != _hoverId)
        {
            _hoverId = hit;
            Invalidate();
        }
        UpdateCursor();
    }

    void UpdateCursor()
    {
        var cursor = _drag switch
        {
            PanDrag => CanvasCursor.Pan,
            MoveDrag => CanvasCursor.Move,
            PendingDrag => Model.SelectedElements.Any(e => !e.IsLocked) ? CanvasCursor.Move : CanvasCursor.Arrow,
            ResizeDrag resize => ResizeCursor(resize.Handle, !resize.IsGroup && resize.Originals.Count == 1 ? resize.Originals.Values.First().Rotation : 0),
            RotateDrag => CanvasCursor.Rotate,
            MarqueeDrag => CanvasCursor.Arrow,
            CropDrag crop => CropCursor(crop.Hit, crop.Original.Rotation),
            FramePhotoDrag photoDrag => FramePhotoCursor(photoDrag.Hit, photoDrag.Original.Rotation),
            _ => _spaceHeld ? CanvasCursor.Pan : HoverCursor(),
        };
        SetCursor(cursor);
    }

    CanvasCursor HoverCursor()
    {
        if (!_hasLastView || _pointerKind == PointerKind.Touch) return CanvasCursor.Arrow;
        var p = Viewport.ToDesign(_lastView);
        if (Model.CroppingImage is { } cropping)
        {
            return CropHitAt(p) is { } cropHit ? CropCursor(cropHit, cropping.Rotation) : CanvasCursor.Arrow;
        }
        if (Model.AdjustingFrame is { } adjusting)
        {
            return FramePhotoHitAt(p) is { } photoHit ? FramePhotoCursor(photoHit, adjusting.Rotation) : CanvasCursor.Arrow;
        }
        if (HandleAt(p) is { } hit)
        {
            return hit.IsRotate ? CanvasCursor.Rotate : ResizeCursor(hit.Handle, Chrome()?.Angle ?? 0);
        }
        return ElementAt(p) is { IsLocked: false } ? CanvasCursor.Move : CanvasCursor.Arrow;
    }

    /// Resize cursors on the crop's edges and corners and on the picture's corners, a hand over the picture.
    static CanvasCursor CropCursor(CropHit hit, double rotationDegrees) =>
        hit.Kind == CropHitKind.Pan ? CanvasCursor.Pan : ResizeCursor(hit.Handle, rotationDegrees);

    /// A resize cursor on the photo's corners, a hand over the photo.
    static CanvasCursor FramePhotoCursor(FramePhotoHit hit, double rotationDegrees) =>
        hit.IsScale ? ResizeCursor(hit.Corner, rotationDegrees) : CanvasCursor.Pan;

    /// The standard resize cursor closest to a handle's direction once the element is rotated.
    public static CanvasCursor ResizeCursor(Handle handle, double rotationDegrees)
    {
        var s = handle.Signs();
        double theta = rotationDegrees * Math.PI / 180;
        double x = s.X * Math.Cos(theta) - s.Y * Math.Sin(theta);
        double y = s.X * Math.Sin(theta) + s.Y * Math.Cos(theta);
        double angle = Math.Atan2(y, x) * 180 / Math.PI;
        angle = ((angle % 180) + 180) % 180;
        return angle switch
        {
            < 22.5 or >= 157.5 => CanvasCursor.ResizeHorizontal,
            < 67.5 => CanvasCursor.ResizeDiagonalDown,
            < 112.5 => CanvasCursor.ResizeVertical,
            _ => CanvasCursor.ResizeDiagonalUp,
        };
    }

    void SetCursor(CanvasCursor cursor)
    {
        if (cursor == _cursor) return;
        _cursor = cursor;
        CursorChanged?.Invoke(this, EventArgs.Empty);
    }

    // MARK: - Keyboard

    /// Handles a key pressed while the canvas has focus. Returns false for keys it leaves to the
    /// rest of the window (so Ctrl+Tab still moves focus out of the canvas).
    public bool KeyDown(CanvasKey key, CanvasModifiers modifiers)
    {
        bool shift = modifiers.HasFlag(CanvasModifiers.Shift);
        bool plain = (modifiers & (CanvasModifiers.Control | CanvasModifiers.Alt)) == 0;
        switch (key)
        {
            case CanvasKey.Escape:
                if (CancelDrag()) return true;
                if (Model.CroppingImageId is not null)
                {
                    // Escape finishes cropping, keeping the crop (as on the Mac).
                    Model.EndCropping();
                    return true;
                }
                if (Model.AdjustingFrameId is not null)
                {
                    // Escape finishes adjusting, keeping the photo where it is (as on the Mac).
                    Model.EndAdjustingFrame();
                    return true;
                }
                if (!Model.HasSelection) return false;
                Model.DeselectAll();
                AnnounceSelection();
                return true;

            case CanvasKey.Left or CanvasKey.Right or CanvasKey.Up or CanvasKey.Down:
            {
                if (!plain) return false;
                if (_drag is not null) return true;
                int dx = key == CanvasKey.Left ? -1 : key == CanvasKey.Right ? 1 : 0;
                int dy = key == CanvasKey.Up ? -1 : key == CanvasKey.Down ? 1 : 0;
                if (Model.CroppingImage is not null)
                {
                    // While cropping, the arrow keys slide the picture behind the crop.
                    double step = shift ? 10 : 1;
                    Model.NudgeCrop(dx * step, dy * step);
                    return true;
                }
                if (Model.AdjustingFrame is not null)
                {
                    // While adjusting, the arrow keys slide the photo inside the frame.
                    double step = shift ? 10 : 1;
                    Model.NudgeFramePhoto(dx * step, dy * step);
                    return true;
                }
                if (Model.SelectedElements.Any(e => !e.IsLocked))
                {
                    double step = shift ? 10 : 1;
                    Model.Nudge(dx * step, dy * step);
                    AnnounceGeometry(null);
                }
                else if (!Model.HasSelection)
                {
                    // Nothing to move: the arrow keys scroll the view instead.
                    double stepX = shift ? Viewport.ViewSize.Width * 0.9 : 40, stepY = shift ? Viewport.ViewSize.Height * 0.9 : 40;
                    Viewport.ScrollBy(dx * stepX, dy * stepY);
                }
                return true;
            }

            case CanvasKey.Delete or CanvasKey.Backspace:
                if (!plain || !Model.HasSelection) return false;
                Model.DeleteSelection();
                AnnounceSelection();
                return true;

            case CanvasKey.Enter:
                if (_drag is not null) return true;
                if (Model.CroppingImageId is not null)
                {
                    Model.EndCropping();
                    return true;
                }
                if (Model.AdjustingFrameId is not null)
                {
                    Model.EndAdjustingFrame();
                    return true;
                }
                if (!plain) return false;
                if (Model.SingleSelection is { Kind: ElementKind.Text, IsLocked: false } text)
                {
                    Model.BeginTextEditing(text.Id);
                    return true;
                }
                // Enter on a selected photo crops it (the Mac's Return).
                if (Model.SingleSelection is { } image && EditorModel.CanCrop(image))
                {
                    Model.BeginCropping(image.Id);
                    return true;
                }
                // Enter on a frame adjusts its photo, or asks for one when it's empty.
                if (Model.SingleSelection is { Kind: ElementKind.Frame, IsLocked: false } frame)
                {
                    if (EditorModel.CanAdjustFrame(frame)) Model.BeginAdjustingFrame(frame.Id);
                    else Model.ChoosePhoto(frame.Id);
                    return true;
                }
                return false;

            case CanvasKey.Plus or CanvasKey.Minus:
                // While adjusting, + and − zoom the photo; otherwise they are left to the window (zoom).
                if (Model.AdjustingFrame is null || (modifiers & (CanvasModifiers.Control | CanvasModifiers.Alt)) != 0) return false;
                if (_drag is not null) return true;
                Model.ZoomFramePhoto(key == CanvasKey.Plus ? 1.1 : 1 / 1.1);
                return true;

            case CanvasKey.Tab:
            {
                if (!plain || _drag is not null) return false;
                if (Model.SelectNext(backwards: shift) is not { } next) return false;
                Viewport.ScrollToVisible(next.BoundingBox.InsetBy(-40, -40));
                AnnounceSelection();
                return true;
            }

            case CanvasKey.PageUp or CanvasKey.PageDown:
            {
                if (!plain) return false;
                double direction = key == CanvasKey.PageUp ? -1 : 1;
                if (shift) Viewport.ScrollBy(direction * Viewport.ViewSize.Width * 0.9, 0);
                else Viewport.ScrollBy(0, direction * Viewport.ViewSize.Height * 0.9);
                return true;
            }

            case CanvasKey.Space:
                if (!plain) return false;
                if (!_spaceHeld)
                {
                    _spaceHeld = true;
                    UpdateCursor();
                }
                return true;
        }
        return false;
    }

    /// A key was released (Space ends pan mode).
    public bool KeyUp(CanvasKey key, CanvasModifiers modifiers)
    {
        if (key != CanvasKey.Space || !_spaceHeld) return false;
        _spaceHeld = false;
        UpdateCursor();
        return true;
    }

    // MARK: - Context menu and drops

    /// Right-click (or the context-menu key, with no point): selects what was clicked if it isn't
    /// selected yet, then returns the menu for the selection.
    public IReadOnlyList<CanvasMenuItem> ContextMenu(PointD? viewPoint, PointerKind kind = PointerKind.Mouse)
    {
        CancelDrag();
        if (viewPoint is { } v && ElementAt(Viewport.ToDesign(v), kind) is { } hit && !Model.Selection.Contains(hit.Id))
        {
            Model.Select(hit.Id);
        }
        return CanvasMenu.Items(Model);
    }

    /// Whether a drag can be dropped on the canvas.
    public static bool CanAcceptDrop(IPasteboard data) =>
        DragPayload.IsPayload(data.Text()) ||
        (data.HasFiles ? !data.FilePaths().Any(IsDesignFile) : ElementClipboard.CanPaste(data));

    /// Whether a drag carries one photo that can go into a frame: a picture file (not an SVG), or
    /// picture data from another app.
    public static bool CarriesPhoto(IPasteboard data)
    {
        if (data.HasFiles)
        {
            var files = data.FilePaths();
            return files.Count == 1 && EditorModel.IsPhotoFile(files[0]);
        }
        return data.HasImage && !data.HasElements && !data.HasSvg;
    }

    /// Something is being dragged over the canvas at <paramref name="viewPoint"/>: a photo over a
    /// frame outlines the frame, as it will go in when dropped.
    public void DragOver(PointD viewPoint, IPasteboard data)
    {
        DropHighlight = true;
        var target = CarriesPhoto(data) ? FrameTarget(Viewport.ToDesign(viewPoint))?.Id : null;
        if (target == _frameDropTargetId) return;
        _frameDropTargetId = target;
        Invalidate();
    }

    /// Drops dragged content where it lands: a photo onto a frame goes into it; otherwise sidebar
    /// items, image and SVG files (linked when they come from the logo folder), Wheelhouse elements
    /// or other apps' data. Returns false when nothing was added; dropped .wheelhouse files are left
    /// to the window, which opens them.
    public bool Drop(PointD viewPoint, IPasteboard data)
    {
        DropHighlight = false;
        _frameDropTargetId = null;
        var point = Viewport.ToDesign(viewPoint);
        if (CarriesPhoto(data) && FrameTarget(point) is { } frame)
        {
            bool done = data.HasFiles
                ? Model.PutPhoto(data.FilePaths()[0], frame.Id)
                : data.ImageData() is { } image && Model.PutPhoto(image, frame.Id);
            if (done)
            {
                Announced?.Invoke(this, "Photo put in frame");
                return true;
            }
        }
        if (data.Text() is { } text && DragPayload.IsPayload(text)) return DragPayload.Handle(text, Model, point);
        var files = data.FilePaths();
        if (files.Count > 0)
        {
            if (files.Any(IsDesignFile)) return false;
            var folder = NormalizedFolder(Model.Preferences.LogoFolder);
            bool linked = files.All(f => string.Equals(NormalizedFolder(Path.GetDirectoryName(Path.GetFullPath(f)) ?? ""), folder,
                                                       StringComparison.OrdinalIgnoreCase));
            Model.ImportFiles(files, point, linked);
            return true;
        }
        return ElementClipboard.Paste(Model, data, point);
    }

    static bool IsDesignFile(string path) =>
        Path.GetExtension(path).Equals(DesignDocument.FileExtension, StringComparison.OrdinalIgnoreCase);

    static string NormalizedFolder(string folder) =>
        folder.Length == 0 ? "" : Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    // MARK: - Zoom commands

    public void ZoomToFit() => Viewport.ZoomToFit();

    public void ZoomTo(double level) => Viewport.ZoomTo(level);

    /// Scrolls the selection into view (with some room around it).
    public void ScrollToSelection()
    {
        if (Model.SelectionBounds is { } bounds) Viewport.ScrollToVisible(bounds.InsetBy(-40, -40));
    }

    // MARK: - Cut-out hit testing

    /// Whether a cut-out image is see-through at a design-space point.
    bool IsTransparent(Element element, PointD point)
    {
        if (element.Content is not ImageContent { MaskAssetId: { } maskId } image) return false;
        if (!_maskCache.TryGetValue(maskId, out var mask))
        {
            mask = LoadMask(maskId);
            if (_maskCache.Count > 32) _maskCache.Clear();
            _maskCache[maskId] = mask;
        }
        if (mask is null) return false;
        var local = point.Applying(element.Transform.Inverted());
        var crop = image.Crop;
        double u = crop.MinX + local.X / element.Frame.Width * crop.Width;
        double v = crop.MinY + local.Y / element.Frame.Height * crop.Height;
        int x = (int)Math.Floor(u * mask.Width), y = (int)Math.Floor(v * mask.Height);
        if (x < 0 || y < 0 || x >= mask.Width || y >= mask.Height) return true;
        return mask[x, y] < 24;
    }

    /// The mask scaled down to at most 384 pixels (enough to tell where the subject is).
    MaskBitmap? LoadMask(Guid maskId)
    {
        if (!Model.Design.Assets.TryGetValue(maskId, out var data)) return null;
        try
        {
            if (ImageImport.PixelSize(data) is not { } size || !(size.Width > 0 && size.Height > 0)) return null;
            double factor = Math.Min(1, 384 / Math.Max(size.Width, size.Height));
            int width = Math.Max(1, (int)Math.Round(size.Width * factor)), height = Math.Max(1, (int)Math.Round(size.Height * factor));
            return MaskBitmap.FromPng(data, width, height);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    // MARK: - Text editing

    void SyncTextSession()
    {
        var editing = Model.EditingTextId;
        bool changed = false;
        if (_textSession is { } session && session.ElementId != editing)
        {
            session.IsActive = false;
            _textSession = null;
            changed = true;
        }
        if (editing is { } id && _textSession is null)
        {
            _textSession = new CanvasTextSession(Model, id);
            changed = true;
            Announced?.Invoke(this, "Editing text. Press Escape or Ctrl+Enter to finish.");
        }
        if (changed) TextEditingChanged?.Invoke(this, EventArgs.Empty);
    }

    // MARK: - Announcements

    void AnnounceSelection() => Announced?.Invoke(this, CanvasDescriptions.Selection(Model));

    void AnnounceGeometry(string? verb)
    {
        var selected = Model.SelectedElements;
        string text = selected.Count == 1
            ? CanvasDescriptions.Geometry(selected[0], Model.Unit)
            : Model.SelectionBounds is { } b
                ? $"{selected.Count} items, x {Format(Model.Unit.FromPixels(b.X), Model.Unit)}, y {Format(Model.Unit.FromPixels(b.Y), Model.Unit)}"
                : "";
        if (text.Length == 0) return;
        Announced?.Invoke(this, verb is null ? text : $"{verb}, {text}");
    }

    // MARK: - Observation

    void ModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(EditorModel.Design):
                var size = Model.Design.Size;
                if (size != _lastDesignSize)
                {
                    _lastDesignSize = size;
                    Viewport.SetDesignSize(size);
                }
                if (_hoverId is { } hover && Model.Design.FindElement(hover) is null) _hoverId = null;
                Invalidate();
                break;
            case nameof(EditorModel.Selection):
            case nameof(EditorModel.BusyElementIds):
                Invalidate();
                break;
            case nameof(EditorModel.EditingTextId):
                SyncTextSession();
                Invalidate();
                break;
            case nameof(EditorModel.CroppingImageId):
                Announced?.Invoke(this, Model.CroppingImageId is null
                    ? "Finished cropping"
                    : "Cropping. Drag the corners or edges to crop, or drag the photo to move it. Arrow keys move the photo. Press Enter when done.");
                UpdateCursor();
                Invalidate();
                break;
            case nameof(EditorModel.CropAspect):
                UpdateCursor();
                Invalidate();
                break;
            case nameof(EditorModel.AdjustingFrameId):
                Announced?.Invoke(this, Model.AdjustingFrameId is null
                    ? "Finished adjusting the photo"
                    : "Adjusting the photo in the frame. Drag it to move it, or drag its corners to zoom. Arrow keys move it, plus and minus zoom. Press Enter when done.");
                UpdateCursor();
                Invalidate();
                break;
        }
    }

    void ViewportChanged(object? sender, EventArgs e)
    {
        if (Math.Abs(Model.Zoom - Viewport.Zoom) > 0.0001) Model.Zoom = Viewport.Zoom;
        Invalidate();
    }

    void Invalidate() => NeedsDisplay?.Invoke(this, EventArgs.Empty);

    /// Stops observing the model and removes the canvas commands this controller installed.
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Model.PropertyChanged -= ModelPropertyChanged;
        Viewport.Changed -= ViewportChanged;
        var commands = Model.CanvasCommands;
        if (commands.ZoomToFit == _zoomToFit) commands.ZoomToFit = null;
        if (commands.ZoomTo == _zoomTo) commands.ZoomTo = null;
        if (commands.ZoomIn == _zoomIn) commands.ZoomIn = null;
        if (commands.ZoomOut == _zoomOut) commands.ZoomOut = null;
        if (commands.CommitTextEditing == _commitText) commands.CommitTextEditing = null;
        if (Model.VisibleCenterProvider == _visibleCenter) Model.VisibleCenterProvider = null;
    }
}

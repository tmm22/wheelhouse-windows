using Wheelhouse.Core;

namespace Wheelhouse.Editor;

// Platform-neutral input for the canvas. The WPF canvas translates mouse, pen, touch and keyboard
// events into these, so the whole interaction model runs (and is tested) without a UI framework.

/// Modifier keys held during a pointer or key event.
[Flags]
public enum CanvasModifiers
{
    None = 0,
    /// Constrains moves to one axis, inverts "keep proportions" on resize, snaps rotation to 15°,
    /// extends the selection on click, and makes arrow keys move 10 px.
    Shift = 1,
    /// Ctrl-click toggles an element in the selection; Ctrl-drag duplicates (Windows convention);
    /// pressing Ctrl while dragging turns snapping off for that move (⌘ on the Mac).
    Control = 2,
    /// Alt-drag duplicates (the Mac's Option); Alt-dragging a handle resizes from the centre.
    Alt = 4,
}

/// What produced a pointer event. Touch and pen get larger targets and drag thresholds.
public enum PointerKind { Mouse, Pen, Touch }

/// Which button started a pointer press.
public enum CanvasPointerButton
{
    /// Left mouse button, pen tip or a finger.
    Primary,
    /// Middle mouse button: drags the view around (pans).
    Middle,
}

/// Keys the canvas handles itself (everything else goes to menus and shortcuts).
public enum CanvasKey { Left, Right, Up, Down, Tab, Enter, Escape, Delete, Backspace, PageUp, PageDown, Space, Plus, Minus }

/// Pointer shapes the canvas asks for; the host maps them to the platform's standard cursors.
public enum CanvasCursor
{
    Arrow,
    /// Over something that can be dragged, and while moving it (four-way arrow).
    Move,
    /// Resize handle on a left or right edge.
    ResizeHorizontal,
    /// Resize handle on a top or bottom edge.
    ResizeVertical,
    /// Resize handle on the top-left/bottom-right diagonal (after rotation).
    ResizeDiagonalDown,
    /// Resize handle on the top-right/bottom-left diagonal (after rotation).
    ResizeDiagonalUp,
    /// Rotate handle (the Mac uses a crosshair here too).
    Rotate,
    /// Space held or middle-button panning.
    Pan,
}

/// Sizes of the selection chrome and pointer tolerances, in view units (DIPs). Larger than the
/// Mac's for easy grabbing, and larger again for fingers.
public sealed record HandleMetrics(
    double CornerRadius,
    double SideLength,
    double SideThickness,
    double RotateRadius,
    double RotateDistance,
    double HitRadius,
    double RotateHitRadius,
    double Tolerance,
    double ThinExtra,
    double DragThreshold)
{
    /// Mac sizes, slightly enlarged: corner handles 6.5 (5.5), side bars 18 × 7 (16 × 6), rotate
    /// knob 10 (9) at 28 above the top edge, grab radius 12 (9).
    public static readonly HandleMetrics Mouse = new(6.5, 18, 7, 10, 28, 12, 15, 3, 6, 3);
    public static readonly HandleMetrics Pen = new(6.5, 18, 7, 10, 28, 14, 16, 4, 6, 4);
    /// Fingers cover the handle, so the knobs are bigger and the rotate knob sits further out.
    public static readonly HandleMetrics Touch = new(9, 24, 9, 13, 40, 22, 24, 8, 8, 8);

    public static HandleMetrics For(PointerKind kind) => kind switch
    {
        PointerKind.Touch => Touch,
        PointerKind.Pen => Pen,
        _ => Mouse,
    };
}

/// Counts taps for input that has no click count of its own (touch): a tap close to the previous
/// one in time and place continues the series.
public sealed class ClickCounter
{
    PointD _last;
    long _lastTime = long.MinValue;
    int _count;

    /// Registers a press at <paramref name="viewPoint"/> (time in milliseconds) and returns its click
    /// count: 1 for a single tap, 2 for a double tap, and so on.
    public int Register(PointD viewPoint, long timeMilliseconds, int maxDelayMilliseconds, double maxDistance)
    {
        bool continues = _lastTime != long.MinValue &&
                         timeMilliseconds - _lastTime <= maxDelayMilliseconds && timeMilliseconds >= _lastTime &&
                         viewPoint.DistanceTo(_last) <= maxDistance;
        _count = continues ? _count + 1 : 1;
        _last = viewPoint;
        _lastTime = timeMilliseconds;
        return _count;
    }

    public void Reset()
    {
        _count = 0;
        _lastTime = long.MinValue;
    }
}

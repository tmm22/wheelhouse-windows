using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using Wheelhouse.Core;
using Wheelhouse.Editor;
using Wheelhouse.Shell;

namespace Wheelhouse.Views.Canvas;

/// The design canvas. Drawing, hit testing, handles, snapping and every drag live in the
/// cross-platform <see cref="CanvasController"/> and <see cref="CanvasPainter"/>; this view feeds
/// them mouse, pen, touch, wheel and keyboard input, shows the result through SkiaSharp at the
/// screen's pixel density, and adds what only WPF can do: the in-place text box, scroll bars,
/// cursors, the context menu, drag and drop, the status toast and Narrator support.
///
/// It fills in <see cref="EditorModel.CanvasCommands"/> (through the controller, plus
/// <see cref="CanvasCommands.FocusCanvas"/>) and <see cref="EditorModel.VisibleCenterProvider"/>.
public partial class CanvasView : UserControl
{
    static readonly DependencyProperty PasteboardSourceProperty = DependencyProperty.Register(
        "PasteboardSource", typeof(object), typeof(CanvasView), new PropertyMetadata(null, (d, _) => ((CanvasView)d).UpdateTheme()));
    static readonly DependencyProperty AccentSourceProperty = DependencyProperty.Register(
        "AccentSource", typeof(object), typeof(CanvasView), new PropertyMetadata(null, (d, _) => ((CanvasView)d).UpdateTheme()));

    /// How long a finger has to rest before the context menu opens (Windows' press-and-hold).
    static readonly TimeSpan LongPress = TimeSpan.FromMilliseconds(650);
    const int WM_MOUSEHWHEEL = 0x020E;

    readonly CanvasPainter _painter;
    readonly DispatcherTimer _autoscrollTimer;
    readonly DispatcherTimer _longPressTimer;
    readonly ClickCounter _taps = new();
    readonly Dictionary<int, Point> _touches = [];
    readonly ContextMenu _menu = new();
    CanvasTextEditor? _textEditor;
    HwndSource? _hwndSource;
    Window? _window;
    bool _updatingScrollBars;
    bool _altUsedWithPointer;
    int? _primaryTouch;
    bool _touchGesture;
    bool _longPressFired;
    Point _touchStart;
    bool _closed;

    public CanvasView(EditorModel model)
    {
        Model = model;
        Controller = new CanvasController(model)
        {
            // Windows' drag distance (raised in some accessibility setups) sets how far a Ctrl-drag must go.
            SystemDragDistance = Math.Max(SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance),
        };
        _painter = new CanvasPainter(Controller);
        InitializeComponent();
        DataContext = model;

        _autoscrollTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = TimeSpan.FromMilliseconds(30) };
        _autoscrollTimer.Tick += (_, _) =>
        {
            if (!Controller.Autoscroll()) _autoscrollTimer.Stop();
        };
        _longPressTimer = new DispatcherTimer(DispatcherPriority.Input, Dispatcher) { Interval = LongPress };
        _longPressTimer.Tick += (_, _) => FinishLongPress();

        Controller.NeedsDisplay += (_, _) => Surface.InvalidateVisual();
        Controller.CursorChanged += (_, _) => Surface.Cursor = CursorFor(Controller.Cursor);
        Controller.TextEditingChanged += (_, _) => SyncTextEditor();
        Controller.Announced += (_, text) => Announce(text);
        Controller.Viewport.Changed += ViewportChanged;
        model.PropertyChanged += ModelChanged;
        model.CanvasCommands.FocusCanvas = FocusCanvas;

        Surface.Cursor = CursorFor(Controller.Cursor);
        Surface.SizeChanged += (_, e) => Controller.Viewport.SetViewSize(new SizeD(e.NewSize.Width, e.NewSize.Height));
        Surface.MouseDown += SurfaceMouseDown;
        Surface.MouseMove += SurfaceMouseMove;
        Surface.MouseUp += SurfaceMouseUp;
        Surface.MouseLeave += (_, _) => Controller.PointerExited();
        Surface.MouseWheel += SurfaceMouseWheel;
        Surface.LostMouseCapture += (_, _) => CancelTracking();

        // Touch is handled here (taps, drags, pinches, press-and-hold for the menu), so Windows' own
        // press-and-hold right-click and pen flicks are turned off for the canvas.
        Surface.IsManipulationEnabled = true;
        Stylus.SetIsPressAndHoldEnabled(Surface, false);
        Stylus.SetIsFlicksEnabled(Surface, false);
        Surface.TouchDown += SurfaceTouchDown;
        Surface.TouchMove += SurfaceTouchMove;
        Surface.TouchUp += SurfaceTouchUp;
        Surface.LostTouchCapture += SurfaceLostTouchCapture;
        Surface.ManipulationStarting += (_, e) =>
        {
            e.ManipulationContainer = Surface;
            e.Mode = ManipulationModes.Scale | ManipulationModes.Translate;
            e.Handled = true;
        };
        Surface.ManipulationDelta += SurfaceManipulationDelta;
        Surface.ManipulationInertiaStarting += (_, e) =>
        {
            e.Cancel();
            e.Handled = true;
        };

        HorizontalBar.ValueChanged += (_, e) =>
        {
            if (!_updatingScrollBars) Controller.Viewport.SetHorizontalOffset(e.NewValue);
        };
        VerticalBar.ValueChanged += (_, e) =>
        {
            if (!_updatingScrollBars) Controller.Viewport.SetVerticalOffset(e.NewValue);
        };
        HorizontalBar.SizeChanged += (_, _) => UpdateScrollBars();
        VerticalBar.SizeChanged += (_, _) => UpdateScrollBars();

        ContextMenu = _menu;
        ContextMenuOpening += OpenContextMenu;
        DragEnter += DragOverCanvas;
        DragOver += DragOverCanvas;
        DragLeave += (_, _) => Controller.DropHighlight = false;
        Drop += DropOnCanvas;

        SetResourceReference(PasteboardSourceProperty, "SolidBackgroundFillColorBaseBrush");
        SetResourceReference(AccentSourceProperty, SystemColors.AccentColorKey);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        UpdateTheme();
        UpdateToast(animated: false);
    }

    public EditorModel Model { get; }

    /// The canvas's interaction model. The automated walkthrough drives the canvas through it, with
    /// view coordinates from <see cref="DesignToView"/>.
    public CanvasController Controller { get; }

    /// Draws the canvas; <see cref="CanvasPainter.Snapshot"/> gives an image of what is on screen.
    public CanvasPainter Painter => _painter;

    /// The text box shown while text is edited in place, or null.
    public TextBox? ActiveTextEditor => _textEditor?.Box;

    /// A design point in this view's coordinates (device-independent pixels from its top-left).
    public Point DesignToView(PointD designPoint)
    {
        var p = Controller.DesignToView(designPoint);
        return new Point(p.X, p.Y);
    }

    /// The design point under a point in this view's coordinates.
    public PointD ViewToDesign(Point viewPoint) => Controller.ViewToDesign(new PointD(viewPoint.X, viewPoint.Y));

    /// A design point in screen pixels (for automation that moves the real pointer).
    public Point DesignToScreen(PointD designPoint) => Surface.PointToScreen(DesignToView(designPoint));

    /// Moves keyboard focus to the canvas, or to the text being edited.
    public void FocusCanvas()
    {
        if (_textEditor is { } editor)
        {
            editor.FocusWhenReady();
            return;
        }
        FocusSelf();
    }

    /// Focuses the canvas itself. Pressing on the canvas does this, which also finishes in-place
    /// text editing (the text box loses focus).
    void FocusSelf()
    {
        Focus();
        Keyboard.Focus(this);
    }

    // MARK: - Lifetime

    void OnLoaded(object sender, RoutedEventArgs e)
    {
        Controller.Viewport.DeviceScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        Controller.WheelScrollAmount = SystemParameters.WheelScrollLines > 0 ? SystemParameters.WheelScrollLines * 16 : 48;
        if (PresentationSource.FromVisual(this) is HwndSource source && source != _hwndSource)
        {
            _hwndSource?.RemoveHook(WndProc);
            _hwndSource = source;
            source.AddHook(WndProc);
        }
        if (_window is null && Window.GetWindow(this) is { } window)
        {
            _window = window;
            window.Closed += (_, _) => Close();
        }
        SystemParameters.StaticPropertyChanged += SystemParametersChanged;
        UpdateScrollBars();
    }

    void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
        SystemParameters.StaticPropertyChanged -= SystemParametersChanged;
        _autoscrollTimer.Stop();
        _longPressTimer.Stop();
    }

    /// The window closed: stop observing the model and release drawing resources.
    void Close()
    {
        if (_closed) return;
        _closed = true;
        _textEditor?.Close();
        _textEditor = null;
        Model.PropertyChanged -= ModelChanged;
        if (Model.CanvasCommands.FocusCanvas == FocusCanvas) Model.CanvasCommands.FocusCanvas = null;
        Controller.Viewport.Changed -= ViewportChanged;
        Controller.Dispose();
        _painter.Dispose();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Controller.Viewport.DeviceScale = newDpi.DpiScaleX;
    }

    void SystemParametersChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SystemParameters.HighContrast) or nameof(SystemParameters.WheelScrollLines))
        {
            Controller.WheelScrollAmount = SystemParameters.WheelScrollLines > 0 ? SystemParameters.WheelScrollLines * 16 : 48;
            UpdateTheme();
        }
    }

    // MARK: - Drawing

    void OnPaintSurface(object? sender, SKPaintSurfaceEventArgs e)
    {
        if (_closed) return;
        _painter.Paint(e.Surface.Canvas);
    }

    /// Chrome colours: the user's Windows accent colour, a pasteboard that follows light or dark
    /// mode, and system colours in high-contrast mode.
    void UpdateTheme()
    {
        CanvasTheme theme;
        if (SystemParameters.HighContrast)
        {
            theme = new CanvasTheme
            {
                Accent = Skia(SystemColors.HighlightColor),
                Guide = Skia(SystemColors.HotTrackColor),
                Pasteboard = Skia(SystemColors.WindowColor),
                HandleFill = Skia(SystemColors.WindowColor),
                IsDark = Luminance(SystemColors.WindowColor) < 0.5,
            };
        }
        else
        {
            bool dark = GetValue(PasteboardSourceProperty) is SolidColorBrush background && Luminance(background.Color) < 0.5;
            SKColor? accent = GetValue(AccentSourceProperty) is Color color && color.A > 0 ? Skia(color) : null;
            theme = CanvasTheme.For(dark, accent);
        }
        _painter.Theme = theme;
        _textEditor?.Sync();
        Surface?.InvalidateVisual();
    }

    static SKColor Skia(Color c) => new(c.R, c.G, c.B, c.A);

    static double Luminance(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;

    void ViewportChanged(object? sender, EventArgs e)
    {
        UpdateScrollBars();
        _textEditor?.Sync();
    }

    void UpdateScrollBars()
    {
        var viewport = Controller.Viewport;
        _updatingScrollBars = true;
        try
        {
            bool horizontal = viewport.CanScrollHorizontally, vertical = viewport.CanScrollVertically;
            HorizontalBar.Visibility = horizontal ? Visibility.Visible : Visibility.Hidden;
            VerticalBar.Visibility = vertical ? Visibility.Visible : Visibility.Hidden;
            HorizontalBar.Margin = new Thickness(0, 0, vertical ? VerticalBar.ActualWidth : 0, 0);
            VerticalBar.Margin = new Thickness(0, 0, 0, horizontal ? HorizontalBar.ActualHeight : 0);
            Configure(HorizontalBar, viewport.HorizontalExtent, viewport.ViewSize.Width, viewport.HorizontalOffset);
            Configure(VerticalBar, viewport.VerticalExtent, viewport.ViewSize.Height, viewport.VerticalOffset);
        }
        finally
        {
            _updatingScrollBars = false;
        }
    }

    static void Configure(ScrollBar bar, double extent, double size, double offset)
    {
        bar.Minimum = 0;
        bar.Maximum = Math.Max(0, extent - size);
        bar.ViewportSize = Math.Max(1, size);
        bar.LargeChange = Math.Max(1, size * 0.9);
        bar.SmallChange = 40;
        bar.Value = Math.Clamp(offset, 0, bar.Maximum);
    }

    static Cursor CursorFor(CanvasCursor cursor) => cursor switch
    {
        CanvasCursor.Move => Cursors.SizeAll,
        CanvasCursor.ResizeHorizontal => Cursors.SizeWE,
        CanvasCursor.ResizeVertical => Cursors.SizeNS,
        CanvasCursor.ResizeDiagonalDown => Cursors.SizeNWSE,
        CanvasCursor.ResizeDiagonalUp => Cursors.SizeNESW,
        CanvasCursor.Rotate => Cursors.Cross,
        CanvasCursor.Pan => Cursors.Hand,
        _ => Cursors.Arrow,
    };

    // MARK: - Model

    void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(EditorModel.Toast):
                UpdateToast(animated: SystemParameters.ClientAreaAnimation);
                break;
            case nameof(EditorModel.Design):
                _textEditor?.Sync();
                (UIElementAutomationPeer.FromElement(this) as CanvasAutomationPeer)?.DesignChanged();
                break;
            case nameof(EditorModel.Selection):
                (UIElementAutomationPeer.FromElement(this) as CanvasAutomationPeer)?.SelectionChanged();
                break;
        }
    }

    void SyncTextEditor()
    {
        var session = Controller.TextEditing;
        if (_textEditor is { } editor && editor.Session != session)
        {
            _textEditor = null;
            bool hadFocus = editor.Box.IsKeyboardFocusWithin;
            editor.Close();
            if (hadFocus) FocusCanvas();
        }
        if (session is not null && _textEditor is null && !_closed)
        {
            _textEditor = new CanvasTextEditor(this, session, EditorLayer);
            _textEditor.FocusWhenReady(selectAll: true);
        }
    }

    internal CanvasTheme Theme => _painter.Theme;

    // MARK: - Toast

    /// Shows or hides the status capsule with the Mac's slide-and-fade.
    void UpdateToast(bool animated)
    {
        var message = Model.Toast;
        var duration = TimeSpan.FromMilliseconds(message is null ? 220 : 300);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        if (message is not null)
        {
            ToastBubble.Visibility = Visibility.Visible;
            ToastText.Text = message;
        }
        double opacity = message is null ? 0 : 1, offset = message is null ? 12 : 0;
        if (!animated)
        {
            ToastBubble.BeginAnimation(OpacityProperty, null);
            ToastOffset.BeginAnimation(TranslateTransform.YProperty, null);
            ToastBubble.Opacity = opacity;
            ToastOffset.Y = offset;
            if (message is null) ToastBubble.Visibility = Visibility.Collapsed;
            return;
        }
        var fade = new DoubleAnimation(opacity, duration) { EasingFunction = ease };
        if (message is null)
        {
            fade.Completed += (_, _) =>
            {
                if (Model.Toast is null) ToastBubble.Visibility = Visibility.Collapsed;
            };
        }
        ToastBubble.BeginAnimation(OpacityProperty, fade);
        ToastOffset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(offset, duration) { EasingFunction = ease });
    }

    // MARK: - Narrator

    protected override AutomationPeer OnCreateAutomationPeer() => new CanvasAutomationPeer(this);

    /// Has Narrator (or another screen reader) say something about what just happened on the canvas.
    void Announce(string text)
    {
        if (!IsKeyboardFocusWithin && !IsMouseOver) return;
        var peer = UIElementAutomationPeer.FromElement(this) ?? UIElementAutomationPeer.CreatePeerForElement(this);
        peer?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.ImportantMostRecent,
                                     text, "WheelhouseCanvas");
    }

    // MARK: - Mouse and pen

    static CanvasModifiers Modifiers()
    {
        var keys = Keyboard.Modifiers;
        var result = CanvasModifiers.None;
        if (keys.HasFlag(ModifierKeys.Shift)) result |= CanvasModifiers.Shift;
        if (keys.HasFlag(ModifierKeys.Control)) result |= CanvasModifiers.Control;
        if (keys.HasFlag(ModifierKeys.Alt)) result |= CanvasModifiers.Alt;
        return result;
    }

    /// Mouse events WPF makes up from touch are ignored (touch is handled directly); pens arrive as
    /// mouse events with a stylus device.
    static bool IsFromTouch(MouseEventArgs e) => e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Touch;

    static PointerKind KindOf(MouseEventArgs e) =>
        e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Stylus ? PointerKind.Pen : PointerKind.Mouse;

    static PointD ToPoint(Point p) => new(p.X, p.Y);

    void SurfaceMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsFromTouch(e)) return;
        FocusSelf();
        var modifiers = Modifiers();
        var point = ToPoint(e.GetPosition(Surface));
        switch (e.ChangedButton)
        {
            case MouseButton.Left:
                Controller.PointerDown(point, modifiers, e.ClickCount, KindOf(e));
                break;
            case MouseButton.Middle:
                Controller.PointerDown(point, modifiers, 1, KindOf(e), CanvasPointerButton.Middle);
                break;
            default:
                return;
        }
        if (modifiers.HasFlag(CanvasModifiers.Alt)) _altUsedWithPointer = true;
        if (Controller.IsTracking) Surface.CaptureMouse();
        e.Handled = true;
    }

    void SurfaceMouseMove(object sender, MouseEventArgs e)
    {
        if (IsFromTouch(e)) return;
        Controller.PointerMove(ToPoint(e.GetPosition(Surface)), Modifiers(), KindOf(e));
        if (Controller.WantsAutoscroll && !_autoscrollTimer.IsEnabled) _autoscrollTimer.Start();
    }

    void SurfaceMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (IsFromTouch(e) || e.ChangedButton is not (MouseButton.Left or MouseButton.Middle)) return;
        if (!Controller.IsTracking) return;
        _autoscrollTimer.Stop();
        Controller.PointerUp(ToPoint(e.GetPosition(Surface)), Modifiers(), KindOf(e));
        if (Surface.IsMouseCaptured) Surface.ReleaseMouseCapture();
        e.Handled = true;
    }

    /// The pointer capture was taken away mid-drag (another window, a dialog): put things back.
    void CancelTracking()
    {
        _autoscrollTimer.Stop();
        if (Controller.IsTracking && _primaryTouch is null) Controller.CancelDrag();
    }

    void SurfaceMouseWheel(object sender, MouseWheelEventArgs e)
    {
        Controller.Wheel(ToPoint(e.GetPosition(Surface)), 0, e.Delta, Modifiers());
        e.Handled = true;
    }

    /// Horizontal wheel and two-finger sideways touchpad scrolling (WPF has no event for it).
    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_MOUSEHWHEEL && Surface.IsMouseOver && !_closed)
        {
            int delta = unchecked((short)((long)wParam >> 16));
            Controller.Wheel(ToPoint(Mouse.GetPosition(Surface)), delta, 0, Modifiers());
            handled = true;
        }
        return IntPtr.Zero;
    }

    // MARK: - Touch

    void SurfaceTouchDown(object? sender, TouchEventArgs e)
    {
        e.Handled = true;
        FocusSelf();
        Surface.CaptureTouch(e.TouchDevice);
        var position = e.GetTouchPoint(Surface).Position;
        _touches[e.TouchDevice.Id] = position;
        if (_touches.Count == 1)
        {
            _primaryTouch = e.TouchDevice.Id;
            _touchGesture = false;
            _longPressFired = false;
            _touchStart = position;
            int clicks = _taps.Register(ToPoint(position), e.Timestamp, (int)NativeCanvasMethods.DoubleClickTime, 24);
            Controller.PointerDown(ToPoint(position), Modifiers(), clicks, PointerKind.Touch);
            _longPressTimer.Stop();
            _longPressTimer.Start();
        }
        else if (!_touchGesture)
        {
            // A second finger turns this into a pinch or two-finger pan.
            _touchGesture = true;
            _longPressTimer.Stop();
            if (Controller.IsTracking) Controller.CancelDrag();
        }
    }

    void SurfaceTouchMove(object? sender, TouchEventArgs e)
    {
        e.Handled = true;
        var position = e.GetTouchPoint(Surface).Position;
        _touches[e.TouchDevice.Id] = position;
        if (e.TouchDevice.Id != _primaryTouch || _touchGesture || _longPressFired) return;
        if ((position - _touchStart).Length > HandleMetrics.Touch.DragThreshold) _longPressTimer.Stop();
        Controller.PointerMove(ToPoint(position), Modifiers(), PointerKind.Touch);
        if (Controller.WantsAutoscroll && !_autoscrollTimer.IsEnabled) _autoscrollTimer.Start();
    }

    void SurfaceTouchUp(object? sender, TouchEventArgs e)
    {
        e.Handled = true;
        var position = e.GetTouchPoint(Surface).Position;
        if (e.TouchDevice.Id == _primaryTouch && !_touchGesture && !_longPressFired)
        {
            _longPressTimer.Stop();
            _autoscrollTimer.Stop();
            Controller.PointerUp(ToPoint(position), Modifiers(), PointerKind.Touch);
        }
        EndTouch(e.TouchDevice);
    }

    void SurfaceLostTouchCapture(object? sender, TouchEventArgs e)
    {
        if (!_touches.ContainsKey(e.TouchDevice.Id)) return;
        if (e.TouchDevice.Id == _primaryTouch && Controller.IsTracking) Controller.CancelDrag();
        EndTouch(e.TouchDevice);
    }

    void EndTouch(TouchDevice device)
    {
        _touches.Remove(device.Id);
        if (device.Captured == Surface) Surface.ReleaseTouchCapture(device);
        if (_touches.Count > 0) return;
        _primaryTouch = null;
        _touchGesture = false;
        _longPressFired = false;
        _longPressTimer.Stop();
    }

    void SurfaceManipulationDelta(object? sender, ManipulationDeltaEventArgs e)
    {
        e.Handled = true;
        if (!_touchGesture || e.Manipulators.Count() < 2) return;
        var delta = e.DeltaManipulation;
        double scale = (delta.Scale.X + delta.Scale.Y) / 2;
        Controller.Pinch(ToPoint(e.ManipulationOrigin), scale, delta.Translation.X, delta.Translation.Y);
    }

    /// Press-and-hold with a finger opens the context menu, like a right-click.
    void FinishLongPress()
    {
        _longPressTimer.Stop();
        if (_primaryTouch is null || _touchGesture || _longPressFired || !_touches.TryGetValue(_primaryTouch.Value, out var position)) return;
        if ((position - _touchStart).Length > HandleMetrics.Touch.DragThreshold) return;
        _longPressFired = true;
        Controller.CancelDrag();
        ShowContextMenu(ToPoint(position), PointerKind.Touch);
    }

    // MARK: - Keyboard

    static CanvasKey? MapKey(Key key) => key switch
    {
        Key.Left => CanvasKey.Left,
        Key.Right => CanvasKey.Right,
        Key.Up => CanvasKey.Up,
        Key.Down => CanvasKey.Down,
        Key.Tab => CanvasKey.Tab,
        Key.Enter => CanvasKey.Enter,
        Key.Escape => CanvasKey.Escape,
        Key.Delete => CanvasKey.Delete,
        Key.Back => CanvasKey.Backspace,
        Key.PageUp => CanvasKey.PageUp,
        Key.PageDown => CanvasKey.PageDown,
        Key.Space => CanvasKey.Space,
        // + and − zoom the photo while adjusting it in a frame.
        Key.OemPlus or Key.Add => CanvasKey.Plus,
        Key.OemMinus or Key.Subtract => CanvasKey.Minus,
        _ => null,
    };

    static bool IsModifierKey(Key key) =>
        key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // Keys typed into the text editor (and anything already handled) aren't for the canvas.
        if (e.Handled || !ReferenceEquals(e.OriginalSource, this)) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (IsModifierKey(key))
        {
            Controller.ModifiersChanged(Modifiers());
            return;
        }
        if (MapKey(key) is { } canvasKey && Controller.KeyDown(canvasKey, Modifiers())) e.Handled = true;
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Handled || !ReferenceEquals(e.OriginalSource, this)) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (IsModifierKey(key))
        {
            Controller.ModifiersChanged(Modifiers());
            // Releasing Alt after an Alt-drag shouldn't open the menu bar.
            if (key is Key.LeftAlt or Key.RightAlt && _altUsedWithPointer)
            {
                _altUsedWithPointer = false;
                e.Handled = true;
            }
            return;
        }
        if (MapKey(key) is { } canvasKey && Controller.KeyUp(canvasKey, Modifiers())) e.Handled = true;
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        Controller.KeyUp(CanvasKey.Space, CanvasModifiers.None);
        _altUsedWithPointer = false;
    }

    // MARK: - Context menu

    void OpenContextMenu(object sender, ContextMenuEventArgs e)
    {
        // The text box being edited keeps its own menu (Cut, Copy, Paste).
        if (!ReferenceEquals(e.OriginalSource, Surface) && !ReferenceEquals(e.OriginalSource, this)) return;
        e.Handled = true;
        bool fromKeyboard = e.CursorLeft < 0 || e.CursorTop < 0;
        ShowContextMenu(fromKeyboard ? null : ToPoint(Mouse.GetPosition(Surface)), PointerKind.Mouse);
    }

    /// Opens the canvas menu at a view point, or (from the keyboard) over the selection.
    void ShowContextMenu(PointD? viewPoint, PointerKind kind)
    {
        FocusSelf();
        var items = Controller.ContextMenu(viewPoint, kind);
        _menu.Items.Clear();
        foreach (var item in items) _menu.Items.Add(CanvasMenuBuilder.Build(item, this));
        _menu.PlacementTarget = Surface;
        var anchor = viewPoint ?? (Model.SelectionBounds is { } bounds
            ? Controller.DesignToView(bounds.Center)
            : new PointD(Controller.Viewport.ViewSize.Width / 2, Controller.Viewport.ViewSize.Height / 2));
        _menu.Placement = PlacementMode.Relative;
        _menu.HorizontalOffset = anchor.X;
        _menu.VerticalOffset = anchor.Y;
        _menu.IsOpen = true;
    }

    // MARK: - Drag and drop

    void DragOverCanvas(object sender, DragEventArgs e)
    {
        var board = new DataObjectPasteboard(e.Data);
        if (!CanvasController.CanAcceptDrop(board))
        {
            // Not for the canvas (a .wheelhouse file): the window opens it.
            Controller.DropHighlight = false;
            return;
        }
        e.Effects = e.AllowedEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : e.AllowedEffects & (DragDropEffects.Move | DragDropEffects.Link);
        // Highlights the canvas, or the frame a photo would go into.
        Controller.DragOver(ToPoint(e.GetPosition(Surface)), board);
        e.Handled = true;
    }

    void DropOnCanvas(object sender, DragEventArgs e)
    {
        Controller.DropHighlight = false;
        var board = new DataObjectPasteboard(e.Data);
        if (!CanvasController.CanAcceptDrop(board)) return;
        e.Handled = true;
        Controller.Drop(ToPoint(e.GetPosition(Surface)), board);
        _window?.Activate();
        FocusCanvas();
    }
}

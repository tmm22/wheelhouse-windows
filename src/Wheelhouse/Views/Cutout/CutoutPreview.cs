using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Wheelhouse.Core;
using Wheelhouse.Editor;
using Wheelhouse.Imaging;

namespace Wheelhouse.Views.Cutout;

/// Shows the cut-out over a checkerboard (or the chosen backdrop) and handles brush strokes,
/// subject clicks and colour picking: the Windows counterpart of the Mac's CutoutCanvasView, plus
/// zoom and pan.
///
/// Layers, as <see cref="CutoutSession.RenderPreview"/> draws them: backdrop; with "Show removed
/// areas" the whole image faint with a red tint; then the image through the session's preview mask
/// (kept in a WriteableBitmap that brush dabs update in place, so painting stays fast at any size).
///
/// Mouse: click or drag to paint, Shift-click to paint a straight line from the last dab, click a
/// subject to include or exclude it, drag with the Select tool or the middle button to pan,
/// Ctrl+wheel to zoom. Keyboard (when focused): arrow keys move a brush cursor (Ctrl for fine
/// steps), Shift+arrows paint as they move, Space paints a dab (or picks the colour, or toggles the
/// subject) at the cursor; with the Select tool the arrow keys pan.
public sealed class CutoutPreview : FrameworkElement
{
    /// Space around the image when it fits the view (as on the Mac).
    const double Inset = 20;
    const double MaxZoom = 32;
    const double ZoomStep = 1.25;
    const double DragThreshold = 4;

    static readonly Brush RemovedTintBrush = Frozen(new SolidColorBrush(Color.FromArgb(
        (byte)Math.Round(CutoutSession.RemovedTintOpacity * 255), 255, 59, 48)));
    static readonly Pen OutlineLight = FrozenPen(Brushes.White, 2);
    static readonly Pen OutlineDark = FrozenPen(new SolidColorBrush(Color.FromArgb(178, 0, 0, 0)), 1);

    readonly CutoutSession _session;
    readonly BitmapSource? _image;
    readonly WriteableBitmap? _mask;
    readonly DrawingVisual _overlay = new();
    readonly VisualCollection _children;

    double _zoom = 1;
    Vector _pan;
    Point? _hover;
    Point? _keyboardPoint;
    bool _stroking;
    bool _keyboardStroke;
    PointD _lastPixel;
    PointD? _lastDab;
    bool _pressed;
    Point _pressPoint;
    bool _panning;
    MouseButton _gestureButton;
    Point _panStart;
    Vector _panOrigin;

    public CutoutPreview(CutoutSession session)
    {
        _session = session;
        _children = new VisualCollection(this) { _overlay };
        Focusable = true;
        FocusVisualStyle = null; // drawn by the overlay, inside the view
        ClipToBounds = true;
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        AutomationProperties.SetName(this, "Cut-out preview");
        AutomationProperties.SetHelpText(this,
            "Arrow keys move the brush, Shift with arrow keys paints, Space paints or picks at the brush. Ctrl+Plus and Ctrl+Minus zoom.");
        SetBinding(AutomationProperties.ItemStatusProperty, new Binding(nameof(CutoutSession.KeptText)) { Source = session });
        if (session.Image is { } image)
        {
            _image = BitmapConversion.ToBitmapSource(image);
            _mask = new WriteableBitmap(session.WorkingWidth, session.WorkingHeight, 96, 96, PixelFormats.Pbgra32, null);
            UpdateMask(null);
        }
        session.PreviewChanged += PreviewChanged;
        session.PropertyChanged += SessionChanged;
        SizeChanged += (_, _) =>
        {
            ClampPan();
            InvalidateVisual();
            RenderOverlay();
            ZoomChanged?.Invoke(this, EventArgs.Empty);
        };
    }

    /// Stops listening to the session (call when the studio closes).
    public void Detach()
    {
        _session.PreviewChanged -= PreviewChanged;
        _session.PropertyChanged -= SessionChanged;
    }

    /// Raised when the zoom changes (for the zoom label).
    public event EventHandler? ZoomChanged;

    // MARK: - Geometry

    /// Where the whole image fits the view, centred.
    Rect FitRect
    {
        get
        {
            double w = _session.WorkingWidth, h = _session.WorkingHeight;
            double areaW = ActualWidth - 2 * Inset, areaH = ActualHeight - 2 * Inset;
            if (_image is null || areaW <= 0 || areaH <= 0) return Rect.Empty;
            double scale = Math.Min(areaW / w, areaH / h);
            return new Rect((ActualWidth - w * scale) / 2, (ActualHeight - h * scale) / 2, w * scale, h * scale);
        }
    }

    /// Where the image is drawn, after zoom and pan (whole device-independent pixels).
    Rect ImageRect
    {
        get
        {
            var fit = FitRect;
            if (fit.IsEmpty) return Rect.Empty;
            double w = fit.Width * _zoom, h = fit.Height * _zoom;
            double x = ActualWidth / 2 - w / 2 + _pan.X, y = ActualHeight / 2 - h / 2 + _pan.Y;
            return new Rect(Math.Round(x), Math.Round(y), Math.Max(1, Math.Round(w)), Math.Max(1, Math.Round(h)));
        }
    }

    double PixelsPerDip => ImageRect is { IsEmpty: false } rect ? _session.WorkingWidth / rect.Width : 1;

    PointD PixelAt(Point p)
    {
        var rect = ImageRect;
        double s = PixelsPerDip;
        return new PointD((p.X - rect.X) * s, (p.Y - rect.Y) * s);
    }

    /// The brush radius in image pixels: the brush keeps its size on screen at every zoom.
    double BrushRadius => _session.BrushSize / 2 * PixelsPerDip;

    bool BrushActive => _session.Brush != CutoutBrush.Off && !_session.IsPickingColor;

    // MARK: - Zoom and pan

    /// "Fit (48%)" or "200%" (image pixels to screen pixels).
    public string ZoomText
    {
        get
        {
            var rect = ImageRect;
            double dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            int percent = rect.IsEmpty ? 100 : (int)Math.Round(rect.Width * dpiScale / _session.WorkingWidth * 100);
            return _zoom <= 1 ? $"Fit ({percent}%)" : $"{percent}%";
        }
    }

    public bool CanZoomIn => _zoom < MaxZoom;
    public bool CanZoomOut => _zoom > 1;

    public void ZoomIn() => ZoomAround(_zoom * ZoomStep, ViewCentre);
    public void ZoomOut() => ZoomAround(_zoom / ZoomStep, ViewCentre);
    public void ZoomToFit() => ZoomAround(1, ViewCentre);

    /// One image pixel per screen pixel.
    public void ZoomToActualPixels()
    {
        var fit = FitRect;
        if (fit.IsEmpty) return;
        double dpiScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        ZoomAround(_session.WorkingWidth / dpiScale / fit.Width, ViewCentre);
    }

    Point ViewCentre => new(ActualWidth / 2, ActualHeight / 2);

    /// Zooms keeping the image point under <paramref name="anchor"/> where it is.
    void ZoomAround(double zoom, Point anchor)
    {
        var fit = FitRect;
        if (fit.IsEmpty) return;
        zoom = Math.Clamp(zoom, 1, MaxZoom);
        var before = ImageRect;
        double fx = (anchor.X - before.X) / before.Width, fy = (anchor.Y - before.Y) / before.Height;
        _zoom = zoom;
        double w = fit.Width * zoom, h = fit.Height * zoom;
        _pan = new Vector(anchor.X - fx * w - (ActualWidth / 2 - w / 2), anchor.Y - fy * h - (ActualHeight / 2 - h / 2));
        ClampPan();
        if (_keyboardPoint is { } p) _keyboardPoint = Clamp(p);
        InvalidateVisual();
        RenderOverlay();
        ZoomChanged?.Invoke(this, EventArgs.Empty);
    }

    void PanBy(Vector delta)
    {
        _pan += delta;
        ClampPan();
        InvalidateVisual();
        RenderOverlay();
    }

    /// Keeps a zoomed image covering the view, and a fitting one centred.
    void ClampPan()
    {
        var fit = FitRect;
        if (fit.IsEmpty)
        {
            _pan = default;
            return;
        }
        double w = fit.Width * _zoom, h = fit.Height * _zoom;
        double maxX = Math.Max(0, (w - (ActualWidth - 2 * Inset)) / 2), maxY = Math.Max(0, (h - (ActualHeight - 2 * Inset)) / 2);
        _pan = new Vector(Math.Clamp(_pan.X, -maxX, maxX), Math.Clamp(_pan.Y, -maxY, maxY));
    }

    // MARK: - Drawing

    protected override int VisualChildrenCount => _children.Count;
    protected override Visual GetVisualChild(int index) => _children[index];

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // the whole view takes clicks
        if (_image is null || _mask is null) return;
        var rect = ImageRect;
        if (rect.IsEmpty) return;
        DrawBackdrop(dc, rect);
        if (_session.ShowOriginal || _session.PreviewMask is null)
        {
            dc.DrawImage(_image, rect);
            return;
        }
        if (_session.ShowRemoved)
        {
            dc.PushOpacity(CutoutSession.RemovedImageOpacity);
            dc.DrawImage(_image, rect);
            dc.Pop();
            dc.DrawRectangle(RemovedTintBrush, null, rect);
        }
        var maskBrush = new ImageBrush(_mask) { Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute, Viewport = rect };
        // Linear keeps brush dabs quick on large images (high quality would rebuild a scaled copy of the mask each time).
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(maskBrush, BitmapScalingMode.Linear);
        dc.PushOpacityMask(maskBrush);
        dc.DrawImage(_image, rect);
        dc.Pop();
    }

    void DrawBackdrop(DrawingContext dc, Rect rect)
    {
        if (_session.Backdrop.Color() is { } color)
        {
            dc.DrawRectangle(ColorBrushConverter.ToBrush(color), null, rect);
            return;
        }
        // 10-pixel squares, white and light grey, starting grey at the image's top-left.
        const double cell = 10;
        var light = ColorBrushConverter.ToBrush(CutoutSession.CheckerLight);
        var dark = ColorBrushConverter.ToBrush(CutoutSession.CheckerDark);
        var tile = new DrawingGroup();
        tile.Children.Add(new GeometryDrawing(light, null, new RectangleGeometry(new Rect(0, 0, cell * 2, cell * 2))));
        tile.Children.Add(new GeometryDrawing(dark, null, new RectangleGeometry(new Rect(0, 0, cell, cell))));
        tile.Children.Add(new GeometryDrawing(dark, null, new RectangleGeometry(new Rect(cell, cell, cell, cell))));
        var brush = new DrawingBrush(tile)
        {
            TileMode = TileMode.Tile,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(rect.X, rect.Y, cell * 2, cell * 2),
            Stretch = Stretch.None,
        };
        brush.Freeze();
        dc.DrawRectangle(brush, null, rect);
    }

    /// Brush outline, keyboard cursor and focus ring (redrawn on every mouse move without redrawing the image).
    void RenderOverlay()
    {
        using var dc = _overlay.RenderOpen();
        if (IsKeyboardFocused)
        {
            var ring = TryFindResource("FocusStrokeColorOuterBrush") as Brush ?? SystemColors.HighlightBrush;
            dc.DrawRectangle(null, new Pen(ring, 2), new Rect(1, 1, Math.Max(0, ActualWidth - 2), Math.Max(0, ActualHeight - 2)));
        }
        if (_image is null || (_keyboardPoint ?? _hover) is not { } p || !ImageRect.Contains(p)) return;
        if (BrushActive)
        {
            double r = _session.BrushSize / 2;
            dc.DrawEllipse(null, OutlineLight, p, r, r);
            dc.DrawEllipse(null, OutlineDark, p, r, r);
        }
        else if (_keyboardPoint is not null)
        {
            // Crosshair for picking or choosing subjects with the keyboard.
            foreach (var pen in new[] { OutlineLight, OutlineDark })
            {
                dc.DrawLine(pen, new Point(p.X - 10, p.Y), new Point(p.X + 10, p.Y));
                dc.DrawLine(pen, new Point(p.X, p.Y - 10), new Point(p.X, p.Y + 10));
            }
        }
    }

    void PreviewChanged(object? sender, CutoutPreviewChangedEventArgs e)
    {
        UpdateMask(e.Region);
        if (e.Region is null) InvalidateVisual(); // a brush dab only changes the mask bitmap, which redraws by itself
    }

    void SessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CutoutSession.Brush):
            case nameof(CutoutSession.BrushSize):
            case nameof(CutoutSession.IsPickingColor):
            case nameof(CutoutSession.Mode):
            case nameof(CutoutSession.Analysis):
                RenderOverlay();
                Mouse.UpdateCursor();
                break;
        }
    }

    /// Copies the session's preview mask (all of it, or one region) into the mask bitmap as alpha.
    unsafe void UpdateMask(MaskRegion? region)
    {
        if (_mask is null || _session.PreviewMask is not { } mask || mask.Width != _mask.PixelWidth || mask.Height != _mask.PixelHeight) return;
        var r = region ?? new MaskRegion(0, 0, mask.Width, mask.Height);
        int x0 = Math.Max(0, r.X), y0 = Math.Max(0, r.Y), x1 = Math.Min(mask.Width, r.Right), y1 = Math.Min(mask.Height, r.Bottom);
        if (x0 >= x1 || y0 >= y1) return;
        _mask.Lock();
        try
        {
            nint back = _mask.BackBuffer;
            int stride = _mask.BackBufferStride, width = mask.Width;
            var pixels = mask.Pixels;
            void Row(int y)
            {
                uint* row = (uint*)(back + (nint)y * stride);
                int source = y * width;
                // Premultiplied white with the mask value as alpha.
                for (int x = x0; x < x1; x++) row[x] = pixels[source + x] * 0x01010101u;
            }
            if ((long)(x1 - x0) * (y1 - y0) > 200_000) Parallel.For(y0, y1, Row);
            else for (int y = y0; y < y1; y++) Row(y);
            _mask.AddDirtyRect(new Int32Rect(x0, y0, x1 - x0, y1 - y0));
        }
        finally
        {
            _mask.Unlock();
        }
    }

    // MARK: - Mouse

    protected override void OnQueryCursor(QueryCursorEventArgs e)
    {
        var p = e.GetPosition(this);
        var rect = ImageRect;
        e.Cursor = _panning ? Cursors.SizeAll
            : rect.IsEmpty || !rect.Contains(p) ? Cursors.Arrow
            : _session.IsPickingColor || _session.Brush != CutoutBrush.Off ? Cursors.Cross
            : _session.Mode == CutoutMode.Subject && _session.Analysis is not null ? Cursors.Hand
            : Cursors.Arrow;
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        var p = e.GetPosition(this);
        _keyboardPoint = null;
        if (_stroking || _pressed || _panning) return; // another button is already dragging
        _gestureButton = e.ChangedButton;
        if (e.ChangedButton == MouseButton.Middle)
        {
            StartPan(p);
            e.Handled = true;
            return;
        }
        if (e.ChangedButton != MouseButton.Left || _image is null) return;
        e.Handled = true;
        var rect = ImageRect;
        rect.Inflate(_session.BrushSize, _session.BrushSize);
        if (!rect.Contains(p))
        {
            BeginPress(p);
            return;
        }
        var pixel = PixelAt(p);
        if (BrushActive && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && _lastDab is { } last)
        {
            // Straight line from the last dab: painting without dragging.
            _session.Paint(last, pixel, BrushRadius);
            _session.FinishStroke();
            _lastDab = pixel;
            return;
        }
        if (_session.IsPickingColor || BrushActive)
        {
            if (_session.Click(pixel, BrushRadius) == CutoutClickResult.Painted)
            {
                _stroking = true;
                _lastPixel = pixel;
                _lastDab = pixel;
                CaptureMouse();
            }
            return;
        }
        // Select tool: a click picks a subject (on release), a drag pans.
        BeginPress(p);
    }

    void BeginPress(Point p)
    {
        _pressed = true;
        _pressPoint = p;
        CaptureMouse();
    }

    void StartPan(Point p)
    {
        _panning = true;
        _panStart = p;
        _panOrigin = _pan;
        CaptureMouse();
        Mouse.UpdateCursor();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        _hover = p;
        _keyboardPoint = null;
        if (_stroking)
        {
            var pixel = PixelAt(p);
            _session.Paint(_lastPixel, pixel, BrushRadius);
            _lastPixel = pixel;
            _lastDab = pixel;
        }
        else if (_panning)
        {
            _pan = _panOrigin + (p - _panStart);
            ClampPan();
            InvalidateVisual();
        }
        else if (_pressed && (p - _pressPoint).Length > DragThreshold)
        {
            _pressed = false;
            StartPan(_pressPoint);
            _pan = _panOrigin + (p - _panStart);
            ClampPan();
            InvalidateVisual();
        }
        RenderOverlay();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton != _gestureButton) return; // only the button that started the gesture ends it
        if (_pressed && e.ChangedButton == MouseButton.Left && ImageRect.Contains(e.GetPosition(this)))
        {
            _session.Click(PixelAt(e.GetPosition(this)), BrushRadius);
        }
        EndGesture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        EndGesture();
    }

    void EndGesture()
    {
        bool stroking = _stroking;
        _stroking = false;
        _pressed = false;
        _panning = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (stroking) _session.FinishStroke();
        Mouse.UpdateCursor();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null;
        RenderOverlay();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var modifiers = Keyboard.Modifiers;
        if (modifiers.HasFlag(ModifierKeys.Control)) ZoomAround(_zoom * Math.Pow(ZoomStep, e.Delta / 120.0), e.GetPosition(this));
        else if (modifiers.HasFlag(ModifierKeys.Shift)) PanBy(new Vector(e.Delta / 2.0, 0));
        else PanBy(new Vector(0, e.Delta / 2.0));
        e.Handled = true;
    }

    // MARK: - Keyboard

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        RenderOverlay();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        FinishKeyboardStroke();
        RenderOverlay();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_image is null) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        Vector? direction = key switch
        {
            Key.Left => new Vector(-1, 0),
            Key.Right => new Vector(1, 0),
            Key.Up => new Vector(0, -1),
            Key.Down => new Vector(0, 1),
            _ => null,
        };
        bool cursorMode = BrushActive || _session.IsPickingColor || _keyboardPoint is not null;
        if (direction is { } d)
        {
            if (!cursorMode)
            {
                PanBy(-d * 40);
                e.Handled = true;
                return;
            }
            var start = _keyboardPoint ?? _hover ?? CentreOfVisibleImage();
            double step = modifiers.HasFlag(ModifierKeys.Control) ? 1 : Math.Max(4, _session.BrushSize / 2);
            var next = Clamp(start + d * step);
            if (BrushActive && modifiers.HasFlag(ModifierKeys.Shift))
            {
                // Shift+arrows paint as the brush moves; letting go of Shift ends the stroke.
                _session.Paint(PixelAt(start), PixelAt(next), BrushRadius);
                _keyboardStroke = true;
                _lastDab = PixelAt(next);
            }
            _keyboardPoint = next;
            KeepVisible(next);
            RenderOverlay();
            e.Handled = true;
            return;
        }
        if (key == Key.Space && modifiers == ModifierKeys.None)
        {
            var point = _keyboardPoint ?? _hover ?? CentreOfVisibleImage();
            _keyboardPoint = point;
            var pixel = PixelAt(point);
            if (_session.Click(pixel, BrushRadius) == CutoutClickResult.Painted)
            {
                _session.FinishStroke();
                _lastDab = pixel;
            }
            RenderOverlay();
            e.Handled = true;
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key is Key.LeftShift or Key.RightShift) FinishKeyboardStroke();
    }

    void FinishKeyboardStroke()
    {
        if (!_keyboardStroke) return;
        _keyboardStroke = false;
        _session.FinishStroke();
    }

    Point CentreOfVisibleImage()
    {
        var visible = Rect.Intersect(ImageRect, new Rect(RenderSize));
        return visible.IsEmpty ? ViewCentre : new Point(visible.X + visible.Width / 2, visible.Y + visible.Height / 2);
    }

    Point Clamp(Point p)
    {
        var rect = Rect.Intersect(ImageRect, new Rect(RenderSize));
        if (rect.IsEmpty) return p;
        return new Point(Math.Clamp(p.X, rect.Left, rect.Right - 1), Math.Clamp(p.Y, rect.Top, rect.Bottom - 1));
    }

    /// Pans so the keyboard cursor stays inside the view when zoomed in.
    void KeepVisible(Point p)
    {
        const double margin = 30;
        double dx = p.X < margin ? margin - p.X : p.X > ActualWidth - margin ? ActualWidth - margin - p.X : 0;
        double dy = p.Y < margin ? margin - p.Y : p.Y > ActualHeight - margin ? ActualHeight - margin - p.Y : 0;
        if (dx == 0 && dy == 0) return;
        var before = _pan;
        PanBy(new Vector(dx, dy));
        if (_keyboardPoint is { } k) _keyboardPoint = k + (_pan - before);
    }

    // MARK: - Accessibility

    protected override AutomationPeer OnCreateAutomationPeer() => new PreviewAutomationPeer(this);

    /// Narrator reads the preview as an image ("Cut-out preview"), like the Mac's VoiceOver label.
    sealed class PreviewAutomationPeer(CutoutPreview owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
        protected override string GetClassNameCore() => nameof(CutoutPreview);
        protected override bool IsKeyboardFocusableCore() => true;
    }

    static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    static Pen FrozenPen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }
}

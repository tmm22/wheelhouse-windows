using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// The part of the design the canvas shows: magnification and scroll position, and the mapping
/// between view coordinates (device-independent pixels from the canvas's top-left corner) and
/// design coordinates. It replaces the Mac's NSScrollView + centring clip view:
///
/// - The scrollable area is the artboard plus a margin on every side (the Mac canvas view's frame),
///   so elements can be dragged partly off the artboard and handles stay reachable.
/// - When that area is smaller than the view it is centred instead of pinned to the corner.
/// - View = (design − <see cref="Origin"/>) × <see cref="Zoom"/>; the device-pixel scale only
///   matters for drawing.
public sealed class CanvasViewport
{
    /// Zoom In / Zoom Out steps (the Mac's).
    public static readonly IReadOnlyList<double> ZoomLevels = [0.1, 0.25, 0.33, 0.5, 0.67, 0.75, 1, 1.5, 2, 3, 4, 6, 8];
    public const double MinZoom = 0.05;
    public const double MaxZoom = 16;
    /// Space kept around the artboard by Zoom to Fit, on screen.
    public const double FitScreenPadding = 24;

    SizeD _designSize;
    SizeD _viewSize;
    double _zoom = 1;
    PointD _origin;
    double _deviceScale = 1;
    bool _fitPending = true;

    public CanvasViewport(SizeD designSize)
    {
        _designSize = designSize;
        _origin = new PointD(-Margin, -Margin);
    }

    /// Raised after any change to zoom, scroll position, view size, device scale or design size.
    public event EventHandler? Changed;

    /// Size of the artboard (the design's size).
    public SizeD DesignSize => _designSize;

    /// Size of the view in device-independent pixels.
    public SizeD ViewSize => _viewSize;

    /// Magnification: view units per design unit (1 = 100%).
    public double Zoom => _zoom;

    /// Design point shown at the view's top-left corner.
    public PointD Origin => _origin;

    /// Device pixels per view unit (1.5 at 150% display scaling). Only drawing uses it.
    public double DeviceScale
    {
        get => _deviceScale;
        set
        {
            double scale = double.IsFinite(value) && value > 0 ? value : 1;
            if (scale == _deviceScale) return;
            _deviceScale = scale;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// Space around the artboard that can be scrolled to, in design units (the Mac's margin).
    public double Margin => Math.Max(320, Math.Max(_designSize.Width, _designSize.Height) * 0.6);

    /// The whole scrollable area in design coordinates: the artboard plus <see cref="Margin"/>.
    public RectD ContentBounds
    {
        get
        {
            double m = Margin;
            return new RectD(-m, -m, _designSize.Width + m * 2, _designSize.Height + m * 2);
        }
    }

    /// One view unit (DIP) in design units: line widths and tolerances that should look the same at every zoom.
    public double OnePixel => 1 / Math.Max(_zoom, 0.01);

    /// The part of the design currently in view.
    public RectD VisibleRect => new(_origin.X, _origin.Y, _viewSize.Width / _zoom, _viewSize.Height / _zoom);

    // MARK: - Coordinates

    public PointD ToDesign(PointD viewPoint) => new(viewPoint.X / _zoom + _origin.X, viewPoint.Y / _zoom + _origin.Y);

    public PointD ToView(PointD designPoint) => new((designPoint.X - _origin.X) * _zoom, (designPoint.Y - _origin.Y) * _zoom);

    public RectD ToView(RectD designRect) =>
        designRect.IsNull ? designRect
            : new RectD((designRect.MinX - _origin.X) * _zoom, (designRect.MinY - _origin.Y) * _zoom,
                        Math.Abs(designRect.Width) * _zoom, Math.Abs(designRect.Height) * _zoom);

    public RectD ToDesign(RectD viewRect) =>
        viewRect.IsNull ? viewRect
            : new RectD(viewRect.MinX / _zoom + _origin.X, viewRect.MinY / _zoom + _origin.Y,
                        Math.Abs(viewRect.Width) / _zoom, Math.Abs(viewRect.Height) / _zoom);

    /// Design → view mapping as a transform.
    public AffineD DesignToView => AffineD.Scale(_zoom, _zoom).Translated(-_origin.X, -_origin.Y);

    /// Design → device pixels (what the painter draws the design with).
    public AffineD DesignToDevice => AffineD.Scale(_zoom * _deviceScale, _zoom * _deviceScale).Translated(-_origin.X, -_origin.Y);

    // MARK: - Size changes

    /// The view was laid out at a new size. The design point at the centre stays put. The first
    /// time the view is big enough (wider than 100), the artboard is zoomed to fit, as on the Mac.
    public void SetViewSize(SizeD size)
    {
        var clean = new SizeD(Math.Max(0, size.Width), Math.Max(0, size.Height));
        if (clean == _viewSize) return;
        var center = VisibleRect.Center;
        bool hadSize = _viewSize.Width > 0 && _viewSize.Height > 0;
        _viewSize = clean;
        if (_fitPending && clean.Width > 100 && clean.Height > 0)
        {
            ZoomToFit();
            return;
        }
        if (hadSize) _origin = new PointD(center.X - clean.Width / _zoom / 2, center.Y - clean.Height / _zoom / 2);
        Clamp();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// The artboard changed size: the scrollable area follows, keeping the magnification.
    public void SetDesignSize(SizeD size)
    {
        if (size == _designSize) return;
        _designSize = size;
        Clamp();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // MARK: - Scrolling

    /// Scrolls by a distance in view units (positive moves the view right/down over the design).
    public void ScrollBy(double dx, double dy)
    {
        if (dx == 0 && dy == 0) return;
        SetOrigin(new PointD(_origin.X + dx / _zoom, _origin.Y + dy / _zoom));
    }

    /// Shows <paramref name="origin"/> (a design point) at the view's top-left, within the scrollable area.
    public void SetOrigin(PointD origin)
    {
        var previous = _origin;
        _origin = origin;
        Clamp();
        if (_origin != previous) Changed?.Invoke(this, EventArgs.Empty);
    }

    /// Scrolls as little as possible so that <paramref name="designRect"/> is in view (the Mac's scrollToVisible).
    public void ScrollToVisible(RectD designRect)
    {
        if (designRect.IsNull) return;
        var visible = VisibleRect;
        double x = _origin.X, y = _origin.Y;
        if (designRect.Width > visible.Width) x = designRect.MidX - visible.Width / 2;
        else if (designRect.MinX < visible.MinX) x = designRect.MinX;
        else if (designRect.MaxX > visible.MaxX) x = designRect.MaxX - visible.Width;
        if (designRect.Height > visible.Height) y = designRect.MidY - visible.Height / 2;
        else if (designRect.MinY < visible.MinY) y = designRect.MinY;
        else if (designRect.MaxY > visible.MaxY) y = designRect.MaxY - visible.Height;
        SetOrigin(new PointD(x, y));
    }

    // Scroll bars work in view units: extent = scrollable area at the current zoom.

    public double HorizontalExtent => ContentBounds.Width * _zoom;
    public double VerticalExtent => ContentBounds.Height * _zoom;
    public double HorizontalOffset => Math.Max(0, (_origin.X - ContentBounds.MinX) * _zoom);
    public double VerticalOffset => Math.Max(0, (_origin.Y - ContentBounds.MinY) * _zoom);
    public bool CanScrollHorizontally => HorizontalExtent > _viewSize.Width + 0.5;
    public bool CanScrollVertically => VerticalExtent > _viewSize.Height + 0.5;

    public void SetHorizontalOffset(double offset) => SetOrigin(new PointD(ContentBounds.MinX + offset / _zoom, _origin.Y));
    public void SetVerticalOffset(double offset) => SetOrigin(new PointD(_origin.X, ContentBounds.MinY + offset / _zoom));

    // MARK: - Zooming

    /// Zooms to <paramref name="zoom"/> keeping the design point under <paramref name="viewAnchor"/>
    /// in place (Ctrl+wheel and pinching zoom at the pointer).
    public void ZoomAt(double zoom, PointD viewAnchor)
    {
        double next = Math.Clamp(double.IsFinite(zoom) ? zoom : _zoom, MinZoom, MaxZoom);
        var anchor = ToDesign(viewAnchor);
        _fitPending = false;
        if (next == _zoom) return;
        _zoom = next;
        _origin = new PointD(anchor.X - viewAnchor.X / _zoom, anchor.Y - viewAnchor.Y / _zoom);
        Clamp();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// Zooms to a level keeping the centre of the view in place (View ▸ Actual Size, the zoom menu).
    public void ZoomTo(double zoom) => ZoomAt(zoom, new PointD(_viewSize.Width / 2, _viewSize.Height / 2));

    /// Next or previous step of <see cref="ZoomLevels"/>. False when already at the end.
    public bool StepZoom(bool up)
    {
        double? next = up ? ZoomLevels.Cast<double?>().FirstOrDefault(l => l > _zoom + 0.001)
                          : ZoomLevels.Cast<double?>().LastOrDefault(l => l < _zoom - 0.001);
        if (next is not { } level) return false;
        ZoomTo(level);
        return true;
    }

    /// Shows the whole artboard centred, with 6% of its longer side plus <see cref="FitScreenPadding"/>
    /// on screen around it (the Mac's padding). Before the view has a size this happens as soon as it gets one.
    public void ZoomToFit()
    {
        if (_viewSize.Width <= 0 || _viewSize.Height <= 0)
        {
            _fitPending = true;
            return;
        }
        _fitPending = false;
        double pad = Math.Max(_designSize.Width, _designSize.Height) * 0.06;
        double availableW = Math.Max(1, _viewSize.Width - FitScreenPadding * 2);
        double availableH = Math.Max(1, _viewSize.Height - FitScreenPadding * 2);
        double zoom = Math.Min(availableW / Math.Max(1, _designSize.Width + pad * 2), availableH / Math.Max(1, _designSize.Height + pad * 2));
        _zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        _origin = new PointD(_designSize.Width / 2 - _viewSize.Width / _zoom / 2, _designSize.Height / 2 - _viewSize.Height / _zoom / 2);
        Clamp();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// Keeps the visible area inside the scrollable area, centring it on an axis where the
    /// scrollable area is smaller than the view (the Mac's CenteringClipView).
    void Clamp()
    {
        var content = ContentBounds;
        double visibleW = _viewSize.Width / _zoom, visibleH = _viewSize.Height / _zoom;
        double x = _origin.X, y = _origin.Y;
        x = visibleW >= content.Width ? content.MidX - visibleW / 2 : Math.Clamp(x, content.MinX, content.MaxX - visibleW);
        y = visibleH >= content.Height ? content.MidY - visibleH / 2 : Math.Clamp(y, content.MinY, content.MaxY - visibleH);
        _origin = new PointD(x, y);
    }
}

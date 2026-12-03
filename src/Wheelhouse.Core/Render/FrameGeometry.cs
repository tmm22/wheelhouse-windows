using SkiaSharp;

namespace Wheelhouse.Core;

/// The shapes of frames, worked out in a frame's own box (origin top-left, y down), with the Mac's
/// numbers step for step (FrameGeometry.swift), so a design looks the same on both. Paths are built
/// segment for segment as Core Graphics builds them (arcs as cubic Béziers of at most 90°), so
/// dashed borders start in the same place and exported SVG paths match.
///
/// Layouts are cached and shared: callers must not change or dispose the paths they hold.
public static class FrameGeometry
{
    /// Everything needed to draw a frame of one size.
    public sealed class Layout
    {
        internal Layout(SKPath outline, SKPath window, RectD windowBox, SKPath? mat, SKPath? liner, RectD? captionBox,
                        IReadOnlyList<Detail> details, SKPath? border)
        {
            Outline = outline;
            Window = window;
            WindowBox = windowBox;
            Mat = mat;
            Liner = liner;
            CaptionBox = captionBox;
            Details = details;
            Border = border;
            // Worked out once: reading a shared path's bounds for the first time isn't thread-safe.
            WindowFillRect = windowBox.Union(Tight(window));
            var bounds = Tight(outline);
            if (border is not null) bounds = bounds.Union(Tight(border));
            foreach (var detail in details) bounds = bounds.Union(Tight(detail.Path));
            VisualBounds = bounds;
            foreach (var path in new[] { mat, liner }) if (path is not null) _ = path.Bounds;
            _ = outline.Bounds;
            _ = window.Bounds;
        }

        /// The frame's own outline (what a border follows and a cut line traces).
        public SKPath Outline { get; }
        /// Where the photo shows.
        public SKPath Window { get; }
        /// The box the photo is fitted to.
        public RectD WindowBox { get; }
        /// The mat (the outline minus the window, and any holes), when there is one.
        public SKPath? Mat { get; }
        /// The inner mat's band around the window.
        public SKPath? Liner { get; }
        /// The band a caption sits in.
        public RectD? CaptionBox { get; }
        /// Small details drawn on top: a camera, browser buttons, photo corners, tape…
        public IReadOnlyList<Detail> Details { get; }
        /// The border, ready to fill.
        public SKPath? Border { get; }
        /// What the colour behind the photo fills: the window box and the window's own bounds.
        public RectD WindowFillRect { get; }
        /// Everything the frame draws, in its local box: the outline, an outside border and details
        /// such as tape that reach past the frame's edges.
        public RectD VisualBounds { get; }

        static RectD Tight(SKPath path) => path.IsEmpty ? RectD.Null : path.TightBounds.ToRectD();
    }

    public sealed record Detail(SKPath Path, RGBAColor Color);

    // MARK: - Layout

    /// The frame's layout at <paramref name="size"/>, cached (frames are drawn often and some shapes
    /// are costly). The cache compares the settings by value.
    public static Layout LayoutFor(FrameContent frame, SizeD size)
    {
        var key = new LayoutKey(frame.Shape.Copy(), frame.Mat?.Copy(), frame.Border?.Copy(), frame.Accent?.Copy(), size.Width, size.Height);
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var cached)) return cached;
        }
        var layout = MakeLayout(frame, size);
        lock (Cache)
        {
            if (Cache.Count > 300) Cache.Clear();
            Cache[key] = layout;
        }
        return layout;
    }

    static Layout MakeLayout(FrameContent frame, SizeD size)
    {
        var box = new RectD(0, 0, Math.Max(size.Width, 0.01), Math.Max(size.Height, 0.01));
        var shape = frame.Shape;
        SKPath outline, window;
        RectD windowBox;
        SKPath? matPath = null, liner = null;
        RectD? captionBox = null;
        var details = new List<Detail>();
        if (shape.Kind.IsDevice())
        {
            (outline, window, windowBox, matPath) = DeviceLayout(shape, frame.Mat, box, details);
        }
        else
        {
            outline = Outline(shape.Kind == FrameShapeKind.Panes && frame.Mat is not null
                ? new FrameShape(FrameShapeKind.Rectangle, roundness: shape.Roundness) : shape, box);
            window = outline;
            windowBox = box;
            if (frame.Mat is { } mat)
            {
                double s = Math.Min(box.Width, box.Height);
                double m = mat.Margin / 100 * s, b = mat.Bottom / 100 * s;
                windowBox = new RectD(m, m, Math.Max(1, box.Width - 2 * m), Math.Max(1, box.Height - 2 * m - b));
                window = Outline(mat.Window ?? shape, windowBox);
                matPath = Subtract(outline, window);
                if (mat.Liner is not null)
                {
                    double width = Math.Max(0.5, s * 0.015);
                    using var band = Stroked(window, width * 2, SKStrokeCap.Round, SKStrokeJoin.Round, 10);
                    using var outer = Subtract(band, window);
                    liner = Intersect(outer, outline);
                }
                if (b > 0)
                {
                    captionBox = new RectD(m, windowBox.MaxY, windowBox.Width, Math.Max(1, box.Height - windowBox.MaxY - m * 0.5));
                }
            }
        }
        if (frame.Accent is { } accent) details.AddRange(AccentDetails(accent, box));
        SKPath? border = frame.Border is { Width: > 0 } frameBorder ? BorderPath(frameBorder, outline) : null;
        return new Layout(outline, window, windowBox, matPath, liner, captionBox, details, border);
    }

    // MARK: - Photo placement

    /// Where the photo goes (its whole shown rectangle), fitted to <paramref name="box"/> with its
    /// zoom and focus. A photo bigger than the box never leaves a gap; a smaller one stays inside the box.
    public static RectD PhotoRect(FramePhoto photo, RectD box)
    {
        var size = photo.ShownSize;
        if (!(size.Width > 0 && size.Height > 0 && box.Width > 0 && box.Height > 0)) return box;
        double sx = box.Width / size.Width, sy = box.Height / size.Height;
        double scale = (photo.Fit == FramePhotoFit.Fill ? Math.Max(sx, sy) : Math.Min(sx, sy)) * photo.Zoom;
        double w = size.Width * scale, h = size.Height * scale;
        double x = ClampAxis(box.MidX - photo.FocusX * w, w, box.MinX, box.MaxX);
        double y = ClampAxis(box.MidY - photo.FocusY * h, h, box.MinY, box.MaxY);
        return new RectD(x, y, w, h);
    }

    /// The zoom and focus that put the photo at <paramref name="rect"/> (the inverse of <see cref="PhotoRect"/>).
    public static FramePhoto Placing(FramePhoto photo, RectD rect, RectD box)
    {
        var size = photo.ShownSize;
        if (!(size.Width > 0 && size.Height > 0 && box.Width > 0 && box.Height > 0 && rect.Width > 0 && rect.Height > 0)) return photo;
        double sx = box.Width / size.Width, sy = box.Height / size.Height;
        double baseScale = photo.Fit == FramePhotoFit.Fill ? Math.Max(sx, sy) : Math.Min(sx, sy);
        var result = photo.Copy();
        result.Zoom = Math.Clamp(rect.Width / (size.Width * baseScale), FramePhoto.MinZoom, FramePhoto.MaxZoom);
        var placed = PhotoRect(new FramePhoto(photo.AssetId, photo.PixelSize, fit: photo.Fit, zoom: result.Zoom,
                                              quarterTurns: photo.QuarterTurns), box);
        result.FocusX = Math.Clamp((box.MidX - rect.MinX) / placed.Width, 0, 1);
        result.FocusY = Math.Clamp((box.MidY - rect.MinY) / placed.Height, 0, 1);
        return result;
    }

    /// The part of the photo that shows in <paramref name="box"/>, in unit coordinates of the photo as shown.
    public static RectD VisiblePart(FramePhoto photo, RectD box)
    {
        var rect = PhotoRect(photo, box);
        var shown = rect.Intersection(box);
        if (shown.IsNull || !(rect.Width > 0) || !(rect.Height > 0)) return RectD.Unit;
        return new RectD((shown.MinX - rect.MinX) / rect.Width, (shown.MinY - rect.MinY) / rect.Height,
                         shown.Width / rect.Width, shown.Height / rect.Height);
    }

    static double ClampAxis(double origin, double length, double low, double high)
    {
        if (length >= high - low) return Math.Min(Math.Max(origin, high - length), low);
        return Math.Min(Math.Max(origin, low), high - length);
    }

    // MARK: - Border

    /// The border as a filled shape. Inside and outside borders are real offset lines (not a
    /// centred line that is half hidden), so dashes and dots stay whole and SVG/PDF match.
    /// Caller disposes.
    public static SKPath BorderPath(FrameBorder border, SKPath outline)
    {
        double w = border.Width;
        if (!(w > 0) || outline.IsEmpty) return new SKPath();
        // The line the border is centred on.
        SKPath center;
        switch (border.Position)
        {
            case FrameBorderPosition.Inside:
                {
                    using var ring = Ring(outline, w / 2);
                    center = Subtract(outline, ring);
                    break;
                }
            case FrameBorderPosition.Outside:
                {
                    using var ring = Ring(outline, w / 2);
                    center = Union(outline, ring);
                    break;
                }
            default:
                center = new SKPath(outline);
                break;
        }
        using (center)
        {
            if (center.IsEmpty) return new SKPath();
            switch (border.Style)
            {
                case FrameBorderStyle.Dashed:
                    return Stroked(center, w, SKStrokeCap.Butt, SKStrokeJoin.Miter, 4, [(float)(w * 3), (float)(w * 2)]);
                case FrameBorderStyle.Dotted:
                    return Stroked(center, w, SKStrokeCap.Round, SKStrokeJoin.Round, 4, [0, (float)(w * 2)]);
                case FrameBorderStyle.Double:
                    {
                        using var outer = Stroked(center, w, SKStrokeCap.Butt, SKStrokeJoin.Miter, 4);
                        using var gap = Stroked(center, w / 3, SKStrokeCap.Butt, SKStrokeJoin.Miter, 4);
                        return Subtract(outer, gap);
                    }
                default:
                    return Stroked(center, w, SKStrokeCap.Butt, SKStrokeJoin.Miter, 4);
            }
        }
    }

    /// Everything within <paramref name="halfWidth"/> of the outline.
    static SKPath Ring(SKPath outline, double halfWidth) =>
        Stroked(outline, halfWidth * 2, SKStrokeCap.Round, SKStrokeJoin.Round, 10);

    // MARK: - Outlines

    /// The outline of a shape filling <paramref name="box"/>. Caller disposes.
    public static SKPath Outline(FrameShape shape, RectD box)
    {
        double w = box.Width, h = box.Height, s = Math.Min(w, h);
        double depth = shape.Depth / 100, round = shape.Roundness / 100;
        double angle = shape.Angle * Math.PI / 180;
        switch (shape.Kind)
        {
            case FrameShapeKind.Rectangle:
                return Rectangle(box, shape.Corners, round * s / 2);
            case FrameShapeKind.Circle:
                {
                    using var pen = new Pen();
                    pen.AddEllipse(box);
                    return pen.Detach();
                }
            case FrameShapeKind.Squircle:
                {
                    double n = 2.2 + depth * 7.8;
                    var pts = new PointD[360];
                    for (int i = 0; i < 360; i++)
                    {
                        double t = i * 2 * Math.PI / 360;
                        double c = Math.Cos(t), sn = Math.Sin(t);
                        pts[i] = new PointD(Math.CopySign(Math.Pow(Math.Abs(c), 2 / n), c), Math.CopySign(Math.Pow(Math.Abs(sn), 2 / n), sn));
                    }
                    return Polygon(Fit(pts, box));
                }
            case FrameShapeKind.Triangle:
                return Rounded([new(box.MidX, box.MinY), new(box.MaxX, box.MaxY), new(box.MinX, box.MaxY)], round * s * 0.25);
            case FrameShapeKind.Diamond:
                return Rounded([new(box.MidX, box.MinY), new(box.MaxX, box.MidY), new(box.MidX, box.MaxY), new(box.MinX, box.MidY)],
                               round * s * 0.25);
            case FrameShapeKind.Polygon:
                {
                    int n = shape.Count;
                    var pts = new PointD[n];
                    for (int i = 0; i < n; i++) pts[i] = Polar(1, -Math.PI / 2 + i * 2 * Math.PI / n + angle);
                    return Rounded(Fit(pts, box), round * s * 0.2);
                }
            case FrameShapeKind.Star:
                {
                    int n = shape.Count;
                    double inner = 1 - depth * 0.85;
                    var pts = new PointD[2 * n];
                    for (int i = 0; i < 2 * n; i++) pts[i] = Polar(i % 2 == 0 ? 1 : inner, -Math.PI / 2 + i * Math.PI / n + angle);
                    return Rounded(Fit(pts, box), round * s * 0.12);
                }
            case FrameShapeKind.Parallelogram:
                {
                    double k = depth * 0.5 * w;
                    return Rounded([new(box.MinX + k, box.MinY), new(box.MaxX, box.MinY), new(box.MaxX - k, box.MaxY), new(box.MinX, box.MaxY)],
                                   round * s * 0.25);
                }
            case FrameShapeKind.Trapezoid:
                {
                    double k = depth * 0.4 * w;
                    return Rounded([new(box.MinX + k, box.MinY), new(box.MaxX - k, box.MinY), new(box.MaxX, box.MaxY), new(box.MinX, box.MaxY)],
                                   round * s * 0.25);
                }
            case FrameShapeKind.Cross:
                {
                    double a = 0.2 + depth * 0.5;
                    double x0 = box.MidX - w * a / 2, x1 = box.MidX + w * a / 2, y0 = box.MidY - h * a / 2, y1 = box.MidY + h * a / 2;
                    return Rounded([new(x0, box.MinY), new(x1, box.MinY), new(x1, y0), new(box.MaxX, y0),
                                    new(box.MaxX, y1), new(x1, y1), new(x1, box.MaxY), new(x0, box.MaxY),
                                    new(x0, y1), new(box.MinX, y1), new(box.MinX, y0), new(x0, y0)], round * s * 0.15);
                }
            case FrameShapeKind.Heart:
                {
                    var paths = ShapeGeometry.Paths(new ShapeContent(ShapeKind.Heart), new SizeD(box.Width, box.Height));
                    paths.Head?.Dispose();
                    using var body = paths.Body;
                    return Transformed(body, AffineD.Translation(box.MinX, box.MinY));
                }
            case FrameShapeKind.SpeechBubble:
                return SpeechBubble(box, round * Math.Min(w, h * 0.8) / 2);
            case FrameShapeKind.Teardrop:
                {
                    double r = round * s / 2;
                    return RoundedRect(box, r, 0, r, r);
                }
            case FrameShapeKind.Leaf:
                {
                    double r = round * s / 2;
                    return RoundedRect(box, 0, r, 0, r);
                }
            case FrameShapeKind.Arch:
                return Arch(box, round * s * 0.25);
            case FrameShapeKind.GothicArch:
                return GothicArch(box, depth);
            case FrameShapeKind.Keyhole:
                return Keyhole(box);
            case FrameShapeKind.Panes:
                return Panes(box, shape.Count, shape.Rows, (0.01 + depth * 0.08) * s, round);
            case FrameShapeKind.Scallop:
                {
                    using var env = Envelope(shape.Count, 1 + (1 - depth) * 0.6, angle);
                    return FitPath(env, box);
                }
            case FrameShapeKind.Flower:
                {
                    using var env = Envelope(shape.Count, 1 + (1 - depth) * 1.4, angle);
                    return FitPath(env, box);
                }
            case FrameShapeKind.Cloud:
                {
                    using var env = Envelope(shape.Count, 1.15 + (1 - depth) * 0.8, 0, alternate: 0.72);
                    return FitPath(env, box);
                }
            case FrameShapeKind.ScallopedEdges:
                return ScallopedEdges(box, shape.Count, 0.4 + depth * 0.6);
            case FrameShapeKind.Stamp:
                return Stamp(box, shape.Count, 0.15 + depth * 0.35);
            case FrameShapeKind.Gear:
                {
                    int n = shape.Count;
                    double rootRadius = 1 - (0.08 + depth * 0.3), period = 2 * Math.PI / n;
                    var pts = new List<PointD>(n * 5);
                    for (int i = 0; i < n; i++)
                    {
                        double a0 = i * period + angle;
                        pts.Add(Polar(rootRadius, a0));
                        pts.Add(Polar(rootRadius, a0 + 0.2 * period));
                        pts.Add(Polar(1, a0 + 0.32 * period));
                        pts.Add(Polar(1, a0 + 0.68 * period));
                        pts.Add(Polar(rootRadius, a0 + 0.8 * period));
                    }
                    return Rounded(Fit(pts, box), round * s * 0.05);
                }
            case FrameShapeKind.Shield:
                return ShieldPath(box, round * s * 0.25);
            case FrameShapeKind.Ribbon:
                {
                    double k = (0.05 + depth * 0.25) * w;
                    return Rounded([new(box.MinX, box.MinY), new(box.MaxX, box.MinY), new(box.MaxX - k, box.MidY),
                                    new(box.MaxX, box.MaxY), new(box.MinX, box.MaxY), new(box.MinX + k, box.MidY)], round * s * 0.15);
                }
            case FrameShapeKind.Tag:
                return TagPath(box, depth, round * s * 0.15);
            case FrameShapeKind.WavyCircle:
                {
                    int n = shape.Count;
                    double d = depth * 0.22;
                    var pts = new PointD[n * 24];
                    for (int i = 0; i < n * 24; i++)
                    {
                        double t = i * 2 * Math.PI / (n * 24);
                        pts[i] = Polar(1 - d * (0.5 - 0.5 * Math.Cos(n * t)), t + angle);
                    }
                    return Polygon(Fit(pts, box));
                }
            case FrameShapeKind.WavyEdges:
                return Edges(box, shape.Count, depth * 0.05 * s, 16, t => (1 - Math.Cos(2 * Math.PI * t)) / 2);
            case FrameShapeKind.ZigzagEdges:
                return Edges(box, shape.Count, depth * 0.06 * s, 2, t => 1 - Math.Abs(1 - 2 * t));
            case FrameShapeKind.Blob:
                {
                    var random = new FrameRandom(shape.Seed);
                    int n = shape.Count;
                    var pts = new PointD[n];
                    for (int i = 0; i < n; i++)
                    {
                        double a = i * 2 * Math.PI / n + (random.Next() - 0.5) * 0.6 * 2 * Math.PI / n;
                        pts[i] = Polar(1 - depth * 0.45 * random.Next(), a);
                    }
                    return Polygon(Fit(SmoothClosed(pts, 20), box));
                }
            case FrameShapeKind.Splash:
                {
                    var random = new FrameRandom(shape.Seed);
                    int n = shape.Count;
                    var pts = new List<PointD>(2 * n);
                    for (int i = 0; i < n; i++)
                    {
                        double a = i * 2 * Math.PI / n;
                        double jitter = (random.Next() - 0.5) * 0.5 * 2 * Math.PI / n;
                        pts.Add(Polar(0.8 + 0.2 * random.Next(), a + jitter));
                        pts.Add(Polar(1 - depth * (0.3 + 0.25 * random.Next()), a + Math.PI / n));
                    }
                    return Polygon(Fit(SmoothClosed(pts, 10), box));
                }
            case FrameShapeKind.TornEdges:
                return Torn(box, shape.Count, depth * 0.05 * s, shape.Seed);
            case FrameShapeKind.Film or FrameShapeKind.Phone or FrameShapeKind.Tablet or FrameShapeKind.Laptop
                or FrameShapeKind.Monitor or FrameShapeKind.Browser:
                {
                    var layout = DeviceLayout(shape, null, box, []);
                    layout.Mat?.Dispose();
                    if (!ReferenceEquals(layout.Window, layout.Outline)) layout.Window.Dispose();
                    return layout.Outline;
                }
            case FrameShapeKind.Text:
                return TextOutline(shape, box);
            case FrameShapeKind.Custom:
                {
                    if (shape.Path is not { } path || path.Commands.IsEmpty) return RectPath(box);
                    using var raw = path.ToSKPath(shape.FillRule);
                    using var placed = Transformed(raw, new AffineD(box.Width, 0, 0, box.Height, box.MinX, box.MinY), shape.FillRule);
                    return Simplified(placed);
                }
            default:
                return RectPath(box);
        }
    }

    // MARK: Shape builders

    static SKPath Rectangle(RectD box, FrameCorners corners, double radius)
    {
        double r = Math.Min(radius, Math.Min(box.Width, box.Height) / 2);
        if (!(r > 0.001)) return RectPath(box);
        double x0 = box.MinX, y0 = box.MinY, x1 = box.MaxX, y1 = box.MaxY;
        switch (corners)
        {
            case FrameCorners.Cut:
                return Polygon([new(x0 + r, y0), new(x1 - r, y0), new(x1, y0 + r), new(x1, y1 - r),
                                new(x1 - r, y1), new(x0 + r, y1), new(x0, y1 - r), new(x0, y0 + r)]);
            case FrameCorners.Notch:
                return Polygon([new(x0 + r, y0), new(x1 - r, y0), new(x1 - r, y0 + r), new(x1, y0 + r),
                                new(x1, y1 - r), new(x1 - r, y1 - r), new(x1 - r, y1), new(x0 + r, y1),
                                new(x0 + r, y1 - r), new(x0, y1 - r), new(x0, y0 + r), new(x0 + r, y0 + r)]);
            case FrameCorners.Scoop:
                {
                    using var p = new Pen();
                    p.Move(new(x0 + r, y0));
                    p.Line(new(x1 - r, y0));
                    p.Arc(new(x1, y0), r, r, Math.PI, Math.PI / 2);
                    p.Line(new(x1, y1 - r));
                    p.Arc(new(x1, y1), r, r, 3 * Math.PI / 2, Math.PI);
                    p.Line(new(x0 + r, y1));
                    p.Arc(new(x0, y1), r, r, 0, -Math.PI / 2);
                    p.Line(new(x0, y0 + r));
                    p.Arc(new(x0, y0), r, r, Math.PI / 2, 0);
                    p.Close();
                    return p.Detach();
                }
            default:
                {
                    using var p = new Pen();
                    p.AddRoundedRect(box, r, r);
                    return p.Detach();
                }
        }
    }

    /// A rectangle with its own radius at each corner.
    static SKPath RoundedRect(RectD box, double topLeft, double topRight, double bottomRight, double bottomLeft)
    {
        double limit = Math.Min(box.Width, box.Height) / 2;
        double tl = Math.Min(topLeft, limit), tr = Math.Min(topRight, limit), br = Math.Min(bottomRight, limit), bl = Math.Min(bottomLeft, limit);
        using var p = new Pen();
        p.Move(new(box.MinX + tl, box.MinY));
        p.Line(new(box.MaxX - tr, box.MinY));
        if (tr > 0) p.Arc(new(box.MaxX - tr, box.MinY + tr), tr, tr, -Math.PI / 2, 0);
        p.Line(new(box.MaxX, box.MaxY - br));
        if (br > 0) p.Arc(new(box.MaxX - br, box.MaxY - br), br, br, 0, Math.PI / 2);
        p.Line(new(box.MinX + bl, box.MaxY));
        if (bl > 0) p.Arc(new(box.MinX + bl, box.MaxY - bl), bl, bl, Math.PI / 2, Math.PI);
        p.Line(new(box.MinX, box.MinY + tl));
        if (tl > 0) p.Arc(new(box.MinX + tl, box.MinY + tl), tl, tl, Math.PI, 3 * Math.PI / 2);
        p.Close();
        return p.Detach();
    }

    static SKPath SpeechBubble(RectD box, double radius)
    {
        double bodyHeight = box.Height * 0.8;
        var body = new RectD(box.MinX, box.MinY, box.Width, bodyHeight);
        double r = Math.Min(radius, Math.Min(body.Width, body.Height) / 2);
        double tailLeft = Math.Max(body.MinX + r, body.MinX + body.Width * 0.2), tailRight = Math.Max(tailLeft + 1, body.MinX + body.Width * 0.4);
        using var p = new Pen();
        p.Move(new(body.MinX + r, body.MinY));
        p.Line(new(body.MaxX - r, body.MinY));
        if (r > 0) p.Arc(new(body.MaxX - r, body.MinY + r), r, r, -Math.PI / 2, 0);
        p.Line(new(body.MaxX, body.MaxY - r));
        if (r > 0) p.Arc(new(body.MaxX - r, body.MaxY - r), r, r, 0, Math.PI / 2);
        p.Line(new(tailRight, body.MaxY));
        p.Line(new(box.MinX + box.Width * 0.14, box.MaxY));
        p.Line(new(tailLeft, body.MaxY));
        p.Line(new(body.MinX + r, body.MaxY));
        if (r > 0) p.Arc(new(body.MinX + r, body.MaxY - r), r, r, Math.PI / 2, Math.PI);
        p.Line(new(body.MinX, body.MinY + r));
        if (r > 0) p.Arc(new(body.MinX + r, body.MinY + r), r, r, Math.PI, 3 * Math.PI / 2);
        p.Close();
        return p.Detach();
    }

    static SKPath Arch(RectD box, double bottomRadius)
    {
        double rx = box.Width / 2, ry = Math.Min(box.Width / 2, box.Height);
        double rb = Math.Min(Math.Min(bottomRadius, (box.Height - ry) / 2), box.Width / 2);
        using var p = new Pen();
        p.Move(new(box.MinX, box.MinY + ry));
        p.Arc(new(box.MidX, box.MinY + ry), rx, ry, Math.PI, 2 * Math.PI);
        p.Line(new(box.MaxX, box.MaxY - Math.Max(rb, 0)));
        if (rb > 0) p.Arc(new(box.MaxX - rb, box.MaxY - rb), rb, rb, 0, Math.PI / 2);
        p.Line(new(box.MinX + Math.Max(rb, 0), box.MaxY));
        if (rb > 0) p.Arc(new(box.MinX + rb, box.MaxY - rb), rb, rb, Math.PI / 2, Math.PI);
        p.Close();
        return p.Detach();
    }

    /// A pointed (Gothic) arch: two arcs meeting at the top; <paramref name="point"/> 0 is round, 1 is very pointed.
    static SKPath GothicArch(RectD box, double point)
    {
        double w = box.Width;
        double radius = w / 2 + point * w;
        double rise = Math.Sqrt(radius * radius - (radius - w / 2) * (radius - w / 2));
        double height = Math.Min(rise, box.Height), squash = height / rise;
        double spring = box.MinY + height;
        using var p = new Pen();
        p.Move(new(box.MinX, box.MaxY));
        p.Line(new(box.MinX, spring));
        double leftApex = Math.Atan2(-rise, w / 2 - radius) + 2 * Math.PI;
        p.Arc(new(box.MinX + radius, spring), radius, radius * squash, Math.PI, leftApex);
        double rightApex = Math.Atan2(-rise, radius - w / 2);
        p.Arc(new(box.MaxX - radius, spring), radius, radius * squash, rightApex, 0);
        p.Line(new(box.MaxX, box.MaxY));
        p.Close();
        return p.Detach();
    }

    static SKPath Keyhole(RectD box)
    {
        double rc = Math.Min(box.Width / 2, box.Height * 0.36);
        var center = new PointD(box.MidX, box.MinY + rc);
        double a = rc * 0.42, b = box.Width * 0.36;
        double drop = Math.Sqrt(rc * rc - a * a);
        using var p = new Pen();
        p.Move(new(box.MidX - b, box.MaxY));
        p.Line(new(box.MidX - a, center.Y + drop));
        p.Arc(center, rc, rc, Math.Atan2(drop, -a), Math.Atan2(drop, a) + 2 * Math.PI);
        p.Line(new(box.MidX + b, box.MaxY));
        p.Close();
        return p.Detach();
    }

    static SKPath Panes(RectD box, int columns, int rows, double bar, double roundness)
    {
        int cols = Math.Max(1, columns), rws = Math.Max(1, rows);
        double paneW = Math.Max(1, (box.Width - (cols - 1) * bar) / cols);
        double paneH = Math.Max(1, (box.Height - (rws - 1) * bar) / rws);
        double r = roundness * Math.Min(paneW, paneH) / 2;
        using var p = new Pen();
        for (int row = 0; row < rws; row++)
        {
            for (int col = 0; col < cols; col++)
            {
                var rect = new RectD(box.MinX + col * (paneW + bar), box.MinY + row * (paneH + bar), paneW, paneH);
                if (r > 0.001) p.AddRoundedRect(rect, Math.Min(r, paneW / 2), Math.Min(r, paneH / 2));
                else p.AddRect(rect);
            }
        }
        return p.Detach();
    }

    /// Outline of overlapping round bumps around a ring (scallops, petals, clouds). <paramref name="overlap"/>
    /// 1 makes neighbouring bumps just touch (deep points between them); more makes them shallower.
    /// <paramref name="alternate"/> shrinks every other bump (clouds).
    static SKPath Envelope(int count, double overlap, double angle, double alternate = 1)
    {
        int n = Math.Max(3, count);
        double half = Math.PI / n;
        const double ring = 1;
        var radii = new double[n];
        for (int i = 0; i < n; i++) radii[i] = overlap * ring * Math.Sin(half) * (i % 2 == 0 ? 1 : alternate);
        double Reach(double theta)
        {
            double best = 0;
            for (int j = 0; j < n; j++)
            {
                double phi = j * 2 * half + angle;
                double d = theta - phi;
                double s = ring * Math.Sin(d), b = radii[j];
                if (!(b * b >= s * s)) continue;
                best = Math.Max(best, ring * Math.Cos(d) + Math.Sqrt(b * b - s * s));
            }
            return best > 0 ? best : ring * Math.Cos(half);
        }
        const int steps = 24;
        var pts = new PointD[n * steps];
        for (int j = 0; j < n; j++)
        {
            double phi = j * 2 * half + angle;
            for (int k = 0; k < steps; k++)
            {
                double theta = phi - half + 2 * half * k / steps;
                pts[j * steps + k] = Polar(Reach(theta), theta);
            }
        }
        return Polygon(pts);
    }

    static SKPath ScallopedEdges(RectD box, int count, double bulge)
    {
        double longer = Math.Max(box.Width, box.Height);
        double size = longer / Math.Max(2, count);
        double b = size / 2 * bulge;
        var inner = box.InsetBy(b, b);
        PointD[] corners = [new(inner.MinX, inner.MinY), new(inner.MaxX, inner.MinY), new(inner.MaxX, inner.MaxY), new(inner.MinX, inner.MaxY)];
        using var p = new Pen();
        p.Move(corners[0]);
        for (int side = 0; side < 4; side++)
        {
            PointD a = corners[side], z = corners[(side + 1) % 4];
            double length = Math.Sqrt((z.X - a.X) * (z.X - a.X) + (z.Y - a.Y) * (z.Y - a.Y));
            int n = Math.Max(1, RoundToInt(length / size));
            double seg = length / n;
            var dir = new PointD((z.X - a.X) / Math.Max(length, 0.001), (z.Y - a.Y) / Math.Max(length, 0.001));
            double baseAngle = Math.Atan2(dir.Y, dir.X);
            for (int i = 0; i < n; i++)
            {
                var c = new PointD(a.X + dir.X * seg * (i + 0.5), a.Y + dir.Y * seg * (i + 0.5));
                // Bulge outwards (to the left of travel in y-down space, which is outside for this winding).
                p.Arc(c, seg / 2, Math.Min(b, seg / 2), Math.PI, 2 * Math.PI, rotation: baseAngle);
            }
        }
        p.Close();
        return p.Detach();
    }

    static SKPath Stamp(RectD box, int count, double holeSize)
    {
        double longer = Math.Max(box.Width, box.Height);
        double spacing = longer / Math.Max(2, count);
        double r = spacing / 2 * holeSize;
        double[] Holes(double length)
        {
            int n = Math.Max(1, RoundToInt(length / spacing));
            var result = new double[n];
            for (int i = 0; i < n; i++) result[i] = (i + 0.5) * length / n;
            return result;
        }
        using var p = new Pen();
        p.Move(new(box.MinX, box.MinY));
        foreach (var x in Holes(box.Width))
        {
            p.Line(new(box.MinX + x - r, box.MinY));
            p.Arc(new(box.MinX + x, box.MinY), r, r, Math.PI, 0);
        }
        p.Line(new(box.MaxX, box.MinY));
        foreach (var y in Holes(box.Height))
        {
            p.Line(new(box.MaxX, box.MinY + y - r));
            p.Arc(new(box.MaxX, box.MinY + y), r, r, 3 * Math.PI / 2, Math.PI / 2);
        }
        p.Line(new(box.MaxX, box.MaxY));
        foreach (var x in Enumerable.Reverse(Holes(box.Width)))
        {
            p.Line(new(box.MinX + x + r, box.MaxY));
            p.Arc(new(box.MinX + x, box.MaxY), r, r, 0, -Math.PI);
        }
        p.Line(new(box.MinX, box.MaxY));
        foreach (var y in Enumerable.Reverse(Holes(box.Height)))
        {
            p.Line(new(box.MinX, box.MinY + y + r));
            p.Arc(new(box.MinX, box.MinY + y), r, r, Math.PI / 2, -Math.PI / 2);
        }
        p.Close();
        return p.Detach();
    }

    static SKPath ShieldPath(RectD box, double radius)
    {
        double r = Math.Min(radius, box.Width / 4);
        using var p = new Pen();
        p.Move(new(box.MinX + r, box.MinY));
        p.Line(new(box.MaxX - r, box.MinY));
        if (r > 0) p.Arc(new(box.MaxX - r, box.MinY + r), r, r, -Math.PI / 2, 0);
        p.Line(new(box.MaxX, box.MinY + box.Height * 0.48));
        p.Quad(new(box.MaxX, box.MinY + box.Height * 0.82), new(box.MidX, box.MaxY));
        p.Quad(new(box.MinX, box.MinY + box.Height * 0.82), new(box.MinX, box.MinY + box.Height * 0.48));
        p.Line(new(box.MinX, box.MinY + r));
        if (r > 0) p.Arc(new(box.MinX + r, box.MinY + r), r, r, Math.PI, 3 * Math.PI / 2);
        p.Close();
        return p.Detach();
    }

    static SKPath TagPath(RectD box, double holeSize, double radius)
    {
        double c = Math.Min(box.Width * 0.3, box.Height * 0.5);
        using var body = Rounded([new(box.MinX + c, box.MinY), new(box.MaxX, box.MinY), new(box.MaxX, box.MaxY),
                                  new(box.MinX + c, box.MaxY), new(box.MinX, box.MidY)], radius);
        double hr = (0.05 + holeSize * 0.12) * Math.Min(box.Height, box.Width);
        using var holePen = new Pen();
        holePen.AddEllipse(new RectD(box.MinX + c * 0.8 - hr, box.MidY - hr, hr * 2, hr * 2));
        using var hole = holePen.Detach();
        return Subtract(body, hole);
    }

    /// A rectangle whose edges dip inwards following <paramref name="profile"/> (0 at the corners).
    static SKPath Edges(RectD box, int count, double amplitude, int samplesPerWave, Func<double, double> profile)
    {
        double longer = Math.Max(box.Width, box.Height);
        PointD[] corners = [new(box.MinX, box.MinY), new(box.MaxX, box.MinY), new(box.MaxX, box.MaxY), new(box.MinX, box.MaxY)];
        var pts = new List<PointD>();
        for (int side = 0; side < 4; side++)
        {
            PointD a = corners[side], z = corners[(side + 1) % 4];
            double length = Math.Sqrt((z.X - a.X) * (z.X - a.X) + (z.Y - a.Y) * (z.Y - a.Y));
            int waves = Math.Max(1, RoundToInt(count * length / longer));
            var dir = new PointD((z.X - a.X) / Math.Max(length, 0.001), (z.Y - a.Y) / Math.Max(length, 0.001));
            var inward = new PointD(-dir.Y, dir.X);
            int steps = waves * samplesPerWave;
            for (int i = 0; i < steps; i++)
            {
                double t = (double)i / steps;
                double local = t * waves % 1;
                double off = amplitude * profile(local);
                pts.Add(new PointD(a.X + dir.X * length * t + inward.X * off, a.Y + dir.Y * length * t + inward.Y * off));
            }
        }
        return Polygon(pts);
    }

    static SKPath Torn(RectD box, int count, double roughness, long seed)
    {
        var random = new FrameRandom(seed);
        double longer = Math.Max(box.Width, box.Height);
        PointD[] corners = [new(box.MinX, box.MinY), new(box.MaxX, box.MinY), new(box.MaxX, box.MaxY), new(box.MinX, box.MaxY)];
        var pts = new List<PointD>();
        for (int side = 0; side < 4; side++)
        {
            PointD a = corners[side], z = corners[(side + 1) % 4];
            double length = Math.Sqrt((z.X - a.X) * (z.X - a.X) + (z.Y - a.Y) * (z.Y - a.Y));
            int n = Math.Max(2, RoundToInt(count * length / longer)) * 3;
            var dir = new PointD((z.X - a.X) / Math.Max(length, 0.001), (z.Y - a.Y) / Math.Max(length, 0.001));
            var inward = new PointD(-dir.Y, dir.X);
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / n;
                // Bigger tears every third point, small jags between.
                double size = i % 3 == 0 ? 1 : 0.45;
                double off = i == 0 ? 0 : roughness * size * random.Next();
                double along = i == 0 ? 0 : (random.Next() - 0.5) * length / n * 0.6;
                pts.Add(new PointD(a.X + dir.X * (length * t + along) + inward.X * off,
                                   a.Y + dir.Y * (length * t + along) + inward.Y * off));
            }
        }
        return Polygon(pts);
    }

    static SKPath TextOutline(FrameShape shape, RectD box)
    {
        var text = string.IsNullOrEmpty(shape.Text) ? FrameShape.DefaultText : shape.Text;
        var content = new TextContent(text)
        {
            FontFamily = shape.FontFamily ?? FrameShape.DefaultTextFamily,
            PostScriptName = shape.PostScriptName ?? FrameShape.DefaultTextFace,
            FontSize = 200,
            Alignment = TextAlignment.Center,
            LineHeight = 1,
        };
        using var glyphs = new TextLayout(content, 100_000).OutlinePath();
        if (glyphs.IsEmpty) return RectPath(box);
        using var fitted = FitPath(glyphs, box);
        return Simplified(fitted);
    }

    // MARK: Devices

    /// Prints and screens: the body, the window the photo shows through, and small details.
    static (SKPath Outline, SKPath Window, RectD WindowBox, SKPath? Mat) DeviceLayout(FrameShape shape, FrameMat? mat, RectD box,
                                                                                      List<Detail> details)
    {
        double w = box.Width, h = box.Height, s = Math.Min(w, h);
        double round = shape.Roundness / 100;
        double bezel = (mat?.Margin ?? 0) / 100 * s;
        var body = mat?.Color ?? RGBAColor.Black;
        SKPath outline, window;
        RectD windowBox;
        SKPath? holes = null;
        switch (shape.Kind)
        {
            case FrameShapeKind.Phone or FrameShapeKind.Tablet:
                {
                    double r = (shape.Kind == FrameShapeKind.Phone ? 0.04 + 0.14 * round : 0.02 + 0.08 * round) * s;
                    outline = RoundedRectPath(box, Math.Min(r, s / 2), Math.Min(r, s / 2));
                    windowBox = box.InsetBy(bezel, bezel);
                    double wr = Math.Max(0, r - bezel);
                    window = RoundedRectPath(windowBox, Math.Min(wr, windowBox.Width / 2), Math.Min(wr, windowBox.Height / 2));
                    if (mat is not null)
                    {
                        if (shape.Kind == FrameShapeKind.Phone)
                        {
                            double d = Math.Max(1, s * 0.045);
                            details.Add(new Detail(EllipsePath(new RectD(box.MidX - d / 2, windowBox.MinY + d * 0.8, d, d)), body));
                        }
                        else if (bezel > 2)
                        {
                            double d = bezel * 0.32;
                            details.Add(new Detail(EllipsePath(new RectD(box.MidX - d / 2, bezel / 2 - d / 2, d, d)), body.Lightened(0.25)));
                        }
                    }
                    break;
                }
            case FrameShapeKind.Laptop:
                {
                    var screen = new RectD(box.MinX + w * 0.07, box.MinY, w * 0.86, h * 0.88);
                    double r = (0.02 + 0.05 * round) * s;
                    using var screenPath = RoundedRect(screen, r, r, 0, 0);
                    var baseRect = new RectD(box.MinX, screen.MaxY, w, h - screen.Height);
                    using var basePath = RoundedRect(baseRect, 0, 0, baseRect.Height * 0.6, baseRect.Height * 0.6);
                    outline = Union(screenPath, basePath);
                    windowBox = new RectD(screen.MinX + bezel, screen.MinY + bezel, Math.Max(1, screen.Width - bezel * 2),
                                          Math.Max(1, screen.Height - bezel * 2.4));
                    window = RectPath(windowBox);
                    if (mat is not null)
                    {
                        details.Add(new Detail(RectPath(new RectD(baseRect.MinX, baseRect.MinY, baseRect.Width, baseRect.Height * 0.35)),
                                               body.Lightened(0.3)));
                        var notch = new RectD(box.MidX - w * 0.08, baseRect.MinY, w * 0.16, baseRect.Height * 0.22);
                        details.Add(new Detail(RoundedRectPath(notch, notch.Height / 2, notch.Height / 2), body));
                        if (bezel > 2)
                        {
                            double d = bezel * 0.3;
                            details.Add(new Detail(EllipsePath(new RectD(box.MidX - d / 2, bezel / 2 - d / 2, d, d)), body.Lightened(0.25)));
                        }
                    }
                    break;
                }
            case FrameShapeKind.Monitor:
                {
                    var screen = new RectD(box.MinX, box.MinY, w, h * 0.8);
                    double r = (0.01 + 0.05 * round) * s;
                    var neck = new RectD(box.MidX - w * 0.05, screen.MaxY - 1, w * 0.1, h * 0.15);
                    var foot = new RectD(box.MidX - w * 0.2, box.MaxY - h * 0.06, w * 0.4, h * 0.06);
                    using var screenPath = RoundedRectPath(screen, r, r);
                    using var neckPath = RectPath(neck);
                    using var footPath = RoundedRectPath(foot, foot.Height / 2, foot.Height / 2);
                    using var upper = Union(screenPath, neckPath);
                    outline = Union(upper, footPath);
                    windowBox = new RectD(screen.MinX + bezel, screen.MinY + bezel, Math.Max(1, screen.Width - bezel * 2),
                                          Math.Max(1, screen.Height - bezel * 2.8));
                    window = RectPath(windowBox);
                    break;
                }
            case FrameShapeKind.Browser:
                {
                    double r = (0.01 + 0.05 * round) * s;
                    outline = RoundedRectPath(box, r, r);
                    double bar = mat is null ? 0 : bezel + h * 0.07;
                    windowBox = new RectD(box.MinX + bezel, box.MinY + bar, Math.Max(1, w - bezel * 2), Math.Max(1, h - bar - bezel));
                    double wr = Math.Max(0, r - bezel);
                    window = RoundedRect(windowBox, mat is null ? wr : 0, mat is null ? wr : 0, wr, wr);
                    if (mat is not null)
                    {
                        double d = h * 0.07 * 0.36;
                        double y = box.MinY + (bar - d) / 2 + bezel * 0.3;
                        string[] lights = ["#ff5f57", "#febc2e", "#28c840"];
                        for (int i = 0; i < lights.Length; i++)
                        {
                            double x = box.MinX + bezel + h * 0.035 + i * d * 1.6;
                            details.Add(new Detail(EllipsePath(new RectD(x, y, d, d)), RGBAColor.FromHex(lights[i])!.Value));
                        }
                        var field = new RectD(box.MinX + w * 0.22, y - d * 0.15, w * 0.56, d * 1.3);
                        details.Add(new Detail(RoundedRectPath(field, field.Height / 2, field.Height / 2), RGBAColor.FromWhite(1, 0.75)));
                    }
                    break;
                }
            default: // film
                {
                    outline = RectPath(box);
                    double band = bezel * 1.8;
                    windowBox = new RectD(box.MinX + band * 0.45, box.MinY + band, Math.Max(1, w - band * 0.9), Math.Max(1, h - band * 2));
                    window = RectPath(windowBox);
                    if (band > 1)
                    {
                        int n = shape.Count;
                        double holeW = w / n * 0.45, holeH = band * 0.42;
                        using var p = new Pen();
                        for (int row = 0; row < 2; row++)
                        {
                            double y = row == 0 ? box.MinY + (band - holeH) / 2 : box.MaxY - band + (band - holeH) / 2;
                            for (int i = 0; i < n; i++)
                            {
                                double x = box.MinX + (i + 0.5) * w / n - holeW / 2;
                                p.AddRoundedRect(new RectD(x, y, holeW, holeH), holeH * 0.25, holeH * 0.25);
                            }
                        }
                        holes = p.Detach();
                    }
                    break;
                }
        }
        SKPath? matPath = null;
        if (mat is not null)
        {
            matPath = Subtract(outline, window);
            if (holes is not null)
            {
                var withHoles = Subtract(matPath, holes);
                matPath.Dispose();
                matPath = withHoles;
            }
        }
        holes?.Dispose();
        if (mat is null)
        {
            window.Dispose();
            return (outline, outline, box, null);
        }
        return (outline, window, windowBox, matPath);
    }

    // MARK: Accents

    static IEnumerable<Detail> AccentDetails(FrameAccent accent, RectD box)
    {
        double s = Math.Min(box.Width, box.Height);
        using var p = new Pen();
        if (accent.Style == FrameAccentStyle.PhotoCorners)
        {
            double leg = s * 0.14;
            (PointD Corner, double Sx, double Sy)[] corners =
                [(new(box.MinX, box.MinY), 1, 1), (new(box.MaxX, box.MinY), -1, 1), (new(box.MaxX, box.MaxY), -1, -1), (new(box.MinX, box.MaxY), 1, -1)];
            foreach (var (c, sx, sy) in corners)
            {
                var o = new PointD(c.X - sx * s * 0.015, c.Y - sy * s * 0.015);
                p.Move(o);
                p.Line(new(o.X + sx * leg, o.Y));
                p.Line(new(o.X, o.Y + sy * leg));
                p.Close();
            }
        }
        else
        {
            double tw = s * 0.34, th = s * 0.1;
            (PointD Center, double Angle)[] strips =
                [(new(box.MinX + s * 0.06, box.MinY + s * 0.05), -Math.PI / 4), (new(box.MaxX - s * 0.06, box.MinY + s * 0.05), Math.PI / 4)];
            foreach (var (c, angle) in strips)
            {
                var t = AffineD.Translation(c.X, c.Y).Rotated(angle);
                // CGPath(rect:transform:): the rectangle's corners from its top-left, clockwise.
                p.Move(new PointD(-tw / 2, -th / 2).Applying(t));
                p.Line(new PointD(tw / 2, -th / 2).Applying(t));
                p.Line(new PointD(tw / 2, th / 2).Applying(t));
                p.Line(new PointD(-tw / 2, th / 2).Applying(t));
                p.Close();
            }
        }
        return [new Detail(p.Detach(), accent.Color)];
    }

    // MARK: - Helpers

    static PointD Polar(double r, double a) => new(r * Math.Cos(a), r * Math.Sin(a));

    static int RoundToInt(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);

    static SKPath Polygon(IReadOnlyList<PointD> pts)
    {
        using var p = new Pen();
        if (pts.Count < 3) return p.Detach();
        p.Move(pts[0]);
        for (int i = 1; i < pts.Count; i++) p.Line(pts[i]);
        p.Close();
        return p.Detach();
    }

    static SKPath Rounded(IReadOnlyList<PointD> pts, double radius) =>
        radius > 0 && pts.Count >= 3 ? ShapeGeometry.Polygon([.. pts], radius) : Polygon(pts);

    static SKPath RectPath(RectD rect)
    {
        using var p = new Pen();
        p.AddRect(rect);
        return p.Detach();
    }

    static SKPath RoundedRectPath(RectD rect, double rx, double ry)
    {
        using var p = new Pen();
        p.AddRoundedRect(rect, rx, ry);
        return p.Detach();
    }

    static SKPath EllipsePath(RectD rect)
    {
        using var p = new Pen();
        p.AddEllipse(rect);
        return p.Detach();
    }

    /// Stretches points so their bounds fill <paramref name="box"/>.
    static PointD[] Fit(IReadOnlyList<PointD> pts, RectD box)
    {
        var b = RectD.Enclosing(pts);
        if (!(b.Width > 0 && b.Height > 0)) return [.. pts];
        var result = new PointD[pts.Count];
        for (int i = 0; i < pts.Count; i++)
        {
            result[i] = new PointD(box.MinX + (pts[i].X - b.MinX) / b.Width * box.Width, box.MinY + (pts[i].Y - b.MinY) / b.Height * box.Height);
        }
        return result;
    }

    /// Stretches a path so its (tight) bounds fill <paramref name="box"/>.
    static SKPath FitPath(SKPath path, RectD box)
    {
        var b = path.TightBounds.ToRectD();
        if (!(b.Width > 0 && b.Height > 0)) return new SKPath(path);
        double sx = box.Width / b.Width, sy = box.Height / b.Height;
        return Transformed(path, new AffineD(sx, 0, 0, sy, box.MinX - b.MinX * sx, box.MinY - b.MinY * sy));
    }

    /// A smooth closed curve through the points (Catmull-Rom), as many short lines.
    static List<PointD> SmoothClosed(IReadOnlyList<PointD> pts, int samplesPerSegment)
    {
        int n = pts.Count;
        if (n < 3) return [.. pts];
        var result = new List<PointD>(n * samplesPerSegment);
        for (int i = 0; i < n; i++)
        {
            PointD p0 = pts[(i - 1 + n) % n], p1 = pts[i], p2 = pts[(i + 1) % n], p3 = pts[(i + 2) % n];
            for (int k = 0; k < samplesPerSegment; k++)
            {
                double t = (double)k / samplesPerSegment, t2 = t * t, t3 = t2 * t;
                double Axis(double a, double b, double c, double d) =>
                    0.5 * (2 * b + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * t2 + (3 * b - a - 3 * c + d) * t3);
                result.Add(new PointD(Axis(p0.X, p1.X, p2.X, p3.X), Axis(p0.Y, p1.Y, p2.Y, p3.Y)));
            }
        }
        return result;
    }

    /// A copy of the path moved by <paramref name="t"/>.
    static SKPath Transformed(SKPath path, AffineD t, FillRule? fillRule = null)
    {
        using var builder = new SKPathBuilder();
        if (fillRule is { } rule) builder.FillType = rule == FillRule.EvenOdd ? SKPathFillType.EvenOdd : SKPathFillType.Winding;
        var matrix = t.ToSKMatrix();
        builder.AddPath(path, in matrix, SKPathAddMode.Append);
        return builder.Detach();
    }

    /// The path's filled area without overlaps (Core Graphics' normalized(using:)).
    static SKPath Simplified(SKPath path) => path.Simplify() ?? new SKPath(path);

    // Boolean operations and stroking: Core Graphics' subtracting, union, intersection and
    // copy(strokingWithWidth:). Each returns a new path the caller disposes.

    static SKPath Subtract(SKPath a, SKPath b) => a.Op(b, SKPathOp.Difference) ?? new SKPath();

    static SKPath Union(SKPath a, SKPath b) => a.Op(b, SKPathOp.Union) ?? new SKPath(a);

    static SKPath Intersect(SKPath a, SKPath b) => a.Op(b, SKPathOp.Intersect) ?? new SKPath();

    /// Curves are flattened finely enough to stay smooth when zoomed in.
    const float StrokeResolution = 4;

    static SKPath Stroked(SKPath path, double width, SKStrokeCap cap, SKStrokeJoin join, double miterLimit, float[]? dashes = null)
    {
        using var paint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)width,
            StrokeCap = cap,
            StrokeJoin = join,
            StrokeMiter = (float)miterLimit,
        };
        using var dash = dashes is null ? null : SKPathEffect.CreateDash(dashes, 0);
        paint.PathEffect = dash;
        return paint.GetFillPath(path, StrokeResolution) ?? new SKPath();
    }

    /// Builds a path the way a CGMutablePath is built: an arc on an empty path starts it, otherwise
    /// a line runs to the arc's start; rectangles, rounded rectangles and ellipses start their own
    /// subpaths at Core Graphics' start points.
    sealed class Pen : IDisposable
    {
        readonly SKPathBuilder _builder = new();
        bool _isEmpty = true;

        static SKPoint P(PointD p) => p.ToSKPoint();

        public void Move(PointD p)
        {
            _builder.MoveTo(P(p));
            _isEmpty = false;
        }

        public void Line(PointD p) => _builder.LineTo(P(p));

        public void Quad(PointD control, PointD end) => _builder.QuadTo(P(control), P(end));

        public void Close() => _builder.Close();

        public void AddRect(RectD r)
        {
            ShapeGeometry.AddRect(_builder, r);
            _isEmpty = false;
        }

        public void AddEllipse(RectD r)
        {
            ShapeGeometry.AddEllipse(_builder, r);
            _isEmpty = false;
        }

        /// CGPath.addRoundedRect(in:cornerWidth:cornerHeight:): starts halfway down the right edge
        /// and runs clockwise (on screen), with quarter-ellipse corners as cubic Béziers.
        public void AddRoundedRect(RectD r, double rx, double ry)
        {
            if (!(rx > 0 && ry > 0))
            {
                AddRect(r);
                return;
            }
            double kx = rx * (1 - ShapeGeometry.Kappa), ky = ry * (1 - ShapeGeometry.Kappa);
            double minX = r.MinX, minY = r.MinY, maxX = r.MaxX, maxY = r.MaxY;
            _builder.MoveTo(P(new(maxX, r.MidY)));
            _builder.LineTo(P(new(maxX, maxY - ry)));
            _builder.CubicTo(P(new(maxX, maxY - ky)), P(new(maxX - kx, maxY)), P(new(maxX - rx, maxY)));
            _builder.LineTo(P(new(minX + rx, maxY)));
            _builder.CubicTo(P(new(minX + kx, maxY)), P(new(minX, maxY - ky)), P(new(minX, maxY - ry)));
            _builder.LineTo(P(new(minX, minY + ry)));
            _builder.CubicTo(P(new(minX, minY + ky)), P(new(minX + kx, minY)), P(new(minX + rx, minY)));
            _builder.LineTo(P(new(maxX - rx, minY)));
            _builder.CubicTo(P(new(maxX - kx, minY)), P(new(maxX, minY + ky)), P(new(maxX, minY + ry)));
            _builder.Close();
            _isEmpty = false;
        }

        /// Appends an elliptical arc from angle <paramref name="from"/> to <paramref name="to"/>
        /// (radians; y down, so increasing angles turn clockwise on screen), turned by
        /// <paramref name="rotation"/>, as cubic curves of at most 90° each.
        public void Arc(PointD center, double rx, double ry, double from, double to, double rotation = 0)
        {
            double cr = Math.Cos(rotation), sr = Math.Sin(rotation);
            PointD Point(double a)
            {
                double x = rx * Math.Cos(a), y = ry * Math.Sin(a);
                return new PointD(center.X + x * cr - y * sr, center.Y + x * sr + y * cr);
            }
            PointD Tangent(double a)
            {
                double x = -rx * Math.Sin(a), y = ry * Math.Cos(a);
                return new PointD(x * cr - y * sr, x * sr + y * cr);
            }
            var start = Point(from);
            if (_isEmpty) Move(start);
            else Line(start);
            double sweep = to - from;
            int segments = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 2) - 1e-9));
            double delta = sweep / segments;
            double k = 4.0 / 3.0 * Math.Tan(delta / 4);
            for (int i = 0; i < segments; i++)
            {
                double a0 = from + i * delta, a1 = a0 + delta;
                PointD p0 = Point(a0), p1 = Point(a1), t0 = Tangent(a0), t1 = Tangent(a1);
                _builder.CubicTo(P(new(p0.X + k * t0.X, p0.Y + k * t0.Y)), P(new(p1.X - k * t1.X, p1.Y - k * t1.Y)), P(p1));
            }
        }

        public SKPath Detach() => _builder.Detach();

        public void Dispose() => _builder.Dispose();
    }

    // MARK: - Cache

    /// The settings a layout depends on, compared by value (each part is a copy, so later edits to
    /// the frame can't change a key already in the cache).
    sealed record LayoutKey(FrameShape Shape, FrameMat? Mat, FrameBorder? Border, FrameAccent? Accent, double Width, double Height);

    static readonly Dictionary<LayoutKey, Layout> Cache = [];

    /// Forgets every cached layout (tests use it to measure fresh layouts).
    public static void ClearCache()
    {
        lock (Cache) Cache.Clear();
    }
}

/// A small random number generator whose numbers are the same on every platform (so blobs and torn
/// edges look the same as on the Mac): xorshift32.
public struct FrameRandom
{
    uint _state;

    public FrameRandom(long seed)
    {
        unchecked
        {
            _state = ((uint)seed * 2_654_435_761u) ^ 0x9E37_79B9u;
        }
        if (_state == 0) _state = 0x1234_5678;
    }

    /// The next number in 0..&lt;1.
    public double Next()
    {
        _state ^= _state << 13;
        _state ^= _state >> 17;
        _state ^= _state << 5;
        return _state / 4_294_967_296.0;
    }
}

using System.Windows;
using System.Windows.Media;

namespace Wheelhouse.Controls;

/// Checkerboard pattern behind transparent previews (logo tiles, translucent swatches): white
/// with light grey squares, as on the Mac.
public sealed class Checkerboard : FrameworkElement
{
    public static readonly DependencyProperty CellSizeProperty = DependencyProperty.Register(
        nameof(CellSize), typeof(double), typeof(Checkerboard), new FrameworkPropertyMetadata(6.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// Side of one square, in device-independent pixels.
    public double CellSize
    {
        get => (double)GetValue(CellSizeProperty);
        set => SetValue(CellSizeProperty, value);
    }

    static readonly Dictionary<double, DrawingBrush> Brushes = [];

    /// A tiled checkerboard brush with <paramref name="cell"/>-sized squares (shared and frozen).
    public static Brush CreateBrush(double cell)
    {
        if (Brushes.TryGetValue(cell, out var cached)) return cached;
        var light = new SolidColorBrush(Color.FromRgb(0xE0, 0xE0, 0xE0));
        light.Freeze();
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(System.Windows.Media.Brushes.White, null, new RectangleGeometry(new Rect(0, 0, cell * 2, cell * 2))));
        group.Children.Add(new GeometryDrawing(light, null, new RectangleGeometry(new Rect(0, 0, cell, cell))));
        group.Children.Add(new GeometryDrawing(light, null, new RectangleGeometry(new Rect(cell, cell, cell, cell))));
        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, cell * 2, cell * 2),
            ViewportUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None,
        };
        brush.Freeze();
        Brushes[cell] = brush;
        return brush;
    }

    protected override void OnRender(DrawingContext drawingContext) =>
        drawingContext.DrawRectangle(CreateBrush(CellSize), null, new Rect(RenderSize));
}

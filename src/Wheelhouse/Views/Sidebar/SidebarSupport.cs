using System.Globalization;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Wheelhouse.Controls;
using Wheelhouse.Core;
using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Views.Sidebar;

/// Lets sidebar tiles be dragged onto the canvas: shapes and text styles carry a
/// <see cref="Editor.DragPayload"/> string, logos carry their file (as the Mac's tiles do).
/// Clicking still works: a drag only starts once the pointer has moved a few pixels.
public static class SidebarDrag
{
    /// Text the canvas turns into a shape or text box where it is dropped.
    public static readonly DependencyProperty PayloadProperty = DependencyProperty.RegisterAttached(
        "Payload", typeof(string), typeof(SidebarDrag), new PropertyMetadata(null, Attach));

    /// A file dropped like a file from File Explorer (logos).
    public static readonly DependencyProperty FilePathProperty = DependencyProperty.RegisterAttached(
        "FilePath", typeof(string), typeof(SidebarDrag), new PropertyMetadata(null, Attach));

    static readonly DependencyProperty StartProperty = DependencyProperty.RegisterAttached(
        "Start", typeof(Point?), typeof(SidebarDrag));

    public static string? GetPayload(DependencyObject element) => (string?)element.GetValue(PayloadProperty);
    public static void SetPayload(DependencyObject element, string? value) => element.SetValue(PayloadProperty, value);
    public static string? GetFilePath(DependencyObject element) => (string?)element.GetValue(FilePathProperty);
    public static void SetFilePath(DependencyObject element, string? value) => element.SetValue(FilePathProperty, value);

    static void Attach(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element) return;
        element.PreviewMouseLeftButtonDown -= Pressed;
        element.PreviewMouseMove -= Moved;
        element.PreviewMouseLeftButtonUp -= Released;
        element.PreviewMouseLeftButtonDown += Pressed;
        element.PreviewMouseMove += Moved;
        element.PreviewMouseLeftButtonUp += Released;
    }

    static void Pressed(object sender, MouseButtonEventArgs e)
    {
        if (sender is UIElement element) element.SetValue(StartProperty, e.GetPosition(element));
    }

    static void Released(object sender, MouseButtonEventArgs e)
    {
        if (sender is UIElement element) element.ClearValue(StartProperty);
    }

    static void Moved(object sender, MouseEventArgs e)
    {
        if (sender is not UIElement element || element.GetValue(StartProperty) is not Point start) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            element.ClearValue(StartProperty);
            return;
        }
        var delta = e.GetPosition(element) - start;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }
        element.ClearValue(StartProperty);
        var data = new DataObject();
        if (GetFilePath(element) is { Length: > 0 } path)
        {
            data.SetData(DataFormats.FileDrop, new[] { path });
        }
        else if (GetPayload(element) is { Length: > 0 } payload)
        {
            data.SetData(DataFormats.UnicodeText, payload);
            data.SetData(DataFormats.Text, payload);
        }
        else
        {
            return;
        }
        // Let go of the button so it doesn't also count as a click.
        if (element is ButtonBase { IsMouseCaptured: true } button) button.ReleaseMouseCapture();
        DragDrop.DoDragDrop(element, data, DragDropEffects.Copy);
        e.Handled = true;
    }
}

/// A Shapes panel tile's picture, drawn by Core's renderer at the screen's resolution. Lines and
/// arrows take the theme's text colour (so they show in dark mode and high contrast); filled
/// shapes are brand blue, as on the Mac.
public sealed class ShapeTilePreview : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(ShapeKind), typeof(ShapeTilePreview), new FrameworkPropertyMetadata(ShapeKind.Rectangle, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty InkProperty = DependencyProperty.Register(
        nameof(Ink), typeof(Brush), typeof(ShapeTilePreview), new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));

    const double TileWidth = 64;
    static readonly Dictionary<(ShapeKind, double), BitmapSource?> Cache = [];

    public ShapeTilePreview()
    {
        SetResourceReference(InkProperty, "TextFillColorPrimaryBrush");
        IsHitTestVisible = false;
    }

    public ShapeKind Kind
    {
        get => (ShapeKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    /// Colour of lines and arrows.
    public Brush Ink
    {
        get => (Brush)GetValue(InkProperty);
        set => SetValue(InkProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) => new(TileWidth + 6, PanelPreviews.ShapeTileSide + 6);

    protected override void OnRender(DrawingContext dc)
    {
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX * 2;
        var key = (Kind, scale);
        if (!Cache.TryGetValue(key, out var bitmap))
        {
            using var image = PanelPreviews.ShapeTile(Kind, TileWidth, scale, RGBAColor.Black);
            bitmap = image is null ? null : SkiaBitmaps.ToFrozenBitmap(image, 96 * scale);
            Cache[key] = bitmap;
        }
        if (bitmap is null) return;
        var size = new Size(bitmap.Width, bitmap.Height);
        var rect = new Rect(new Point((ActualWidth - size.Width) / 2, (ActualHeight - size.Height) / 2), size);
        if (Kind.IsOpen())
        {
            dc.PushOpacityMask(new ImageBrush(bitmap));
            dc.DrawRectangle(Ink, null, rect);
            dc.Pop();
        }
        else
        {
            dc.DrawImage(bitmap, rect);
        }
    }
}

/// A Text panel tile → its preset drawn by Core's renderer (sharp at up to 200% display scaling).
public sealed class TextStyleImageConverter : IValueConverter
{
    static readonly Dictionary<string, BitmapSource?> Cache = [];

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not TextStyleTile tile) return null;
        var key = $"{tile.Preset.Id}|{tile.PreviewSize}";
        if (!Cache.TryGetValue(key, out var bitmap))
        {
            using var image = PanelPreviews.TextPresetTile(tile.Preset, tile.PreviewSize, 2);
            bitmap = image is null ? null : SkiaBitmaps.ToFrozenBitmap(image, 192);
            Cache[key] = bitmap;
        }
        return bitmap;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// A Frames panel tile → its frame holding the sample landscape, drawn by Core's renderer (sharp
/// at up to 200% display scaling).
public sealed class FrameTileImageConverter : IValueConverter
{
    static readonly Dictionary<string, BitmapSource?> Cache = [];

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not FrameTile tile) return null;
        if (!Cache.TryGetValue(tile.Preset.Id, out var bitmap))
        {
            var image = FramePreviews.Image(tile.Preset, 2);
            bitmap = image is null ? null : SkiaBitmaps.ToFrozenBitmap(image, 192);
            Cache[tile.Preset.Id] = bitmap;
        }
        return bitmap;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

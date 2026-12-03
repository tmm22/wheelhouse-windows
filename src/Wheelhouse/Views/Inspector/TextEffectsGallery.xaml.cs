using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using Wheelhouse.Controls;
using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Views.Inspector;

/// The Text effects section of the text inspector, and of the inspector for several texts (the
/// Mac's TextEffectsSection and MultiTextInspector gallery).
public partial class TextEffectsGallery : UserControl
{
    public TextEffectsGallery() => InitializeComponent();
}

/// A text effects tile's picture: "Ag" with the tile's effect, drawn by the app's own renderer at
/// twice the tile's size (each style is drawn once and shared by every window).
public sealed class TextEffectImageConverter : IValueConverter
{
    static readonly Dictionary<int, BitmapSource?> Cache = [];

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not TextEffectTile tile) return null;
        int key = tile.Style is { } style ? (int)style : -1;
        if (!Cache.TryGetValue(key, out var bitmap))
        {
            using var image = PanelPreviews.EffectTile(tile.Style, 2);
            bitmap = image is null ? null : SkiaBitmaps.ToFrozenBitmap(image, 192);
            Cache[key] = bitmap;
        }
        return bitmap;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace Wheelhouse.Controls;

/// SkiaSharp images as WPF bitmaps, safe to make on any thread (unlike
/// <see cref="Imaging.BitmapConversion.ToBitmapSource"/>, which needs the UI thread).
public static class SkiaBitmaps
{
    static readonly ConditionalWeakTable<SKImage, BitmapSource> Cache = new();

    /// A frozen bitmap of <paramref name="image"/> with <paramref name="dpi"/> dots per inch (192 makes
    /// a 2× picture show at half its pixel size).
    public static BitmapSource ToFrozenBitmap(SKImage image, double dpi = 96)
    {
        var info = new SKImageInfo(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var pixels = new byte[info.BytesSize];
        unsafe
        {
            fixed (byte* p = pixels)
            {
                if (!image.ReadPixels(info, (IntPtr)p, info.RowBytes, 0, 0))
                {
                    throw new InvalidOperationException("The picture couldn't be read.");
                }
            }
        }
        var bitmap = BitmapSource.Create(image.Width, image.Height, dpi, dpi, PixelFormats.Pbgra32, null, pixels, info.RowBytes);
        bitmap.Freeze();
        return bitmap;
    }

    /// The bitmap for <paramref name="image"/>, made once per image (logo thumbnails are shared
    /// by every window).
    public static BitmapSource Cached(SKImage image) => Cache.GetValue(image, i => ToFrozenBitmap(i));
}

/// Shows an SKImage (such as a logo thumbnail) in an Image element.
public sealed class SkiaImageConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        try
        {
            return value switch
            {
                SKImage image => SkiaBitmaps.Cached(image),
                ImageSource source => source,
                _ => null,
            };
        }
        catch (InvalidOperationException)
        {
            return null; // the tile shows its placeholder icon
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

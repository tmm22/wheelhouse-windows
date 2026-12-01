using System.Windows.Media.Imaging;
using SkiaSharp;
using SkiaSharp.Views.WPF;

namespace Wheelhouse.Imaging;

/// SkiaSharp images as WPF bitmaps.
public static class BitmapConversion
{
    /// A frozen (thread-safe, read-only) WPF bitmap of <paramref name="image"/>. Call on the UI thread.
    public static BitmapSource ToBitmapSource(SKImage image)
    {
        var bitmap = image.ToWriteableBitmap();
        bitmap.Freeze();
        return bitmap;
    }

    /// Encodes a WPF bitmap (for example one pasted from another app) as PNG.
    public static byte[] ToPng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new System.IO.MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}

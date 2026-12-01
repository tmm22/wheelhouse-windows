using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace Wheelhouse.Imaging;

/// Decodes images with the Windows Imaging Component, which reads formats SkiaSharp can't
/// (HEIC and WebP with the Store extensions, JPEG XR, unusual TIFFs, icons…). It is the fallback
/// behind the Core image importer, the Windows counterpart of the Mac's ImageIO.
public static class WicImageDecoder
{
    /// The first frame, turned upright by its EXIF orientation and limited to
    /// <paramref name="maxPixelSize"/> on its longest side, or null if Windows can't read it.
    public static SKImage? Decode(byte[] data, int? maxPixelSize = null)
    {
        try
        {
            using var stream = new MemoryStream(data, writable: false);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
                                               BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) return null;
            BitmapSource frame = decoder.Frames[0];
            frame = ApplyOrientation(frame, Orientation(frame));
            if (maxPixelSize is int max && max > 0 && Math.Max(frame.PixelWidth, frame.PixelHeight) > max)
            {
                double scale = (double)max / Math.Max(frame.PixelWidth, frame.PixelHeight);
                frame = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
            }
            var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            int width = converted.PixelWidth, height = converted.PixelHeight, stride = width * 4;
            var pixels = new byte[stride * height];
            converted.CopyPixels(pixels, stride, 0);
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
            return SKImage.FromPixelCopy(info, pixels, stride);
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or ArgumentException or COMException
                                       or InvalidOperationException or OverflowException or IOException)
        {
            return null;
        }
    }

    /// Decodes and re-encodes as PNG (used for bitmaps pasted from other apps).
    public static byte[]? ToPng(byte[] data)
    {
        using var image = Decode(data);
        using var png = image?.Encode(SKEncodedImageFormat.Png, 100);
        return png?.ToArray();
    }

    static int Orientation(BitmapSource frame)
    {
        try
        {
            return (frame.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation") is ushort value ? value : 1;
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or COMException)
        {
            return 1;
        }
    }

    /// EXIF orientations 2–8 as flips and quarter turns.
    static BitmapSource ApplyOrientation(BitmapSource frame, int orientation)
    {
        Transform? transform = orientation switch
        {
            2 => new ScaleTransform(-1, 1),
            3 => new RotateTransform(180),
            4 => new ScaleTransform(1, -1),
            5 => new TransformGroup { Children = { new RotateTransform(90), new ScaleTransform(-1, 1) } },
            6 => new RotateTransform(90),
            7 => new TransformGroup { Children = { new RotateTransform(270), new ScaleTransform(-1, 1) } },
            8 => new RotateTransform(270),
            _ => null,
        };
        return transform is null ? frame : new TransformedBitmap(frame, transform);
    }
}

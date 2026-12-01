namespace Wheelhouse.Imaging;

/// Plugs Windows-only imaging into the cross-platform Core.
public static class PlatformImaging
{
    /// Registers <see cref="WicImageDecoder"/> (Windows Imaging Component: TIFF, HEIC with the
    /// HEIF extension, JPEG XR, DDS…) as the fallback for formats SkiaSharp can't read.
    public static void Register()
    {
        Wheelhouse.Core.ImageImport.PlatformDecoder = data => WicImageDecoder.Decode(data);
    }
}

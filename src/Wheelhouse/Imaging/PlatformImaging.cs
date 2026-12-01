namespace Wheelhouse.Imaging;

/// Plugs Windows-only imaging into the cross-platform Core.
public static class PlatformImaging
{
    /// Registers <see cref="WicImageDecoder"/> as the Core image importer's fallback decoder.
    /// The hook, ImageImport.PlatformDecoder, comes with the Core imaging port; until then this is
    /// compiled out (see WHEELHOUSE_PLATFORM_DECODER in Wheelhouse.csproj) and imports use SkiaSharp alone.
    public static void Register()
    {
#if WHEELHOUSE_PLATFORM_DECODER
        Wheelhouse.Core.ImageImport.PlatformDecoder = WicImageDecoder.Decode;
#endif
    }
}

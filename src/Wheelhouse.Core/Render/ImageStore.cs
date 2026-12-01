using SkiaSharp;

namespace Wheelhouse.Core;

// CONTRACT STUB — owned by the rendering port. Keep these signatures; add members freely.

/// Normalises imported image files.
public static class ImageImport
{
    /// Images larger than this (longest side, in pixels) are downscaled on import.
    public const int MaxPixelSide = 8192;

    public sealed record Prepared(byte[] Data, SizeD PixelSize);

    /// Applies EXIF orientation, caps the size and converts uncommon formats to PNG/JPEG
    /// (so SVG and other apps can read embedded images). Throws <see cref="ImageImportException"/>.
    public static Prepared Prepare(byte[] data) => throw new NotImplementedException();

    /// Pixel size after EXIF orientation, or null if unreadable.
    public static SizeD? PixelSize(byte[] data) => throw new NotImplementedException();

    public static byte[]? EncodePng(SKImage image) => throw new NotImplementedException();
    public static byte[]? EncodeJpeg(SKImage image, double quality) => throw new NotImplementedException();

    /// Decodes (EXIF-oriented) to a raster image, optionally limiting the longest side.
    public static SKImage? Decode(byte[] data, int? maxPixelSize = null) => throw new NotImplementedException();
}

public sealed class ImageImportException : Exception
{
    public ImageImportException() : base("The image could not be read.") { }
}

/// Thread-safe cache of decoded (and cut-out) images.
public sealed class ImageStore
{
    public static ImageStore Shared { get; } = new();

    /// The image as displayed: decoded, with its cut-out mask applied.
    /// <paramref name="maxPixelSize"/> limits the longest side (null = full resolution).
    public SKImage? Image(ImageContent content, IReadOnlyDictionary<Guid, byte[]> assets, int? maxPixelSize = null) =>
        throw new NotImplementedException();

    public void RemoveAll() => throw new NotImplementedException();

    /// Returns <paramref name="image"/> with <paramref name="mask"/> (greyscale, white = opaque) applied as alpha.
    public static SKImage? ApplyMask(SKImage mask, SKImage image) => throw new NotImplementedException();
}

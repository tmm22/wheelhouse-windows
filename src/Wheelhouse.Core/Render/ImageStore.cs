using SkiaSharp;

namespace Wheelhouse.Core;

/// Normalises imported image files.
public static class ImageImport
{
    /// Images larger than this (longest side, in pixels) are downscaled on import.
    public const int MaxPixelSide = 8192;

    public sealed record Prepared(byte[] Data, SizeD PixelSize);

    /// Decoder for formats SkiaSharp can't read itself (the Windows app plugs in WIC for TIFF, HEIC…).
    /// It returns the image upright (orientation already applied), or null if it can't read the data.
    /// Used by <see cref="Decode"/>, <see cref="Prepare"/> and <see cref="PixelSize"/>.
    public static Func<byte[], SKImage?>? PlatformDecoder { get; set; }

    /// Applies EXIF orientation, caps the size and converts uncommon formats to PNG/JPEG
    /// (so SVG and other apps can read embedded images). Throws <see cref="ImageImportException"/>.
    public static Prepared Prepare(byte[] data)
    {
        SKImage? image;
        bool hasAlpha;
        using (var codec = CreateCodec(data))
        {
            if (codec is not null)
            {
                var info = codec.Info;
                int width = info.Width, height = info.Height;
                bool keepAsIs = codec.EncodedFormat is SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg &&
                                codec.EncodedOrigin is SKEncodedOrigin.TopLeft &&
                                Math.Max(width, height) <= MaxPixelSide && width > 0 && height > 0;
                if (keepAsIs) return new Prepared(data, new SizeD(width, height));
                image = Decode(codec, Math.Min(Math.Max(Math.Max(width, height), 1), MaxPixelSide));
                hasAlpha = info.AlphaType != SKAlphaType.Opaque;
            }
            else
            {
                image = PlatformDecode(data, MaxPixelSide);
                hasAlpha = image is not null && HasTransparentPixels(image);
            }
        }
        if (image is null) throw new ImageImportException();
        using (image)
        {
            var encoded = hasAlpha ? EncodePng(image) : EncodeJpeg(image, 0.92);
            if (encoded is null) throw new ImageImportException();
            return new Prepared(encoded, new SizeD(image.Width, image.Height));
        }
    }

    /// Pixel size after EXIF orientation, or null if unreadable.
    public static SizeD? PixelSize(byte[] data)
    {
        using var codec = CreateCodec(data);
        if (codec is not null)
        {
            var info = codec.Info;
            if (info.Width <= 0 || info.Height <= 0) return null;
            return SwapsAxes(codec.EncodedOrigin) ? new SizeD(info.Height, info.Width) : new SizeD(info.Width, info.Height);
        }
        using var image = PlatformDecode(data, null);
        return image is null ? null : new SizeD(image.Width, image.Height);
    }

    public static byte[]? EncodePng(SKImage image)
    {
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data?.ToArray();
    }

    public static byte[]? EncodeJpeg(SKImage image, double quality)
    {
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, (int)Math.Round(Math.Clamp(quality, 0, 1) * 100));
        return data?.ToArray();
    }

    /// Decodes (EXIF-oriented) to a raster image, optionally limiting the longest side.
    /// Embedded colour profiles are converted to sRGB; greyscale images stay greyscale.
    public static SKImage? Decode(byte[] data, int? maxPixelSize = null)
    {
        using var codec = CreateCodec(data);
        return codec is not null ? Decode(codec, maxPixelSize) : PlatformDecode(data, maxPixelSize);
    }

    // MARK: - Decoding

    static SKCodec? CreateCodec(byte[] data)
    {
        if (data.Length == 0) return null;
        using var skData = SKData.CreateCopy(data);
        return SKCodec.Create(skData);
    }

    static SKImage? PlatformDecode(byte[] data, int? maxPixelSize)
    {
        var decoder = PlatformDecoder;
        if (decoder is null) return null;
        SKImage? image;
        try { image = decoder(data); }
        catch (Exception) { return null; }
        if (image is null) return null;
        var raster = image.ToRasterImage(true) ?? image;
        if (!ReferenceEquals(raster, image)) image.Dispose();
        if (maxPixelSize is { } max && Math.Max(raster.Width, raster.Height) > max)
        {
            using var bitmap = ToBitmap(raster);
            raster.Dispose();
            if (bitmap is null) return null;
            using var scaled = Downscale(bitmap, max);
            return Finish(scaled);
        }
        return raster;
    }

    static SKImage? Decode(SKCodec codec, int? maxPixelSize)
    {
        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0) return null;
        bool gray = info.ColorType == SKColorType.Gray8;
        var alpha = info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul;
        int longest = Math.Max(info.Width, info.Height);
        int? limit = maxPixelSize is { } m && m > 0 && m < longest ? m : null;

        // Let the codec do most of the downscaling when it can (JPEG decodes at 1/2, 1/4, 1/8).
        var decodeSize = new SKSizeI(info.Width, info.Height);
        if (limit is { } l)
        {
            var scaled = codec.GetScaledDimensions((float)l / longest);
            if (Math.Max(scaled.Width, scaled.Height) >= l) decodeSize = scaled;
        }
        var target = new SKImageInfo(decodeSize.Width, decodeSize.Height, gray ? SKColorType.Gray8 : SKColorType.Rgba8888,
                                     gray ? SKAlphaType.Opaque : alpha, SKColorSpace.CreateSrgb());
        var bitmap = new SKBitmap(target);
        var result = codec.GetPixels(target, bitmap.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            bitmap.Dispose();
            return null;
        }
        if (limit is { } max && Math.Max(bitmap.Width, bitmap.Height) > max)
        {
            var smaller = Downscale(bitmap, max);
            bitmap.Dispose();
            bitmap = smaller;
        }
        if (codec.EncodedOrigin is not (SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default))
        {
            var upright = Orient(bitmap, codec.EncodedOrigin);
            bitmap.Dispose();
            bitmap = upright;
        }
        using (bitmap) return Finish(bitmap);
    }

    static SKImage Finish(SKBitmap bitmap)
    {
        bitmap.SetImmutable();
        return SKImage.FromPixelCopy(bitmap.PeekPixels());
    }

    static SKBitmap? ToBitmap(SKImage image)
    {
        var bitmap = new SKBitmap(new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb()));
        if (image.ReadPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes, 0, 0)) return bitmap;
        bitmap.Dispose();
        return null;
    }

    /// High-quality downscale so the longest side is <paramref name="maxSide"/>: halving steps with
    /// bilinear filtering (a box filter, in effect), then a final Mitchell cubic resample.
    static SKBitmap Downscale(SKBitmap source, int maxSide)
    {
        int longest = Math.Max(source.Width, source.Height);
        double scale = (double)maxSide / longest;
        int finalW = Math.Max(1, (int)Math.Round(source.Width * scale));
        int finalH = Math.Max(1, (int)Math.Round(source.Height * scale));
        var current = source;
        while (current.Width / 2 >= finalW * 2 && current.Height / 2 >= finalH * 2)
        {
            var half = new SKBitmap(current.Info.WithSize(current.Width / 2, current.Height / 2));
            using (var src = current.PeekPixels())
            using (var dst = half.PeekPixels())
                src.ScalePixels(dst, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
            if (!ReferenceEquals(current, source)) current.Dispose();
            current = half;
        }
        var result = new SKBitmap(current.Info.WithSize(finalW, finalH));
        using (var src = current.PeekPixels())
        using (var dst = result.PeekPixels())
            src.ScalePixels(dst, new SKSamplingOptions(SKCubicResampler.Mitchell));
        if (!ReferenceEquals(current, source)) current.Dispose();
        return result;
    }

    static bool SwapsAxes(SKEncodedOrigin origin) =>
        origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

    /// Redraws a bitmap stored with an EXIF orientation so it is upright.
    static SKBitmap Orient(SKBitmap source, SKEncodedOrigin origin)
    {
        float w = source.Width, h = source.Height;
        bool swap = SwapsAxes(origin);
        var info = new SKImageInfo(swap ? source.Height : source.Width, swap ? source.Width : source.Height, SKColorType.Rgba8888,
                                   source.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul, SKColorSpace.CreateSrgb());
        // x' = ScaleX·x + SkewX·y + TransX, y' = SkewY·x + ScaleY·y + TransY.
        var matrix = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => SKMatrix.Identity,
        };
        var result = new SKBitmap(info);
        using var canvas = new SKCanvas(result);
        canvas.Clear(SKColors.Transparent);
        canvas.SetMatrix(matrix);
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest), null);
        canvas.Flush();
        return result;
    }

    static bool HasTransparentPixels(SKImage image)
    {
        if (image.AlphaType == SKAlphaType.Opaque) return false;
        using var bitmap = ToBitmap(image);
        if (bitmap is null) return true;
        var pixels = bitmap.GetPixelSpan();
        for (int i = 3; i < pixels.Length; i += 4)
            if (pixels[i] != 255) return true;
        return false;
    }
}

public sealed class ImageImportException : Exception
{
    public ImageImportException() : base("The image could not be read.") { }
}

/// Thread-safe cache of decoded (and cut-out) images, least recently used dropped first once the
/// decoded pixels exceed the cost limit. Images handed out stay valid after they leave the cache.
public sealed class ImageStore
{
    public static ImageStore Shared { get; } = new();

    sealed record Entry(string Key, SKImage Image, long Cost);

    readonly object gate = new();
    readonly Dictionary<string, LinkedListNode<Entry>> entries = new();
    readonly LinkedList<Entry> recency = new();
    long totalCost;

    /// Bytes of decoded pixels kept before older images are dropped.
    public long CostLimit { get; }

    public ImageStore(long costLimit = 1_200_000_000) { CostLimit = costLimit; }

    /// The image as displayed: decoded, with its cut-out mask applied.
    /// <paramref name="maxPixelSize"/> limits the longest side (null = full resolution).
    public SKImage? Image(ImageContent content, IReadOnlyDictionary<Guid, byte[]> assets, int? maxPixelSize = null)
    {
        int longest = (int)Math.Max(content.PixelSize.Width, content.PixelSize.Height);
        int? limit = maxPixelSize is { } m && m < longest ? m : null;
        var key = $"{content.AssetId}|{content.MaskAssetId?.ToString() ?? "-"}|{limit ?? 0}";
        lock (gate)
        {
            if (entries.TryGetValue(key, out var node))
            {
                recency.Remove(node);
                recency.AddFirst(node);
                return node.Value.Image;
            }
        }
        if (!assets.TryGetValue(content.AssetId, out var data)) return null;
        var image = ImageImport.Decode(data, limit);
        if (image is null) return null;
        if (content.MaskAssetId is { } maskId && assets.TryGetValue(maskId, out var maskData))
        {
            using var mask = ImageImport.Decode(maskData, limit);
            if (mask is not null && ApplyMask(mask, image) is { } composited)
            {
                image.Dispose();
                image = composited;
            }
        }
        long cost = (long)image.Width * image.Height * 4;
        lock (gate)
        {
            if (entries.TryGetValue(key, out var existing))
            {
                image.Dispose();
                return existing.Value.Image;
            }
            entries[key] = recency.AddFirst(new Entry(key, image, cost));
            totalCost += cost;
            while (totalCost > CostLimit && recency.Count > 1)
            {
                var last = recency.Last!;
                recency.RemoveLast();
                entries.Remove(last.Value.Key);
                totalCost -= last.Value.Cost;
            }
        }
        return image;
    }

    public void RemoveAll()
    {
        lock (gate)
        {
            entries.Clear();
            recency.Clear();
            totalCost = 0;
        }
    }

    /// Returns <paramref name="image"/> with <paramref name="mask"/> (greyscale, white = opaque) applied as alpha.
    /// The mask is stretched to the image's size. A colour mask with transparency uses its alpha
    /// channel instead (like the Mac's MaskBitmap).
    public static SKImage? ApplyMask(SKImage mask, SKImage image)
    {
        int w = image.Width, h = image.Height;
        if (w <= 0 || h <= 0 || mask.Width <= 0 || mask.Height <= 0) return null;
        using var coverage = MaskCoverage(mask);
        if (coverage is null) return null;
        var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb());
        using var surface = SKSurface.Create(info);
        if (surface is null) return null;
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        var rect = new SKRect(0, 0, w, h);
        var sampling = coverage.Width == w && coverage.Height == h
            ? new SKSamplingOptions(SKFilterMode.Nearest)
            : new SKSamplingOptions(SKCubicResampler.Mitchell);
        using (var paint = new SKPaint { Color = SKColors.Black })
            canvas.DrawImage(coverage, rect, sampling, paint);
        using (var paint = new SKPaint { BlendMode = SKBlendMode.SrcIn })
            canvas.DrawImage(image, rect, new SKSamplingOptions(SKFilterMode.Nearest), paint);
        canvas.Flush();
        return surface.Snapshot();
    }

    /// The mask as an alpha-only image: grey level, or alpha for colour images with transparency.
    static SKImage? MaskCoverage(SKImage mask)
    {
        bool useAlpha = mask.AlphaType != SKAlphaType.Opaque && mask.ColorType != SKColorType.Gray8;
        var readInfo = new SKImageInfo(mask.Width, mask.Height, useAlpha ? SKColorType.Alpha8 : SKColorType.Gray8,
                                       useAlpha ? SKAlphaType.Premul : SKAlphaType.Opaque, useAlpha ? null : SKColorSpace.CreateSrgb());
        var bytes = new byte[mask.Width * mask.Height];
        unsafe
        {
            fixed (byte* p = bytes)
            {
                if (!mask.ReadPixels(readInfo, (IntPtr)p, mask.Width, 0, 0)) return null;
            }
        }
        var alphaInfo = new SKImageInfo(mask.Width, mask.Height, SKColorType.Alpha8, SKAlphaType.Premul);
        return SKImage.FromPixelCopy(alphaInfo, bytes, mask.Width);
    }
}

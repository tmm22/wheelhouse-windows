using System.Buffers.Binary;
using System.Numerics;
using SkiaSharp;

namespace Wheelhouse.Core;

/// An 8-bit single-channel mask (0 = transparent, 255 = opaque), row-major, top row first.
///
/// Unlike the Mac version's value type this is a class: operations return new masks, and only the
/// indexer and <see cref="PaintStroke"/> change a mask in place, so call <see cref="Copy"/> before
/// painting into a mask that is shared. <c>==</c> compares size and pixels.
public sealed class MaskBitmap : IEquatable<MaskBitmap>
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }

    public MaskBitmap(int width, int height, byte fill = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        Width = width;
        Height = height;
        Pixels = new byte[width * height];
        if (fill != 0) Array.Fill(Pixels, fill);
    }

    public MaskBitmap(int width, int height, byte[] pixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        if (pixels.Length != width * height) throw new ArgumentException("A mask needs width × height pixels.", nameof(pixels));
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    /// Reads a mask from an image. Greyscale images use their grey value; images with alpha use alpha.
    /// The mask is scaled to <paramref name="width"/> × <paramref name="height"/> when given.
    public static MaskBitmap? FromImage(SKImage image, int? width = null, int? height = null) =>
        FromImage(image, width, height, grayWithAlpha: false);

    /// Decodes a mask from PNG (or any image) data; see <see cref="FromImage(SKImage, int?, int?)"/>.
    public static MaskBitmap? FromPng(byte[] pngData, int? width = null, int? height = null)
    {
        using var image = SKImage.FromEncodedData(pngData);
        if (image is null) return null;
        return FromImage(image, width, height, grayWithAlpha: IsGrayAlphaPng(pngData));
    }

    static MaskBitmap? FromImage(SKImage image, int? width, int? height, bool grayWithAlpha)
    {
        int w = width ?? image.Width, h = height ?? image.Height;
        if (w <= 0 || h <= 0 || image.Width <= 0 || image.Height <= 0) return null;
        byte[]? values;
        if (image.ColorType == SKColorType.Gray8)
        {
            values = ImagePixels.ReadGray(image);
        }
        else if (image.AlphaType != SKAlphaType.Opaque && !grayWithAlpha)
        {
            // Keep the alpha channel.
            var rgba = ImagePixels.ReadRgba(image, SKAlphaType.Premul);
            if (rgba is null) return null;
            values = new byte[image.Width * image.Height];
            for (int i = 0; i < values.Length; i++) values[i] = rgba[i * 4 + 3];
        }
        else
        {
            // Colour (or grey + alpha) drawn into a grey context over black, as Core Graphics does.
            var rgba = ImagePixels.ReadRgba(image, SKAlphaType.Premul);
            if (rgba is null) return null;
            values = new byte[image.Width * image.Height];
            for (int i = 0; i < values.Length; i++) values[i] = ImagePixels.Gray(rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2]);
        }
        if (values is null) return null;
        var mask = new MaskBitmap(image.Width, image.Height, values);
        return w == mask.Width && h == mask.Height ? mask : mask.Resized(w, h);
    }

    /// PNG colour type 4 (grey + alpha) — Skia decodes it as RGBA, so check the header.
    static bool IsGrayAlphaPng(byte[] data) =>
        data.Length > 25 && BinaryPrimitives.ReadUInt64BigEndian(data) == 0x89504E470D0A1A0A && data[25] == 4;

    public byte this[int x, int y]
    {
        get => Pixels[y * Width + x];
        set => Pixels[y * Width + x] = value;
    }

    /// Independent copy.
    public MaskBitmap Copy() => new(Width, Height, (byte[])Pixels.Clone());

    /// Greyscale image without alpha (white = opaque), suitable for applying as a mask.
    public SKImage? ToImage()
    {
        if (Width == 0 || Height == 0) return null;
        return SKImage.FromPixelCopy(new SKImageInfo(Width, Height, SKColorType.Gray8, SKAlphaType.Opaque), Pixels, Width);
    }

    /// 8-bit greyscale PNG.
    public byte[]? PngData()
    {
        using var image = ToImage();
        using var data = image?.Encode(SKEncodedImageFormat.Png, 100);
        return data?.ToArray();
    }

    /// Converts any image to an 8-bit greyscale image without alpha (see <see cref="FromImage(SKImage, int?, int?)"/>).
    public static SKImage? GrayImage(SKImage image) => FromImage(image)?.ToImage();

    /// Fraction of pixels that are mostly opaque.
    public double Coverage
    {
        get
        {
            if (Pixels.Length == 0) return 0;
            long count = 0;
            foreach (var p in Pixels) if (p >= 128) count++;
            return (double)count / Pixels.Length;
        }
    }

    public bool IsFullyOpaque => !Pixels.AsSpan().ContainsAnyExcept((byte)255);

    // MARK: Operations

    /// Grows (positive) or shrinks (negative) the opaque area by <paramref name="amount"/> pixels
    /// using morphology (a square (2·|amount| + 1)² neighbourhood).
    public MaskBitmap Shifted(int amount)
    {
        if (amount == 0 || Width <= 0 || Height <= 0) return Copy();
        return new MaskBitmap(Width, Height, MaskFilters.Morphology(Pixels, Width, Height, Math.Abs(amount), maximum: amount > 0));
    }

    /// Softens edges with an approximate Gaussian (three box passes).
    public MaskBitmap Feathered(double radius)
    {
        if (!(radius >= 0.5) || Width <= 0 || Height <= 0) return Copy();
        int size = (int)Math.Round(radius, MidpointRounding.AwayFromZero) * 2 + 1;
        return new MaskBitmap(Width, Height, MaskFilters.BoxBlur(Pixels, Width, Height, size, passes: 3));
    }

    /// Paints a round-capped stroke from <paramref name="a"/> to <paramref name="b"/> (pixel
    /// coordinates, top-left origin) with the given value.
    public void PaintStroke(PointD a, PointD b, double radius, byte value)
    {
        if (!(radius > 0)) return;
        int minX = Math.Max(0, (int)Math.Floor(Math.Min(a.X, b.X) - radius));
        int maxX = Math.Min(Width - 1, (int)Math.Ceiling(Math.Max(a.X, b.X) + radius));
        int minY = Math.Max(0, (int)Math.Floor(Math.Min(a.Y, b.Y) - radius));
        int maxY = Math.Min(Height - 1, (int)Math.Ceiling(Math.Max(a.Y, b.Y) + radius));
        if (minX > maxX || minY > maxY) return;
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double lengthSquared = dx * dx + dy * dy;
        double r2 = radius * radius;
        for (int y = minY; y <= maxY; y++)
        {
            double py = y + 0.5;
            int row = y * Width;
            for (int x = minX; x <= maxX; x++)
            {
                double px = x + 0.5;
                double t = 0;
                if (lengthSquared > 0) t = Math.Clamp(((px - a.X) * dx + (py - a.Y) * dy) / lengthSquared, 0, 1);
                double cx = a.X + t * dx - px, cy = a.Y + t * dy - py;
                if (cx * cx + cy * cy <= r2) Pixels[row + x] = value;
            }
        }
    }

    /// Combines an automatic mask with brush overrides (128 = no override, 0 = erase, 255 = keep).
    public static MaskBitmap Combine(MaskBitmap baseMask, MaskBitmap overrides)
    {
        RequireSameSize(baseMask, overrides);
        var output = (byte[])baseMask.Pixels.Clone();
        var ov = overrides.Pixels;
        for (int i = 0; i < output.Length; i++)
        {
            byte o = ov[i];
            if (o != 128) output[i] = o > 128 ? (byte)255 : (byte)0;
        }
        return new MaskBitmap(baseMask.Width, baseMask.Height, output);
    }

    /// Per-pixel maximum (union) of two masks of the same size.
    public static MaskBitmap Union(MaskBitmap a, MaskBitmap b)
    {
        RequireSameSize(a, b);
        var output = (byte[])a.Pixels.Clone();
        var other = b.Pixels.AsSpan();
        var o = output.AsSpan();
        int i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            for (; i <= o.Length - Vector<byte>.Count; i += Vector<byte>.Count)
                Vector.Max(new Vector<byte>(o[i..]), new Vector<byte>(other[i..])).CopyTo(o[i..]);
        }
        for (; i < o.Length; i++) if (other[i] > o[i]) o[i] = other[i];
        return new MaskBitmap(a.Width, a.Height, output);
    }

    /// High-quality resize (used to bring low-resolution masks up to image size).
    public MaskBitmap Resized(int width, int height)
    {
        if (width == Width && height == Height) return Copy();
        if (width <= 0 || height <= 0 || Width == 0 || Height == 0) return new MaskBitmap(Math.Max(0, width), Math.Max(0, height));
        return new MaskBitmap(width, height, Resampler.Resize(Pixels, Width, Height, width, height));
    }

    static void RequireSameSize(MaskBitmap a, MaskBitmap b)
    {
        if (a.Width != b.Width || a.Height != b.Height) throw new ArgumentException("Masks must be the same size.");
    }

    // MARK: Equality

    public bool Equals(MaskBitmap? other) =>
        other is not null && (ReferenceEquals(this, other) ||
            (Width == other.Width && Height == other.Height && Pixels.AsSpan().SequenceEqual(other.Pixels)));

    public override bool Equals(object? obj) => obj is MaskBitmap other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Width, Height);

    public static bool operator ==(MaskBitmap? a, MaskBitmap? b) => a is null ? b is null : a.Equals(b);
    public static bool operator !=(MaskBitmap? a, MaskBitmap? b) => !(a == b);
}

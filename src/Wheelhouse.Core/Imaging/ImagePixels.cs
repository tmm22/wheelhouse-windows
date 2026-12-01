using SkiaSharp;

namespace Wheelhouse.Core;

/// Reads SkiaSharp images into plain 8-bit RGBA buffers (sRGB, top row first) for pixel work.
internal static class ImagePixels
{
    /// The image's pixels as RGBA bytes, optionally scaled to <paramref name="width"/> ×
    /// <paramref name="height"/> with <paramref name="sampling"/>. Null if Skia can't read the image.
    public static unsafe byte[]? ReadRgba(SKImage image, SKAlphaType alphaType, int? width = null, int? height = null,
                                          SKSamplingOptions? sampling = null)
    {
        int w = width ?? image.Width, h = height ?? image.Height;
        if (w <= 0 || h <= 0) return null;
        var info = new SKImageInfo(w, h, SKColorType.Rgba8888, alphaType, SKColorSpace.CreateSrgb());
        var pixels = new byte[(long)w * h * 4];
        bool ok;
        fixed (byte* p = pixels)
        {
            using var pixmap = new SKPixmap(info, (IntPtr)p, w * 4);
            ok = w == image.Width && h == image.Height
                ? image.ReadPixels(pixmap, 0, 0)
                : image.ScalePixels(pixmap, sampling ?? QualitySampling(image.Width, image.Height, w, h));
        }
        return ok ? pixels : null;
    }

    /// The image's own 8-bit grey values (only for <see cref="SKColorType.Gray8"/> images).
    public static unsafe byte[]? ReadGray(SKImage image)
    {
        var info = new SKImageInfo(image.Width, image.Height, SKColorType.Gray8, SKAlphaType.Opaque);
        var pixels = new byte[(long)image.Width * image.Height];
        bool ok;
        fixed (byte* p = pixels)
        {
            using var pixmap = new SKPixmap(info, (IntPtr)p, image.Width);
            ok = image.ReadPixels(pixmap, 0, 0);
        }
        return ok ? pixels : null;
    }

    /// Smooth sampling for a resize: mipmapped bilinear when shrinking (no aliasing), Mitchell
    /// cubic when enlarging.
    public static SKSamplingOptions QualitySampling(int sourceWidth, int sourceHeight, int width, int height) =>
        width < sourceWidth || height < sourceHeight
            ? new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)
            : new SKSamplingOptions(SKCubicResampler.Mitchell);

    /// sRGB-encoded byte → linear light (0…1).
    public static readonly float[] SrgbToLinear = BuildSrgbToLinear();

    /// Linear light → sRGB-encoded byte, indexed by linear × 4095.
    static readonly byte[] LinearToSrgb = BuildLinearToSrgb();

    /// Grey value of a colour as Core Graphics' device-grey conversion gives it: the colour's
    /// luminance (Rec. 709, linear light) re-encoded with the sRGB curve.
    public static byte Gray(byte r, byte g, byte b)
    {
        if (r == g && g == b) return r;
        float y = 0.2126f * SrgbToLinear[r] + 0.7152f * SrgbToLinear[g] + 0.0722f * SrgbToLinear[b];
        return LinearToSrgb[(int)(Math.Clamp(y, 0, 1) * 4095 + 0.5f)];
    }

    static float[] BuildSrgbToLinear()
    {
        var table = new float[256];
        for (int i = 0; i < 256; i++)
        {
            double c = i / 255.0;
            table[i] = (float)(c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4));
        }
        return table;
    }

    static byte[] BuildLinearToSrgb()
    {
        var table = new byte[4096];
        for (int i = 0; i < 4096; i++)
        {
            double l = i / 4095.0;
            double c = l <= 0.0031308 ? l * 12.92 : 1.055 * Math.Pow(l, 1 / 2.4) - 0.055;
            table[i] = (byte)Math.Clamp((int)Math.Round(c * 255), 0, 255);
        }
        return table;
    }
}

using System.IO.Compression;
using System.Runtime.InteropServices;
using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Core.Tests;

/// Masks and colour key (port of the Mac "Masks and background removal" suite).
public class ImagingTests
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void MorphologyAndFeather()
    {
        var mask = new MaskBitmap(20, 20);
        for (int y = 8; y < 12; y++) for (int x = 8; x < 12; x++) mask[x, y] = 255;
        Assert.Equal(255, mask.Shifted(2)[6, 10]);
        Assert.Equal(0, mask.Shifted(-1)[8, 10]);
        var soft = mask.Feathered(2);
        Assert.True(soft[7, 10] > 0 && soft[7, 10] < 255);
    }

    [Fact]
    public void BrushOverrides()
    {
        var overrides = new MaskBitmap(10, 10, 128);
        overrides.PaintStroke(new PointD(0, 5), new PointD(10, 5), 1.5, 0);
        var combined = MaskBitmap.Combine(new MaskBitmap(10, 10, 255), overrides);
        Assert.Equal(0, combined[5, 5]);
        Assert.Equal(255, combined[5, 0]);
    }

    [Fact]
    public void ColorKeyRemovesBackground()
    {
        // White canvas, blue ring with white inside.
        using var image = TestImages.Draw(40, 40, canvas =>
        {
            canvas.Clear(SKColors.White);
            using var blue = new SKPaint { Color = RGBAColor.BrandBlue.ToSKColor() };
            canvas.DrawRect(10, 10, 20, 20, blue);
            using var white = new SKPaint { Color = SKColors.White };
            canvas.DrawRect(15, 15, 10, 10, white);
        });
        Assert.Equal("#ffffff", BackgroundRemover.DominantEdgeColor(image).HexString);

        var global = BackgroundRemover.ColorKeyMask(image, RGBAColor.White, tolerance: 0.1, contiguous: false, Token);
        Assert.Equal(0, global[2, 2]);
        Assert.Equal(255, global[12, 12]);
        Assert.Equal(0, global[20, 20]);

        var contiguous = BackgroundRemover.ColorKeyMask(image, RGBAColor.White, tolerance: 0.1, contiguous: true, Token);
        Assert.Equal(0, contiguous[2, 2]);
        Assert.Equal(255, contiguous[20, 20]); // enclosed white is kept
    }

    [Fact]
    public async Task ColorKeyRunsInTheBackgroundAndCancels()
    {
        using var image = TestImages.Solid(64, 64, SKColors.White);
        var mask = await BackgroundRemover.ColorKeyMaskAsync(image, RGBAColor.White, 0.1, contiguous: true, TestContext.Current.CancellationToken);
        Assert.Equal(0, mask.Coverage);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            BackgroundRemover.ColorKeyMaskAsync(image, RGBAColor.White, 0.1, contiguous: false, cancelled.Token));
    }

    [Fact]
    public void ColorKeyHasASoftEdgeBand()
    {
        // Greys at increasing distance from the white key: inside the hard threshold, in the soft
        // band, and beyond it.
        byte[] greys = [250, 230, 200, 120];
        using var image = TestImages.Draw(greys.Length, 1, canvas =>
        {
            for (int i = 0; i < greys.Length; i++)
            {
                using var paint = new SKPaint { Color = new SKColor(greys[i], greys[i], greys[i]) };
                canvas.DrawRect(i, 0, 1, 1, paint);
            }
        });
        // tolerance 0.1 → hard 44.17, soft band max(8, 11.04) = 11.04.
        var mask = BackgroundRemover.ColorKeyMask(image, RGBAColor.White, 0.1, contiguous: false, Token);
        Assert.Equal(0, mask[0, 0]);   // distance 8.7
        Assert.Equal(0, mask[1, 0]);   // distance 43.3
        Assert.Equal(255, mask[3, 0]); // distance 233.8
        // distance 95.3 is past the band too; check a pixel inside the band explicitly.
        using var band = TestImages.Solid(1, 1, new SKColor(224, 224, 224)); // distance 53.7
        byte expected = (byte)(255 * (Math.Sqrt(3 * 31 * 31) - 0.1 * 441.7) / Math.Max(8, 0.1 * 441.7 * 0.25));
        Assert.Equal(expected, BackgroundRemover.ColorKeyMask(band, RGBAColor.White, 0.1, contiguous: false, Token)[0, 0]);
    }

    [Fact]
    public void ColorKeyTreatsTransparencyAsBackground()
    {
        using var image = TestImages.Draw(10, 10, canvas =>
        {
            canvas.Clear(SKColors.Transparent);
            using var red = new SKPaint { Color = SKColors.Red };
            canvas.DrawRect(3, 3, 4, 4, red);
        });
        var mask = BackgroundRemover.ColorKeyMask(image, RGBAColor.White, 0, contiguous: true, Token);
        Assert.Equal(0, mask[0, 0]);
        Assert.Equal(255, mask[5, 5]);
        // Faithful to the Mac: transparent borders read as (premultiplied) black.
        Assert.Equal("#000000", BackgroundRemover.DominantEdgeColor(image).HexString);
        Assert.Equal(0, BackgroundRemover.ColorKeyMask(image, new RGBAColor(1, 0, 0), 1, contiguous: false, Token).Coverage);
    }

    [Fact]
    public void DominantEdgeColourPicksTheMostCommonBorderColour()
    {
        using var image = TestImages.Draw(300, 200, canvas =>
        {
            canvas.Clear(new SKColor(0x10, 0x80, 0x20));
            using var paint = new SKPaint { Color = SKColors.Red };
            canvas.DrawRect(0, 0, 300, 10, paint); // top edge only
            canvas.DrawRect(100, 50, 100, 100, paint);
        });
        var color = BackgroundRemover.DominantEdgeColor(image);
        // Quantised to 5 bits per channel.
        Assert.Equal(new RGBAColor(2 / 31.0, 16 / 31.0, 4 / 31.0), color);
    }

    [Fact]
    public void RefineShiftsThenSoftens()
    {
        var mask = new MaskBitmap(40, 40);
        for (int y = 10; y < 30; y++) for (int x = 10; x < 30; x++) mask[x, y] = 255;
        var refined = BackgroundRemover.Refine(mask, edgeShift: 3, feather: 0);
        Assert.Equal(mask.Shifted(3), refined);
        Assert.Equal(255, refined[7, 20]);
        var softened = BackgroundRemover.Refine(mask, edgeShift: -2, feather: 1.5);
        Assert.Equal(mask.Shifted(-2).Feathered(1.5), softened);
        Assert.Equal(0, softened[5, 20]); // three 5-px box passes reach 6 px
        Assert.Equal(255, softened[20, 20]);
    }
}

/// Synthetic test images (committed tests never use real photos).
static class TestImages
{
    public static SKImage Draw(int width, int height, Action<SKCanvas> draw)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb()));
        draw(surface.Canvas);
        return surface.Snapshot();
    }

    public static SKImage Solid(int width, int height, SKColor color) => Draw(width, height, c => c.Clear(color));

    /// A photo-like scene: a noisy sky-to-sand gradient, optionally with an orange disc on the left
    /// and a navy panel on the right.
    public static SKImage Scene(int width, int height, bool objects)
    {
        var random = new Random(42);
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            double t = (double)y / height;
            for (int x = 0; x < width; x++)
            {
                int noise = random.Next(-14, 15), i = (y * width + x) * 4;
                pixels[i] = (byte)Math.Clamp(150 + 70 * t + noise, 0, 255);
                pixels[i + 1] = (byte)Math.Clamp(190 + 20 * t + noise, 0, 255);
                pixels[i + 2] = (byte)Math.Clamp(225 - 90 * t + noise, 0, 255);
                pixels[i + 3] = 255;
            }
        }
        using var background = SKImage.FromPixelCopy(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque), pixels);
        return Draw(width, height, canvas =>
        {
            canvas.DrawImage(background, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
            if (!objects) return;
            using var disc = new SKPaint { Color = RGBAColor.BrandOrange.ToSKColor(), IsAntialias = true };
            canvas.DrawCircle(width * 0.27f, height * 0.55f, height * 0.2f, disc);
            using var panel = new SKPaint { Color = new SKColor(0x20, 0x30, 0x60), IsAntialias = true };
            canvas.DrawRoundRect(width * 0.64f, height * 0.33f, width * 0.2f, height * 0.4f, 20, 20, panel);
        });
    }

    /// RGBA pixels of an image (unpremultiplied).
    public static byte[] Rgba(SKImage image)
    {
        var info = new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var pixels = new byte[info.BytesSize];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            Assert.True(image.ReadPixels(info, handle.AddrOfPinnedObject(), info.RowBytes, 0, 0));
        }
        finally
        {
            handle.Free();
        }
        return pixels;
    }

    /// A minimal PNG writer for colour types Skia can't encode (here: 8-bit grey + alpha).
    public static byte[] Png(int width, int height, byte colorType, int channels, byte[] samples)
    {
        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = colorType;
        Chunk(output, "IHDR", header);
        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Fastest, leaveOpen: true))
        {
            for (int y = 0; y < height; y++)
            {
                z.WriteByte(0); // no filter
                z.Write(samples, y * width * channels, width * channels);
            }
        }
        Chunk(output, "IDAT", raw.ToArray());
        Chunk(output, "IEND", []);
        return output.ToArray();
    }

    static void Chunk(Stream stream, string type, byte[] data)
    {
        var length = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        stream.Write(length);
        var body = System.Text.Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
        stream.Write(body);
        var crc = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32(body));
        stream.Write(crc);
    }

    static uint Crc32(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }
}

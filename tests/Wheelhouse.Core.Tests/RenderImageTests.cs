using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Core.Tests;

/// Image import (EXIF orientation, size cap, format normalisation, the platform decoder hook) and the
/// decoded-image cache. Tests that touch the static PlatformDecoder hook live in this class only, so
/// they never run concurrently with each other.
public class RenderImageTests
{
    static readonly SKColor Red = new(255, 0, 0), Blue = new(0, 0, 255);

    /// Left half red, right half blue.
    static SKImage Halves(int width, int height, bool opaque = true)
    {
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, opaque ? SKAlphaType.Opaque : SKAlphaType.Premul,
                                   SKColorSpace.CreateSrgb());
        using var surface = SKSurface.Create(info);
        surface.Canvas.Clear(Red);
        using (var paint = new SKPaint { Color = Blue }) surface.Canvas.DrawRect(width / 2f, 0, width / 2f, height, paint);
        return surface.Snapshot();
    }

    static byte[] Encode(SKImage image, SKEncodedImageFormat format, int quality = 100)
    {
        using var data = image.Encode(format, quality);
        return data.ToArray();
    }

    /// A JPEG with an EXIF orientation tag (APP1 inserted after the start-of-image marker).
    static byte[] JpegWithOrientation(SKImage image, ushort orientation)
    {
        var jpeg = Encode(image, SKEncodedImageFormat.Jpeg, 95);
        byte[] exif =
        [
            0xFF, 0xE1, 0x00, 0x22, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
            (byte)'M', (byte)'M', 0x00, 0x2A, 0x00, 0x00, 0x00, 0x08,      // TIFF header, IFD0 at 8
            0x00, 0x01,                                                    // one entry
            0x01, 0x12, 0x00, 0x03, 0x00, 0x00, 0x00, 0x01,                // Orientation, SHORT, count 1
            (byte)(orientation >> 8), (byte)orientation, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,                                        // no next IFD
        ];
        return [.. jpeg[..2], .. exif, .. jpeg[2..]];
    }

    static bool IsRed(RenderTests.Rgba p) => p.R > 200 && p.G < 60 && p.B < 60;
    static bool IsBlue(RenderTests.Rgba p) => p.B > 200 && p.R < 60 && p.G < 60;

    [Theory]
    [InlineData(6)] // rotate 90° clockwise to display
    [InlineData(8)] // rotate 90° counter-clockwise
    [InlineData(3)] // rotate 180°
    [InlineData(2)] // mirror
    public void AppliesExifOrientation(ushort orientation)
    {
        using var source = Halves(64, 32);
        var data = JpegWithOrientation(source, orientation);
        bool swaps = orientation >= 5;
        var expected = swaps ? new SizeD(32, 64) : new SizeD(64, 32);
        Assert.Equal(expected, ImageImport.PixelSize(data));

        using var decoded = ImageImport.Decode(data)!;
        Assert.Equal((int)expected.Width, decoded.Width);
        Assert.Equal((int)expected.Height, decoded.Height);
        switch (orientation)
        {
            case 6: // the image's left edge becomes its top
                Assert.True(IsRed(RenderTests.Pixel(decoded, 16, 8)));
                Assert.True(IsBlue(RenderTests.Pixel(decoded, 16, 56)));
                break;
            case 8: // the left edge becomes the bottom
                Assert.True(IsBlue(RenderTests.Pixel(decoded, 16, 8)));
                Assert.True(IsRed(RenderTests.Pixel(decoded, 16, 56)));
                break;
            default: // 180° and mirrored both put red on the right
                Assert.True(IsBlue(RenderTests.Pixel(decoded, 8, 16)));
                Assert.True(IsRed(RenderTests.Pixel(decoded, 56, 16)));
                break;
        }

        var prepared = ImageImport.Prepare(data);
        Assert.Equal(expected, prepared.PixelSize);
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, prepared.Data[..2]); // opaque → JPEG
        Assert.Equal(expected, ImageImport.PixelSize(prepared.Data)); // upright now
    }

    [Fact]
    public void KeepsUprightPngAndJpegAsIs()
    {
        using var image = Halves(40, 20, opaque: false);
        var png = Encode(image, SKEncodedImageFormat.Png);
        var prepared = ImageImport.Prepare(png);
        Assert.Same(png, prepared.Data);
        Assert.Equal(new SizeD(40, 20), prepared.PixelSize);
        var jpeg = Encode(image, SKEncodedImageFormat.Jpeg, 90);
        Assert.Same(jpeg, ImageImport.Prepare(jpeg).Data);
    }

    [Fact]
    public void ConvertsOtherFormats()
    {
        // Transparent pixels → PNG (the WebP encoder drops an alpha channel nothing uses).
        var info = new SKImageInfo(20, 10, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb());
        using var surface = SKSurface.Create(info);
        surface.Canvas.Clear(SKColors.Transparent);
        using (var paint = new SKPaint { Color = Red }) surface.Canvas.DrawRect(0, 0, 10, 10, paint);
        using var translucent = surface.Snapshot();
        var webp = Encode(translucent, SKEncodedImageFormat.Webp, 90);
        var withAlpha = ImageImport.Prepare(webp);
        Assert.Equal(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }, withAlpha.Data[..4]);
        Assert.Equal(new SizeD(20, 10), withAlpha.PixelSize);

        using var opaque = Halves(20, 10);
        var lossy = Encode(opaque, SKEncodedImageFormat.Webp, 90);
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, ImageImport.Prepare(lossy).Data[..2]);
    }

    [Fact]
    public void CapsTheSize()
    {
        using var wide = Halves(9000, 10);
        var png = Encode(wide, SKEncodedImageFormat.Png);
        var prepared = ImageImport.Prepare(png);
        Assert.Equal(new SizeD(8192, 9), prepared.PixelSize);
        using var decoded = ImageImport.Decode(prepared.Data)!;
        Assert.Equal(8192, decoded.Width);
        Assert.True(IsRed(RenderTests.Pixel(decoded, 100, 4)));
        Assert.True(IsBlue(RenderTests.Pixel(decoded, 8000, 4)));
    }

    [Fact]
    public void DecodesAtALimitedSize()
    {
        using var image = Halves(400, 200);
        var jpeg = Encode(image, SKEncodedImageFormat.Jpeg, 90);
        using var small = ImageImport.Decode(jpeg, 100)!;
        Assert.Equal(100, small.Width);
        Assert.Equal(50, small.Height);
        Assert.True(IsRed(RenderTests.Pixel(small, 10, 25)));
        Assert.True(IsBlue(RenderTests.Pixel(small, 90, 25)));
        using var full = ImageImport.Decode(jpeg, 1000)!;
        Assert.Equal(400, full.Width);
    }

    [Fact]
    public void UnreadableDataAndThePlatformDecoder()
    {
        byte[] fake = [(byte)'F', (byte)'A', (byte)'K', (byte)'E', 1, 2, 3];
        Assert.Throws<ImageImportException>(() => ImageImport.Prepare(fake));
        Assert.Null(ImageImport.PixelSize(fake));
        Assert.Null(ImageImport.Decode(fake));
        Assert.Throws<ImageImportException>(() => ImageImport.Prepare([]));

        // The Windows app plugs WIC in here for TIFF, HEIC and friends.
        ImageImport.PlatformDecoder = data => data.Length > 4 && data[0] == 'F' ? Halves(30, 50) : null;
        try
        {
            Assert.Equal(new SizeD(30, 50), ImageImport.PixelSize(fake));
            using var decoded = ImageImport.Decode(fake, 25)!;
            Assert.Equal(15, decoded.Width);
            Assert.Equal(25, decoded.Height);
            var prepared = ImageImport.Prepare(fake);
            Assert.Equal(new SizeD(30, 50), prepared.PixelSize);
            Assert.Equal(new byte[] { 0xFF, 0xD8 }, prepared.Data[..2]); // no transparent pixels → JPEG
            Assert.Throws<ImageImportException>(() => ImageImport.Prepare([1, 2, 3, 4, 5]));
        }
        finally
        {
            ImageImport.PlatformDecoder = null;
        }
    }

    [Fact]
    public void ImageStoreCachesByAssetMaskAndLimit()
    {
        using var image = Halves(100, 100);
        var id = Guid.NewGuid();
        var assets = new Dictionary<Guid, byte[]> { [id] = Encode(image, SKEncodedImageFormat.Png) };
        var content = new ImageContent(id, new SizeD(100, 100));
        var store = new ImageStore();
        var first = store.Image(content, assets)!;
        Assert.Same(first, store.Image(content, assets));
        Assert.Same(first, store.Image(content, assets, maxPixelSize: 100)); // not smaller: full size
        var small = store.Image(content, assets, maxPixelSize: 50)!;
        Assert.Equal(50, small.Width);
        store.RemoveAll();
        Assert.NotSame(first, store.Image(content, assets));
        Assert.Null(store.Image(new ImageContent(Guid.NewGuid(), new SizeD(1, 1)), assets));
    }

    [Fact]
    public void ImageStoreDropsLeastRecentlyUsedImages()
    {
        using var image = Halves(100, 100);
        var bytes = Encode(image, SKEncodedImageFormat.Png);
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        var assets = new Dictionary<Guid, byte[]> { [a] = bytes, [b] = bytes };
        var store = new ImageStore(costLimit: 100 * 100 * 4);
        var first = store.Image(new ImageContent(a, new SizeD(100, 100)), assets)!;
        store.Image(new ImageContent(b, new SizeD(100, 100)), assets);
        var again = store.Image(new ImageContent(a, new SizeD(100, 100)), assets)!;
        Assert.NotSame(first, again);
        Assert.Equal(100, first.Width); // evicted images stay usable
    }

    [Fact]
    public void MasksAreStretchedAndColourMasksUseAlpha()
    {
        using var image = Halves(8, 8);
        // A 2 × 2 greyscale mask: white column on the left.
        var grey = SKImage.FromPixelCopy(new SKImageInfo(2, 2, SKColorType.Gray8, SKAlphaType.Opaque), new byte[] { 255, 0, 255, 0 }, 2);
        using var masked = ImageStore.ApplyMask(grey, image)!;
        Assert.Equal(8, masked.Width);
        Assert.Equal(255, RenderTests.Pixel(masked, 0, 4).A);
        Assert.Equal(0, RenderTests.Pixel(masked, 7, 4).A);
        // A colour mask with transparency: its alpha channel decides.
        using var colourMask = Halves(8, 8, opaque: false);
        var info = new SKImageInfo(8, 8, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        surface.Canvas.Clear(SKColors.Transparent);
        using (var paint = new SKPaint { Color = new SKColor(0, 0, 0, 255) }) surface.Canvas.DrawRect(0, 0, 8, 4, paint);
        using var alphaMask = surface.Snapshot();
        using var cut = ImageStore.ApplyMask(alphaMask, image)!;
        Assert.Equal(255, RenderTests.Pixel(cut, 4, 1).A);
        Assert.Equal(0, RenderTests.Pixel(cut, 4, 6).A);
        grey.Dispose();
    }
}

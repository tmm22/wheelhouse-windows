using SkiaSharp;
using Wheelhouse.Core;

namespace Wheelhouse.Editor;

public sealed partial class CutoutSession
{
    /// Opacity of removed areas when <see cref="ShowRemoved"/> is on, and of their red tint (as on the Mac).
    public const double RemovedImageOpacity = 0.22, RemovedTintOpacity = 0.16;
    /// The tint over removed areas (macOS system red).
    public static readonly RGBAColor RemovedTint = new(1, 59 / 255.0, 48 / 255.0);
    /// Checkerboard colours: white with light grey squares.
    public static readonly RGBAColor CheckerLight = RGBAColor.White, CheckerDark = RGBAColor.FromWhite(0.86);

    /// The studio's preview as one image, drawn the way the studio window layers it: the backdrop,
    /// then (with <see cref="ShowRemoved"/>) the removed areas faint and tinted red, then the kept part
    /// of the image through <see cref="PreviewMask"/>; or the untouched image with <see cref="ShowOriginal"/>.
    /// Scaled down so its longest side is at most <paramref name="maxSide"/> when given. Null without an image.
    public SKImage? RenderPreview(int? maxSide = null)
    {
        if (Image is not { } image) return null;
        int longest = Math.Max(image.Width, image.Height);
        double scale = maxSide is { } max && max > 0 && max < longest ? (double)max / longest : 1;
        int width = Math.Max(1, (int)Math.Round(image.Width * scale)), height = Math.Max(1, (int)Math.Round(image.Height * scale));
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb()));
        if (surface is null) return null;
        var canvas = surface.Canvas;
        var rect = new SKRect(0, 0, width, height);
        DrawBackdrop(canvas, rect, _backdrop, CheckerCell(width, height));
        var sampling = scale < 1 ? new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear) : new SKSamplingOptions(SKFilterMode.Nearest);
        if (_showOriginal || _previewMask is null)
        {
            canvas.DrawImage(image, rect, sampling);
            return surface.Snapshot();
        }
        if (_showRemoved)
        {
            using (var faint = new SKPaint { Color = SKColors.White.WithAlpha((byte)Math.Round(RemovedImageOpacity * 255)) })
            {
                canvas.DrawImage(image, rect, sampling, faint);
            }
            using var tint = new SKPaint { ColorF = RemovedTint.WithAlpha(RemovedTintOpacity).ToSKColorF() };
            canvas.DrawRect(rect, tint);
        }
        using var mask = _previewMask.ToImage();
        using var kept = mask is null ? null : ImageStore.ApplyMask(mask, image);
        if (kept is not null) canvas.DrawImage(kept, rect, sampling);
        return surface.Snapshot();
    }

    /// Checkerboard square size for a preview of this size (about 60 squares along the longest side).
    public static int CheckerCell(int width, int height) => Math.Max(4, (int)Math.Round(Math.Max(width, height) / 60.0));

    /// Fills <paramref name="rect"/> with the backdrop: a solid colour, or the transparency checkerboard.
    public static void DrawBackdrop(SKCanvas canvas, SKRect rect, CutoutBackdrop backdrop, float cell)
    {
        if (backdrop.Color() is { } color)
        {
            using var fill = new SKPaint { ColorF = color.ToSKColorF() };
            canvas.DrawRect(rect, fill);
            return;
        }
        using var light = new SKPaint { ColorF = CheckerLight.ToSKColorF() };
        using var dark = new SKPaint { ColorF = CheckerDark.ToSKColorF() };
        canvas.Save();
        canvas.ClipRect(rect);
        canvas.DrawRect(rect, light);
        int row = 0;
        for (float y = rect.Top; y < rect.Bottom; y += cell, row++)
        {
            for (float x = rect.Left + (row % 2 == 0 ? 0 : cell); x < rect.Right; x += cell * 2)
            {
                canvas.DrawRect(new SKRect(x, y, x + cell, y + cell), dark);
            }
        }
        canvas.Restore();
    }
}

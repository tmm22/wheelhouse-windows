using SkiaSharp;

namespace Wheelhouse.Core;

/// Conversions between the model's double-precision geometry and SkiaSharp's float types.
public static class SkiaInterop
{
    public static SKPoint ToSKPoint(this PointD p) => new((float)p.X, (float)p.Y);
    public static PointD ToPointD(this SKPoint p) => new(p.X, p.Y);

    public static SKSize ToSKSize(this SizeD s) => new((float)s.Width, (float)s.Height);

    public static SKRect ToSKRect(this RectD r) =>
        r.IsNull ? SKRect.Empty : new SKRect((float)r.MinX, (float)r.MinY, (float)r.MaxX, (float)r.MaxY);
    public static RectD ToRectD(this SKRect r) => new(r.Left, r.Top, r.Width, r.Height);

    /// SKMatrix with the same mapping as the CGAffineTransform-style <see cref="AffineD"/>.
    public static SKMatrix ToSKMatrix(this AffineD t) =>
        new((float)t.A, (float)t.C, (float)t.Tx, (float)t.B, (float)t.D, (float)t.Ty, 0, 0, 1);

    public static AffineD ToAffineD(this SKMatrix m) =>
        new(m.ScaleX, m.SkewY, m.SkewX, m.ScaleY, m.TransX, m.TransY);

    /// Straight-alpha sRGB colour (Skia's SKColor is unpremultiplied sRGB too).
    public static SKColor ToSKColor(this RGBAColor c) =>
        new((byte)RGBAColor.Byte(c.Red), (byte)RGBAColor.Byte(c.Green), (byte)RGBAColor.Byte(c.Blue), (byte)RGBAColor.Byte(c.Alpha));

    /// Full-precision colour for paints (avoids 8-bit quantisation of gradients and alpha).
    public static SKColorF ToSKColorF(this RGBAColor c) => new((float)c.Red, (float)c.Green, (float)c.Blue, (float)c.Alpha);

    public static RGBAColor ToRGBAColor(this SKColor c) => new(c.Red / 255.0, c.Green / 255.0, c.Blue / 255.0, c.Alpha / 255.0);
}

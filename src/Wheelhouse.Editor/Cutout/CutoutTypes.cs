using CommunityToolkit.Mvvm.ComponentModel;
using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// How the Cut-out Studio finds the background before any brush touch-ups.
public enum CutoutMode
{
    /// The on-device model finds the main subjects (people, pets, products).
    Subject,
    /// Removes one background colour (logos and graphics on plain backgrounds).
    ColorKey,
    /// Touches up the cut-out the image already has.
    Current,
}

public static class CutoutModeExtensions
{
    /// Every mode, in the order the studio shows them.
    public static readonly CutoutMode[] All = [CutoutMode.Subject, CutoutMode.ColorKey, CutoutMode.Current];

    /// "Subject", "Colour", "Current" (the Mac's segmented control labels).
    public static string Title(this CutoutMode mode) => mode switch
    {
        CutoutMode.Subject => "Subject",
        CutoutMode.ColorKey => "Colour",
        _ => "Current",
    };
}

/// The touch-up brush: off (clicks pick subjects), erase or keep.
public enum CutoutBrush { Off, Erase, Keep }

public static class CutoutBrushExtensions
{
    public static readonly CutoutBrush[] All = [CutoutBrush.Off, CutoutBrush.Erase, CutoutBrush.Keep];

    /// "Select", "Erase", "Keep".
    public static string Title(this CutoutBrush brush) => brush switch
    {
        CutoutBrush.Erase => "Erase",
        CutoutBrush.Keep => "Keep",
        _ => "Select",
    };
}

/// What the cut-out is shown over in the studio's preview.
public enum CutoutBackdrop { Checkerboard, White, Black, BrandBlue, BrandOrange }

public static class CutoutBackdropExtensions
{
    public static readonly CutoutBackdrop[] All =
        [CutoutBackdrop.Checkerboard, CutoutBackdrop.White, CutoutBackdrop.Black, CutoutBackdrop.BrandBlue, CutoutBackdrop.BrandOrange];

    public static string Title(this CutoutBackdrop backdrop) => backdrop switch
    {
        CutoutBackdrop.White => "White",
        CutoutBackdrop.Black => "Black",
        CutoutBackdrop.BrandBlue => "Brand blue",
        CutoutBackdrop.BrandOrange => "Brand orange",
        _ => "Checkerboard",
    };

    /// The solid colour, or null for the transparency checkerboard.
    public static RGBAColor? Color(this CutoutBackdrop backdrop) => backdrop switch
    {
        CutoutBackdrop.White => RGBAColor.White,
        CutoutBackdrop.Black => RGBAColor.Black,
        CutoutBackdrop.BrandBlue => RGBAColor.BrandBlue,
        CutoutBackdrop.BrandOrange => RGBAColor.BrandOrange,
        _ => null,
    };
}

/// A rectangle of mask pixels (top-left origin), used to report which part of the preview changed.
public readonly record struct MaskRegion(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public MaskRegion Union(MaskRegion other)
    {
        if (IsEmpty) return other;
        if (other.IsEmpty) return this;
        int x = Math.Min(X, other.X), y = Math.Min(Y, other.Y);
        return new MaskRegion(x, y, Math.Max(Right, other.Right) - x, Math.Max(Bottom, other.Bottom) - y);
    }

    /// The pixels a round-capped stroke from <paramref name="a"/> to <paramref name="b"/> can touch
    /// (the same bounds <see cref="MaskBitmap.PaintStroke"/> uses), clipped to the mask.
    public static MaskRegion ForStroke(PointD a, PointD b, double radius, int width, int height)
    {
        if (!(radius > 0)) return default;
        int minX = Math.Max(0, (int)Math.Floor(Math.Min(a.X, b.X) - radius));
        int maxX = Math.Min(width - 1, (int)Math.Ceiling(Math.Max(a.X, b.X) + radius));
        int minY = Math.Max(0, (int)Math.Floor(Math.Min(a.Y, b.Y) - radius));
        int maxY = Math.Min(height - 1, (int)Math.Ceiling(Math.Max(a.Y, b.Y) + radius));
        return minX > maxX || minY > maxY ? default : new MaskRegion(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }
}

/// Which part of the preview changed: <see cref="Region"/> after a brush dab, or everything (null).
public sealed class CutoutPreviewChangedEventArgs(MaskRegion? region) : EventArgs
{
    public MaskRegion? Region { get; } = region;
}

/// What a click on the preview did (see <see cref="CutoutSession.Click"/>).
public enum CutoutClickResult { None, PickedColor, ToggledSubject, Painted }

/// One subject found by detection, as a check box in the studio's list (the keyboard and screen
/// reader alternative to clicking the subject in the preview).
public sealed class CutoutSubjectChoice : ObservableObject
{
    readonly CutoutSession _session;
    bool _isSelected;

    internal CutoutSubjectChoice(CutoutSession session, int index, bool isSelected)
    {
        _session = session;
        Index = index;
        _isSelected = isSelected;
    }

    public int Index { get; }

    /// "Subject 1" (subject 1 is the largest).
    public string Title => $"Subject {Index}";

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (value != _isSelected) _session.SetSubjectSelected(Index, value);
        }
    }

    internal void Refresh(bool isSelected) => SetProperty(ref _isSelected, isSelected, nameof(IsSelected));
}

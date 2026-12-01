using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// Undo for brush touch-ups inside the Cut-out Studio. Each step keeps only the rectangle of the
/// override mask a stroke (or Clear Touch-ups) changed, so a long session stays small.
sealed class TouchUpHistory
{
    /// Most steps kept; older ones are forgotten.
    public const int Limit = 40;

    readonly List<(MaskRegion Region, byte[] Pixels)> _steps = [];
    byte[]? _strokeStart;
    MaskRegion _strokeRegion;

    public bool CanUndo => _steps.Count > 0;
    public bool IsRecordingStroke => _strokeStart is not null;

    /// Starts a stroke: remembers the overrides as they are before any paint.
    public void BeginStroke(MaskBitmap overrides)
    {
        _strokeStart = (byte[])overrides.Pixels.Clone();
        _strokeRegion = default;
    }

    /// Adds the area a dab of the current stroke touched.
    public void ExtendStroke(MaskRegion region) => _strokeRegion = _strokeRegion.Union(region);

    /// Ends the stroke, keeping the part it changed as one undo step.
    public void EndStroke(int width)
    {
        var start = _strokeStart;
        _strokeStart = null;
        if (start is null || _strokeRegion.IsEmpty) return;
        Push(_strokeRegion, Crop(start, width, _strokeRegion));
    }

    /// Records the whole of <paramref name="overrides"/> where it differs from "no override" (before clearing).
    public void RecordClear(MaskBitmap overrides)
    {
        if (Changed(overrides) is { } region) Push(region, Crop(overrides.Pixels, overrides.Width, region));
    }

    /// Puts back the last step's pixels; returns the area changed, or null with nothing to undo.
    public MaskRegion? Undo(MaskBitmap overrides)
    {
        if (_steps.Count == 0) return null;
        var (region, pixels) = _steps[^1];
        _steps.RemoveAt(_steps.Count - 1);
        for (int row = 0; row < region.Height; row++)
        {
            Array.Copy(pixels, row * region.Width, overrides.Pixels, (region.Y + row) * overrides.Width + region.X, region.Width);
        }
        return region;
    }

    /// Bounds of the pixels that aren't 128 ("no override"), or null when there are none.
    public static MaskRegion? Changed(MaskBitmap overrides)
    {
        int w = overrides.Width, h = overrides.Height;
        int minX = w, minY = h, maxX = -1, maxY = -1;
        var pixels = overrides.Pixels.AsSpan();
        for (int y = 0; y < h; y++)
        {
            var row = pixels.Slice(y * w, w);
            int first = row.IndexOfAnyExcept((byte)128);
            if (first < 0) continue;
            int last = row.LastIndexOfAnyExcept((byte)128);
            minX = Math.Min(minX, first);
            maxX = Math.Max(maxX, last);
            minY = Math.Min(minY, y);
            maxY = y;
        }
        return maxX < 0 ? null : new MaskRegion(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    void Push(MaskRegion region, byte[] pixels)
    {
        _steps.Add((region, pixels));
        if (_steps.Count > Limit) _steps.RemoveAt(0);
    }

    static byte[] Crop(byte[] source, int width, MaskRegion region)
    {
        var output = new byte[region.Width * region.Height];
        for (int row = 0; row < region.Height; row++)
        {
            Array.Copy(source, (region.Y + row) * width + region.X, output, row * region.Width, region.Width);
        }
        return output;
    }
}

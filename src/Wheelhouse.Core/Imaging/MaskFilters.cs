using System.Buffers;
using System.Numerics;

namespace Wheelhouse.Core;

/// Morphology and blurs on 8-bit planes — the plain C# equivalents of the vImage calls the Mac
/// version uses. All filters extend edge pixels outwards (vImage's <c>kvImageEdgeExtend</c>).
internal static class MaskFilters
{
    /// Square maximum (dilation) or minimum (erosion) filter of size (2·radius + 1)², done as two
    /// separable vectorised passes.
    public static byte[] Morphology(byte[] source, int width, int height, int radius, bool maximum)
    {
        if (radius <= 0 || width == 0 || height == 0) return (byte[])source.Clone();
        var temp = new byte[source.Length];
        int padded = width + 2 * radius;
        Parallelism.ForRows(height, width * (2 * radius + 1), y =>
        {
            var row = source.AsSpan(y * width, width);
            var buffer = ArrayPool<byte>.Shared.Rent(padded);
            try
            {
                var line = buffer.AsSpan(0, padded);
                line[..radius].Fill(row[0]);
                row.CopyTo(line[radius..]);
                line[(radius + width)..].Fill(row[^1]);
                var dst = temp.AsSpan(y * width, width);
                line[..width].CopyTo(dst);
                for (int k = 1; k <= 2 * radius; k++) Combine(line.Slice(k, width), dst, maximum);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        });

        var result = new byte[source.Length];
        Parallelism.ForRows(height, width * (2 * radius + 1), y =>
        {
            int first = Math.Max(0, y - radius), last = Math.Min(height - 1, y + radius);
            var dst = result.AsSpan(y * width, width);
            temp.AsSpan(first * width, width).CopyTo(dst);
            for (int row = first + 1; row <= last; row++) Combine(temp.AsSpan(row * width, width), dst, maximum);
        });
        return result;
    }

    /// destination = max (or min) of destination and source, element-wise.
    static void Combine(ReadOnlySpan<byte> source, Span<byte> destination, bool maximum)
    {
        int i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            int step = Vector<byte>.Count;
            for (; i <= source.Length - step; i += step)
            {
                var a = new Vector<byte>(source[i..]);
                var b = new Vector<byte>(destination[i..]);
                (maximum ? Vector.Max(a, b) : Vector.Min(a, b)).CopyTo(destination[i..]);
            }
        }
        for (; i < source.Length; i++)
        {
            destination[i] = maximum ? Math.Max(source[i], destination[i]) : Math.Min(source[i], destination[i]);
        }
    }

    /// Box blur of odd size <paramref name="size"/>, repeated <paramref name="passes"/> times
    /// (three passes approximate a Gaussian). Each pass averages the size × size neighbourhood,
    /// rounded to the nearest value.
    public static byte[] BoxBlur(byte[] source, int width, int height, int size, int passes)
    {
        if (size <= 1 || width == 0 || height == 0) return (byte[])source.Clone();
        int radius = size / 2;
        var sums = new int[source.Length];
        var a = (byte[])source.Clone();
        var b = new byte[source.Length];
        for (int pass = 0; pass < passes; pass++)
        {
            HorizontalSums(a, sums, width, height, radius);
            VerticalAverage(sums, b, width, height, radius, size * size);
            (a, b) = (b, a);
        }
        return a;
    }

    /// sums[x] = Σ row[clamp(x - r … x + r)] for every row.
    static void HorizontalSums(byte[] source, int[] sums, int width, int height, int radius)
    {
        Parallelism.ForRows(height, width, y =>
        {
            var row = source.AsSpan(y * width, width);
            var dst = sums.AsSpan(y * width, width);
            int last = width - 1;
            int sum = 0;
            for (int j = -radius; j <= radius; j++) sum += row[Math.Clamp(j, 0, last)];
            for (int x = 0; x < width; x++)
            {
                dst[x] = sum;
                int add = x + radius + 1, remove = x - radius;
                sum += row[add > last ? last : add] - row[remove < 0 ? 0 : remove];
            }
        });
    }

    /// Vertical running sum of the horizontal sums, divided by the kernel area. Works in column
    /// strips so each core streams through contiguous memory.
    static void VerticalAverage(int[] sums, byte[] destination, int width, int height, int radius, int area)
    {
        const int stripWidth = 256;
        int strips = (width + stripWidth - 1) / stripWidth;
        int half = area / 2;
        int lastRow = height - 1;
        void Strip(int strip)
        {
            int x0 = strip * stripWidth, x1 = Math.Min(width, x0 + stripWidth), n = x1 - x0;
            var buffer = ArrayPool<int>.Shared.Rent(n);
            try
            {
                var acc = buffer.AsSpan(0, n);
                acc.Clear();
                for (int j = -radius; j <= radius; j++)
                {
                    var row = sums.AsSpan(Math.Clamp(j, 0, lastRow) * width + x0, n);
                    for (int i = 0; i < n; i++) acc[i] += row[i];
                }
                for (int y = 0; y < height; y++)
                {
                    var dst = destination.AsSpan(y * width + x0, n);
                    for (int i = 0; i < n; i++) dst[i] = (byte)((acc[i] + half) / area);
                    int add = y + radius + 1, remove = y - radius;
                    var addRow = sums.AsSpan((add > lastRow ? lastRow : add) * width + x0, n);
                    var removeRow = sums.AsSpan((remove < 0 ? 0 : remove) * width + x0, n);
                    for (int i = 0; i < n; i++) acc[i] += addRow[i] - removeRow[i];
                }
            }
            finally
            {
                ArrayPool<int>.Shared.Return(buffer);
            }
        }
        if ((long)width * height < (1 << 18)) for (int s = 0; s < strips; s++) Strip(s);
        else Parallel.For(0, strips, Strip);
    }
}

using System.Numerics;

namespace Wheelhouse.Core;

/// High-quality separable resampling of single-channel planes (masks, saliency maps, colour planes).
///
/// Uses a Catmull-Rom cubic that widens with the scale factor when shrinking, so enlarging gives
/// smooth edges and reducing averages properly instead of aliasing. Results are clamped, so the
/// filter's slight overshoot never wraps around.
internal static class Resampler
{
    /// Resizes an 8-bit plane. Returns <paramref name="source"/> itself when the size is unchanged.
    public static byte[] Resize(byte[] source, int sourceWidth, int sourceHeight, int width, int height)
    {
        if (width == sourceWidth && height == sourceHeight) return source;
        var floats = new float[source.Length];
        for (int i = 0; i < source.Length; i++) floats[i] = source[i];
        return ToBytes(Resize(floats, sourceWidth, sourceHeight, width, height), 1);
    }

    /// Resizes a float plane (values are not clamped).
    public static float[] Resize(float[] source, int sourceWidth, int sourceHeight, int width, int height)
    {
        if (width == sourceWidth && height == sourceHeight) return source;
        if (sourceWidth <= 0 || sourceHeight <= 0 || width <= 0 || height <= 0) return new float[Math.Max(0, width * height)];
        // Horizontal pass first when it shrinks the most data; the order doesn't change the result much.
        var horizontal = Weights.For(sourceWidth, width);
        var vertical = Weights.For(sourceHeight, height);

        var temp = new float[width * sourceHeight];
        Parallelism.ForRows(sourceHeight, width, y =>
        {
            var srcRow = source.AsSpan(y * sourceWidth, sourceWidth);
            var dstRow = temp.AsSpan(y * width, width);
            for (int x = 0; x < width; x++)
            {
                int start = horizontal.Start[x], count = horizontal.Count[x], offset = horizontal.Offset[x];
                float sum = 0;
                for (int k = 0; k < count; k++) sum += srcRow[start + k] * horizontal.Values[offset + k];
                dstRow[x] = sum;
            }
        });

        var result = new float[width * height];
        Parallelism.ForRows(height, width, y =>
        {
            var dstRow = result.AsSpan(y * width, width);
            int start = vertical.Start[y], count = vertical.Count[y], offset = vertical.Offset[y];
            for (int k = 0; k < count; k++)
            {
                float weight = vertical.Values[offset + k];
                var srcRow = temp.AsSpan((start + k) * width, width);
                MultiplyAdd(srcRow, weight, dstRow);
            }
        });
        return result;
    }

    /// Converts floats to bytes: value × <paramref name="scale"/>, rounded and clamped to 0…255.
    public static byte[] ToBytes(float[] values, float scale)
    {
        var bytes = new byte[values.Length];
        Parallelism.ForChunks(values.Length, (start, end) =>
        {
            for (int i = start; i < end; i++)
            {
                float v = values[i] * scale + 0.5f;
                bytes[i] = v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)v;
            }
        });
        return bytes;
    }

    static void MultiplyAdd(ReadOnlySpan<float> source, float weight, Span<float> destination)
    {
        int i = 0;
        if (Vector.IsHardwareAccelerated && source.Length >= Vector<float>.Count)
        {
            var w = new Vector<float>(weight);
            for (; i <= source.Length - Vector<float>.Count; i += Vector<float>.Count)
            {
                var d = new Vector<float>(destination[i..]);
                (d + new Vector<float>(source[i..]) * w).CopyTo(destination[i..]);
            }
        }
        for (; i < source.Length; i++) destination[i] += source[i] * weight;
    }

    /// Catmull-Rom cubic (a = -0.5), support 2.
    static double CatmullRom(double x)
    {
        x = Math.Abs(x);
        if (x < 1) return (1.5 * x - 2.5) * x * x + 1;
        if (x < 2) return ((-0.5 * x + 2.5) * x - 4) * x + 2;
        return 0;
    }

    /// Filter taps for every output position along one axis (indices clamped to the edge).
    sealed class Weights
    {
        public required int[] Start;
        public required int[] Count;
        public required int[] Offset;
        public required float[] Values;

        public static Weights For(int sourceLength, int length)
        {
            double scale = (double)sourceLength / length;
            double filterScale = Math.Max(1, scale);
            double support = 2 * filterScale;
            var start = new int[length];
            var count = new int[length];
            var offset = new int[length];
            var values = new List<float>(length * ((int)Math.Ceiling(support) * 2 + 2));
            var taps = new Dictionary<int, double>();
            for (int i = 0; i < length; i++)
            {
                double center = (i + 0.5) * scale - 0.5;
                int lo = (int)Math.Floor(center - support) + 1;
                int hi = (int)Math.Ceiling(center + support) - 1;
                taps.Clear();
                double total = 0;
                for (int j = lo; j <= hi; j++)
                {
                    double w = CatmullRom((j - center) / filterScale);
                    if (w == 0) continue;
                    int clamped = Math.Clamp(j, 0, sourceLength - 1);
                    taps[clamped] = taps.GetValueOrDefault(clamped) + w;
                    total += w;
                }
                int first = int.MaxValue, last = int.MinValue;
                foreach (var key in taps.Keys) { first = Math.Min(first, key); last = Math.Max(last, key); }
                if (taps.Count == 0) { first = last = Math.Clamp((int)Math.Round(center), 0, sourceLength - 1); taps[first] = 1; total = 1; }
                start[i] = first;
                count[i] = last - first + 1;
                offset[i] = values.Count;
                for (int j = first; j <= last; j++) values.Add((float)(taps.GetValueOrDefault(j) / total));
            }
            return new Weights { Start = start, Count = count, Offset = offset, Values = values.ToArray() };
        }
    }
}

/// Splits per-row image work across cores when the image is big enough to benefit.
internal static class Parallelism
{
    /// Below this many pixels the work runs on the calling thread.
    const int ParallelThreshold = 1 << 18;

    public static void ForRows(int rows, int rowLength, Action<int> body)
    {
        if ((long)rows * rowLength < ParallelThreshold || rows < 2)
        {
            for (int y = 0; y < rows; y++) body(y);
            return;
        }
        int bands = Math.Min(rows, Environment.ProcessorCount * 4);
        Parallel.For(0, bands, band =>
        {
            int start = (int)((long)rows * band / bands), end = (int)((long)rows * (band + 1) / bands);
            for (int y = start; y < end; y++) body(y);
        });
    }

    public static void ForChunks(int length, Action<int, int> body)
    {
        if (length < ParallelThreshold)
        {
            body(0, length);
            return;
        }
        int chunks = Environment.ProcessorCount * 4;
        Parallel.For(0, chunks, chunk =>
        {
            int start = (int)((long)length * chunk / chunks), end = (int)((long)length * (chunk + 1) / chunks);
            body(start, end);
        });
    }
}

namespace Wheelhouse.Core;

/// The subjects found in a photo, with a soft mask for each.
public sealed class SubjectAnalysis
{
    public int Width { get; }
    public int Height { get; }
    /// Soft mask per subject (subject index → mask at full image resolution). Indices start at 1;
    /// subject 1 is the largest.
    public IReadOnlyDictionary<int, MaskBitmap> Subjects { get; }
    /// Low-resolution label map: each pixel holds the subject index under it (0 = background).
    internal MaskBitmap? Labels { get; }

    public SubjectAnalysis(int width, int height, IReadOnlyDictionary<int, MaskBitmap> subjects, MaskBitmap? labels = null)
    {
        Width = width;
        Height = height;
        Subjects = subjects;
        Labels = labels;
    }

    public IReadOnlyList<int> SubjectIndices => Subjects.Keys.Order().ToList();
    public bool IsEmpty => Subjects.Count == 0;

    /// Union of the chosen subjects' masks.
    public MaskBitmap Mask(IEnumerable<int> selected)
    {
        var result = new MaskBitmap(Width, Height);
        foreach (int index in selected.Distinct().Order())
        {
            if (Subjects.TryGetValue(index, out var mask)) result = MaskBitmap.Union(result, mask);
        }
        return result;
    }

    /// Subject under a point in image pixel coordinates (top-left origin), if any.
    public int? SubjectAt(PointD pixel)
    {
        if (Labels is { } labels)
        {
            double fx = Math.Floor(pixel.X / Width * labels.Width), fy = Math.Floor(pixel.Y / Height * labels.Height);
            if (!(fx >= 0 && fy >= 0 && fx < labels.Width && fy < labels.Height)) return null;
            int label = labels[(int)fx, (int)fy];
            return label == 0 ? null : label;
        }
        if (!(pixel.X >= 0 && pixel.Y >= 0 && pixel.X < Width && pixel.Y < Height)) return null;
        int x = (int)pixel.X, y = (int)pixel.Y;
        foreach (int index in SubjectIndices)
        {
            if (Subjects[index][x, y] > 127) return index;
        }
        return null;
    }
}

/// Splits a saliency map into subject instances (Apple Vision's instance masks, rebuilt from a
/// single salient-object prediction).
///
/// Parts of the map above 50 % that lie close together form one subject — so the letters of a
/// word, or a wheel just touching a frame, stay together — while clearly separate objects become
/// separate subjects the user can include or exclude. Specks are dropped along with their soft
/// halo. Every other soft pixel belongs to the nearest subject, so each subject keeps its
/// anti-aliased edge, but faint areas far from any solid part (the model's "maybe" for shadows
/// and clutter) fade out instead of leaving a ghost in the cut-out.
internal static class SubjectSplitter
{
    /// Longest side of the grid the analysis runs on (also the label map's resolution).
    const int GridSize = 1024;
    /// Gaps narrower than this fraction of the image's longest side join parts into one subject.
    const double GroupingGap = 0.03;
    /// Parts smaller than this fraction of the image (or of the largest part) are specks.
    const double SpeckFraction = 0.0015;
    const double RelativeSpeckFraction = 0.01;
    /// Most subjects reported; smaller extra parts join their nearest subject.
    const int MaxSubjects = 8;
    /// Soft pixels within this fraction of the longest side from a solid part keep their value;
    /// beyond it they fade out over the same distance again.
    const double SoftReach = 0.02;
    /// Label-map pixels at least this salient can be clicked to pick their subject.
    const byte PickThreshold = 64;
    const byte Drop = 255;

    /// <paramref name="saliency"/> covers the whole image; <paramref name="alpha"/> (optional, full
    /// resolution) clears pixels that are already transparent.
    public static SubjectAnalysis Split(SaliencyMap saliency, int width, int height, byte[]? alpha,
                                        CancellationToken cancellationToken)
    {
        int longSide = Math.Max(width, height);
        int gridLong = Math.Min(GridSize, longSide);
        int gw = Math.Max(1, (int)Math.Round((double)width * gridLong / longSide));
        int gh = Math.Max(1, (int)Math.Round((double)height * gridLong / longSide));
        var grid = Resampler.ToBytes(Resampler.Resize(saliency.Values, saliency.Width, saliency.Height, gw, gh), 255);
        cancellationToken.ThrowIfCancellationRequested();

        // Solid parts, grouped across small gaps.
        var solid = new byte[grid.Length];
        bool any = false;
        for (int i = 0; i < grid.Length; i++)
        {
            if (grid[i] >= 128) { solid[i] = 255; any = true; }
        }
        if (!any) throw new BackgroundRemovalException(BackgroundRemovalError.NoSubjectFound);
        int gap = Math.Max(1, (int)Math.Round(gridLong * GroupingGap / 2));
        var grouped = MaskFilters.Morphology(solid, gw, gh, gap, maximum: true);
        var (component, componentCount) = LabelComponents(grouped, gw, gh);
        cancellationToken.ThrowIfCancellationRequested();

        // Size of each group (solid pixels only), then sort into subjects, overflow and specks.
        var area = new int[componentCount + 1];
        for (int i = 0; i < solid.Length; i++) if (solid[i] != 0) area[component[i]]++;
        int largest = area.Max();
        double minArea = Math.Max(Math.Max(4, SpeckFraction * gw * gh), RelativeSpeckFraction * largest);
        var ranked = Enumerable.Range(1, componentCount).Where(c => area[c] >= minArea)
            .OrderByDescending(c => area[c]).ToList();
        if (ranked.Count == 0) throw new BackgroundRemovalException(BackgroundRemovalError.NoSubjectFound);
        var subjectOf = new byte[componentCount + 1]; // 0 = unassigned (overflow), Drop = speck
        for (int c = 1; c <= componentCount; c++) subjectOf[c] = Drop;
        for (int rank = 0; rank < ranked.Count; rank++) subjectOf[ranked[rank]] = rank < MaxSubjects ? (byte)(rank + 1) : (byte)0;
        int subjectCount = Math.Min(ranked.Count, MaxSubjects);

        // Parts beyond the subject limit join their nearest subject.
        if (ranked.Count > MaxSubjects)
        {
            var nearest = Nearest(solid, component, c => subjectOf[c] is > 0 and < Drop ? subjectOf[c] : (byte)0, gw, out _);
            for (int i = 0; i < solid.Length; i++)
            {
                if (solid[i] != 0 && subjectOf[component[i]] == 0) subjectOf[component[i]] = nearest[i];
            }
        }

        // Every grid pixel belongs to its nearest solid part, specks included.
        var owner = Nearest(solid, component, c => subjectOf[c], gw, out var distance);
        cancellationToken.ThrowIfCancellationRequested();

        // How much of the prediction each grid pixel keeps (255 = all of it).
        double reach = Math.Max(2, gridLong * SoftReach);
        var keep = new byte[grid.Length];
        for (int i = 0; i < keep.Length; i++)
        {
            if (owner[i] == Drop) continue;
            double fade = (2 * reach - distance[i]) / reach;
            keep[i] = fade >= 1 ? (byte)255 : fade <= 0 ? (byte)0 : (byte)(fade * 255 + 0.5);
        }

        var labels = new byte[grid.Length];
        for (int i = 0; i < grid.Length; i++)
        {
            byte s = owner[i];
            labels[i] = s != Drop && grid[i] * keep[i] >= PickThreshold * 255 ? s : (byte)0;
        }

        // Full-resolution soft masks.
        var full = Resampler.ToBytes(Resampler.Resize(saliency.Values, saliency.Width, saliency.Height, width, height), 255);
        if (alpha is not null)
        {
            for (int i = 0; i < full.Length; i++) if (alpha[i] == 0) full[i] = 0;
        }
        cancellationToken.ThrowIfCancellationRequested();

        var subjects = new Dictionary<int, MaskBitmap>();
        for (int s = 1; s <= subjectCount; s++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var weight = new byte[owner.Length];
            bool everywhere = true;
            for (int i = 0; i < owner.Length; i++)
            {
                if (owner[i] == s) weight[i] = keep[i];
                if (weight[i] != 255) everywhere = false;
            }
            byte[] pixels;
            if (everywhere)
            {
                pixels = full; // the only subject keeps every pixel
            }
            else
            {
                var fullWeight = Resampler.Resize(weight, gw, gh, width, height);
                pixels = new byte[full.Length];
                Parallelism.ForChunks(full.Length, (start, end) =>
                {
                    for (int i = start; i < end; i++) pixels[i] = (byte)((full[i] * fullWeight[i] + 127) / 255);
                });
            }
            subjects[s] = new MaskBitmap(width, height, pixels);
        }
        return new SubjectAnalysis(width, height, subjects, new MaskBitmap(gw, gh, labels));
    }

    /// For every pixel, the label of the nearest seed and the (4-connected) distance to it, by a
    /// multi-source breadth-first search. Seeds are the solid pixels whose component
    /// <paramref name="labelOf"/> gives a non-zero label.
    static byte[] Nearest(byte[] solid, int[] component, Func<int, byte> labelOf, int width, out int[] distance)
    {
        var owner = new byte[solid.Length];
        var dist = new int[solid.Length];
        var queue = new int[solid.Length];
        int head = 0, tail = 0;
        for (int i = 0; i < solid.Length; i++)
        {
            if (solid[i] == 0) continue;
            byte label = labelOf(component[i]);
            if (label == 0) continue;
            owner[i] = label;
            queue[tail++] = i;
        }
        while (head < tail)
        {
            int i = queue[head++];
            byte label = owner[i];
            int d = dist[i] + 1;
            int x = i % width;
            if (x > 0 && owner[i - 1] == 0) { owner[i - 1] = label; dist[i - 1] = d; queue[tail++] = i - 1; }
            if (x < width - 1 && owner[i + 1] == 0) { owner[i + 1] = label; dist[i + 1] = d; queue[tail++] = i + 1; }
            if (i >= width && owner[i - width] == 0) { owner[i - width] = label; dist[i - width] = d; queue[tail++] = i - width; }
            if (i + width < owner.Length && owner[i + width] == 0) { owner[i + width] = label; dist[i + width] = d; queue[tail++] = i + width; }
        }
        distance = dist;
        return owner;
    }

    /// 8-connected components of the non-zero pixels; labels start at 1.
    static (int[] Labels, int Count) LabelComponents(byte[] mask, int width, int height)
    {
        var labels = new int[mask.Length];
        var stack = new Stack<int>();
        int count = 0;
        for (int start = 0; start < mask.Length; start++)
        {
            if (mask[start] == 0 || labels[start] != 0) continue;
            count++;
            labels[start] = count;
            stack.Push(start);
            while (stack.Count > 0)
            {
                int i = stack.Pop();
                int x = i % width, y = i / width;
                for (int ny = Math.Max(0, y - 1); ny <= Math.Min(height - 1, y + 1); ny++)
                {
                    for (int nx = Math.Max(0, x - 1); nx <= Math.Min(width - 1, x + 1); nx++)
                    {
                        int j = ny * width + nx;
                        if (mask[j] != 0 && labels[j] == 0)
                        {
                            labels[j] = count;
                            stack.Push(j);
                        }
                    }
                }
            }
        }
        return (labels, count);
    }
}

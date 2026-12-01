using SkiaSharp;

namespace Wheelhouse.Core;

public enum BackgroundRemovalError
{
    NoSubjectFound,
    UnsupportedImage,
    /// The subject-detection model file is missing or can't be loaded (Windows only; the Mac
    /// version uses the system's Vision framework).
    ModelUnavailable,
}

/// A background-removal failure, with a message suitable for showing to the user.
public sealed class BackgroundRemovalException : Exception
{
    public BackgroundRemovalError Error { get; }

    public BackgroundRemovalException(BackgroundRemovalError error, Exception? innerException = null)
        : base(Describe(error), innerException)
    {
        Error = error;
    }

    public static string Describe(BackgroundRemovalError error) => error switch
    {
        BackgroundRemovalError.NoSubjectFound =>
            "No clear subject was found. Try Colour Key for logos and flat backgrounds, or paint the area to keep.",
        BackgroundRemovalError.UnsupportedImage => "This image could not be processed.",
        BackgroundRemovalError.ModelUnavailable =>
            "Subject detection isn't available because its model file is missing. Reinstall Wheelhouse, or use Colour Key for now.",
        _ => "Background removal failed.",
    };
}

/// On-device background removal: a salient-object model (ISNet, run with ONNX Runtime on the CPU;
/// nothing leaves the computer) that finds subjects in photos, plus a colour-key mode that suits
/// logos and graphics on plain backgrounds.
public static class BackgroundRemover
{
    /// Guards loading and swapping the shared model (never held by property getters, so the UI
    /// thread doesn't wait while a model loads).
    static readonly Lock loadLock = new();
    static SaliencyModel? sharedModel;
    static volatile string? modelPath;

    /// Explicit location of the model file. When null, the model is looked for next to the app
    /// (<see cref="SaliencyModel.DefaultPath"/>). Takes effect at the next detection.
    public static string? ModelPath
    {
        get => modelPath;
        set => modelPath = value;
    }

    /// The model file that will be used.
    public static string ResolvedModelPath => modelPath ?? SaliencyModel.DefaultPath;

    /// Whether subject detection can run (the model file exists).
    public static bool IsModelAvailable => File.Exists(ResolvedModelPath);

    /// Loads the model in the background so the first detection is quicker. Throws (from the task)
    /// <see cref="BackgroundRemovalException"/> if the model is unavailable.
    public static Task PreloadModelAsync() => Task.Run(() => { Model(); });

    /// Frees the model's memory (a few hundred MB); it is loaded again when next needed.
    /// A detection already running finishes first.
    public static void ReleaseModel()
    {
        SaliencyModel? old;
        lock (loadLock)
        {
            old = sharedModel;
            sharedModel = null;
        }
        if (old is not null) Task.Run(old.Dispose);
    }

    static SaliencyModel Model()
    {
        lock (loadLock)
        {
            var path = ResolvedModelPath;
            if (sharedModel is { } current && current.Path == path) return current;
            var old = sharedModel;
            sharedModel = new SaliencyModel(path);
            if (old is not null) Task.Run(old.Dispose);
            return sharedModel;
        }
    }

    /// Finds foreground subjects. Runs on a background thread; cancelling stops it promptly.
    /// The image must stay alive until the task completes.
    /// Throws <see cref="BackgroundRemovalException"/> (no subject, unreadable image, missing model).
    public static Task<SubjectAnalysis> AnalyzeSubjectsAsync(SKImage image, CancellationToken cancellationToken = default) =>
        Task.Run(() => AnalyzeSubjects(image, cancellationToken), cancellationToken);

    /// Synchronous <see cref="AnalyzeSubjectsAsync"/> for callers already off the UI thread.
    public static SubjectAnalysis AnalyzeSubjects(SKImage image, CancellationToken cancellationToken = default)
    {
        if (image.Width <= 0 || image.Height <= 0) throw new BackgroundRemovalException(BackgroundRemovalError.UnsupportedImage);
        SaliencyMap saliency;
        try
        {
            saliency = Model().Predict(image, cancellationToken);
        }
        catch (ObjectDisposedException)
        {
            // The model was released or replaced just as this detection started.
            saliency = Model().Predict(image, cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();
        byte[]? alpha = null;
        if (image.AlphaType != SKAlphaType.Opaque)
        {
            var rgba = ImagePixels.ReadRgba(image, SKAlphaType.Premul)
                ?? throw new BackgroundRemovalException(BackgroundRemovalError.UnsupportedImage);
            alpha = new byte[image.Width * image.Height];
            for (int i = 0; i < alpha.Length; i++) alpha[i] = rgba[i * 4 + 3];
        }
        return SubjectSplitter.Split(saliency, image.Width, image.Height, alpha, cancellationToken);
    }

    /// Makes everything close to <paramref name="key"/> transparent. Runs on a background thread;
    /// the image must stay alive until the task completes.
    /// <param name="tolerance">0…1, how different a colour may be and still count as background.</param>
    /// <param name="contiguous">Only remove background connected to the image edges (keeps enclosed
    /// areas, such as the white inside letters).</param>
    public static Task<MaskBitmap> ColorKeyMaskAsync(SKImage image, RGBAColor key, double tolerance, bool contiguous,
                                                     CancellationToken cancellationToken = default) =>
        Task.Run(() => ColorKeyMask(image, key, tolerance, contiguous, cancellationToken), cancellationToken);

    /// Synchronous <see cref="ColorKeyMaskAsync"/>.
    public static MaskBitmap ColorKeyMask(SKImage image, RGBAColor key, double tolerance, bool contiguous,
                                          CancellationToken cancellationToken = default)
    {
        int w = image.Width, h = image.Height;
        var rgba = ImagePixels.ReadRgba(image, SKAlphaType.Premul) ?? new byte[w * h * 4];
        cancellationToken.ThrowIfCancellationRequested();
        int kr = (int)(key.Red * 255), kg = (int)(key.Green * 255), kb = (int)(key.Blue * 255);
        // Distance in RGB space, scaled so tolerance 1.0 covers everything.
        const double maxDistance = 441.7; // sqrt(3 * 255²)
        double hard = Math.Clamp(tolerance, 0, 1) * maxDistance;
        double soft = Math.Max(8, hard * 0.25); // soft edge band beyond the hard threshold
        double hardSquared = hard * hard, outerSquared = (hard + soft) * (hard + soft);
        var mask = new MaskBitmap(w, h, 255);
        var pixels = mask.Pixels;

        // Alpha value for a pixel: 0 = background, 255 = keep.
        byte Keep(int i)
        {
            int a = rgba[i * 4 + 3];
            if (a == 0) return 0;
            // Un-premultiply.
            int r = rgba[i * 4] * 255 / a, g = rgba[i * 4 + 1] * 255 / a, b = rgba[i * 4 + 2] * 255 / a;
            double d2 = (r - kr) * (r - kr) + (g - kg) * (g - kg) + (b - kb) * (b - kb);
            if (d2 <= hardSquared) return 0;
            if (d2 >= outerSquared) return (byte)a;
            return (byte)(a * (Math.Sqrt(d2) - hard) / soft);
        }

        if (contiguous)
        {
            // Flood fill from every edge pixel through background-coloured pixels.
            var visited = new bool[w * h];
            var stack = new Stack<int>(w * 4 + h * 4);
            void Push(int i)
            {
                if (!visited[i]) { visited[i] = true; stack.Push(i); }
            }
            for (int x = 0; x < w; x++) { Push(x); Push((h - 1) * w + x); }
            for (int y = 0; y < h; y++) { Push(y * w); Push(y * w + w - 1); }
            int steps = 0;
            while (stack.Count > 0)
            {
                if ((++steps & 0xFFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                int i = stack.Pop();
                byte value = Keep(i);
                pixels[i] = value;
                if (value == 255) continue; // edge of the subject: stop spreading
                int px = i % w;
                if (px > 0) Push(i - 1);
                if (px < w - 1) Push(i + 1);
                if (i >= w) Push(i - w);
                if (i + w < w * h) Push(i + w);
            }
        }
        else
        {
            Parallelism.ForRows(h, w, y =>
            {
                for (int i = y * w, end = i + w; i < end; i++) pixels[i] = Keep(i);
            });
        }
        cancellationToken.ThrowIfCancellationRequested();
        return mask;
    }

    /// Most common colour along the image border — a good default key colour.
    public static RGBAColor DominantEdgeColor(SKImage image)
    {
        int w = Math.Min(image.Width, 256), h = Math.Min(image.Height, 256);
        var rgba = w > 0 && h > 0
            ? ImagePixels.ReadRgba(image, SKAlphaType.Premul, w, h, new SKSamplingOptions(SKFilterMode.Nearest))
            : null;
        if (rgba is null) return RGBAColor.White;
        var counts = new Dictionary<uint, int>();
        var order = new List<uint>();
        void Sample(int x, int y)
        {
            int i = (y * w + x) * 4;
            // Quantise to 5 bits per channel so near-identical colours group together.
            uint key = (uint)(rgba[i] >> 3) << 10 | (uint)(rgba[i + 1] >> 3) << 5 | (uint)(rgba[i + 2] >> 3);
            if (counts.TryGetValue(key, out int n)) counts[key] = n + 1;
            else { counts[key] = 1; order.Add(key); }
        }
        for (int x = 0; x < w; x++) { Sample(x, 0); Sample(x, h - 1); }
        for (int y = 0; y < h; y++) { Sample(0, y); Sample(w - 1, y); }
        if (order.Count == 0) return RGBAColor.White;
        uint best = order[0];
        foreach (var key in order) if (counts[key] > counts[best]) best = key;
        double r = ((best >> 10) & 31) / 31.0, g = ((best >> 5) & 31) / 31.0, b = (best & 31) / 31.0;
        return new RGBAColor(r, g, b);
    }

    /// Final clean-up: grow/shrink the edge and soften it.
    public static MaskBitmap Refine(MaskBitmap mask, int edgeShift, double feather) =>
        mask.Shifted(edgeShift).Feathered(feather);

    /// <see cref="Refine"/> on a background thread.
    public static Task<MaskBitmap> RefineAsync(MaskBitmap mask, int edgeShift, double feather,
                                               CancellationToken cancellationToken = default) =>
        Task.Run(() => Refine(mask, edgeShift, feather), cancellationToken);
}

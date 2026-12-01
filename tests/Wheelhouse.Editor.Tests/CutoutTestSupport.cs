using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Editor.Tests;

/// Runs test code on one thread with a message loop, the way WPF's dispatcher runs the studio:
/// every <c>await</c> in the session comes back to this thread.
sealed class UiThread : SynchronizationContext
{
    readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];
    Thread? _thread;

    public override void Post(SendOrPostCallback d, object? state)
    {
        try
        {
            _queue.Add((d, state));
        }
        catch (InvalidOperationException)
        {
            // The test finished; late continuations (cancelled work) are dropped.
        }
    }

    public override void Send(SendOrPostCallback d, object? state)
    {
        if (Thread.CurrentThread == _thread) d(state);
        else throw new NotSupportedException();
    }

    public static Task Run(Func<Task> body)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = new UiThread();
        var thread = new Thread(() =>
        {
            SetSynchronizationContext(context);
            Task task;
            try
            {
                task = body();
            }
            catch (Exception e)
            {
                task = Task.FromException(e);
            }
            task.ContinueWith(_ => context._queue.CompleteAdding(), TaskScheduler.Default);
            foreach (var (callback, state) in context._queue.GetConsumingEnumerable()) callback(state);
            if (task.Exception is { } error) done.SetException(error.InnerExceptions.Count == 1 ? error.InnerExceptions[0] : error);
            else done.SetResult();
        }) { IsBackground = true, Name = "Test UI thread" };
        context._thread = thread;
        thread.Start();
        return done.Task;
    }
}

/// Synthetic pictures for the Cut-out Studio tests.
static class CutoutImages
{
    public static SKImage Draw(int width, int height, Action<SKCanvas> draw)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb()));
        draw(surface.Canvas);
        return surface.Snapshot();
    }

    /// A photo-like scene: a noisy sky-to-sand gradient with an orange disc on the left and a navy
    /// panel on the right (the same scene the Core detection tests use).
    public static SKImage Photo(int width = 800, int height = 600)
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
            using var disc = new SKPaint { Color = RGBAColor.BrandOrange.ToSKColor(), IsAntialias = true };
            canvas.DrawCircle(width * 0.27f, height * 0.55f, height * 0.2f, disc);
            using var panel = new SKPaint { Color = new SKColor(0x20, 0x30, 0x60), IsAntialias = true };
            canvas.DrawRoundRect(width * 0.64f, height * 0.33f, width * 0.2f, height * 0.4f, 20, 20, panel);
        });
    }

    /// A flat logo: a thick brand-blue ring (an "O" whose white middle is enclosed) and an orange bar
    /// on white.
    public static SKImage Logo(int width = 600, int height = 400)
    {
        return Draw(width, height, canvas =>
        {
            canvas.Clear(SKColors.White);
            using var ring = new SKPaint { Color = RGBAColor.BrandBlue.ToSKColor(), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = height * 0.12f };
            canvas.DrawCircle(width * 0.3f, height * 0.5f, height * 0.28f, ring);
            using var bar = new SKPaint { Color = RGBAColor.BrandOrange.ToSKColor(), IsAntialias = true };
            canvas.DrawRect(width * 0.6f, height * 0.25f, width * 0.25f, height * 0.5f, bar);
        });
    }

    public static byte[] Png(SKImage image) => ImageImport.EncodePng(image)!;
}

/// Builds a design holding one image (optionally with a cut-out mask) and finds the real model.
static class CutoutFixture
{
    public static readonly string? ModelFile = FindModel();

    /// <c>WHEELHOUSE_MODEL_PATH</c>, or <c>models/</c> in the repository (found from the test binaries).
    static string? FindModel()
    {
        var env = Environment.GetEnvironmentVariable("WHEELHOUSE_MODEL_PATH");
        if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "models", SaliencyModel.FileName);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// Skips the test unless the subject-detection model is available.
    public static void RequireModel()
    {
        Assert.SkipWhen(ModelFile is null, $"{SaliencyModel.FileName} not found; run scripts/fetch-model.sh to test subject detection.");
        BackgroundRemover.ModelPath = ModelFile;
    }

    /// A model whose design holds <paramref name="image"/> as its only element. Returns the element id.
    public static (EditorModel Model, Guid Id) ModelWith(TestEnvironment env, SKImage image, MaskBitmap? mask = null)
    {
        var assetId = Guid.NewGuid();
        Guid? maskId = mask is null ? null : Guid.NewGuid();
        var assets = new AssetMap { [assetId] = CutoutImages.Png(image) };
        if (mask is not null) assets[maskId!.Value] = mask.PngData()!;
        var element = new Element(new RectD(100, 100, image.Width / 2.0, image.Height / 2.0),
                                  new ImageContent(assetId, new SizeD(image.Width, image.Height), maskId), "Photo");
        var design = new Design(new SizeD(1080, 1080)) { Elements = new ValueList<Element>([element]), Assets = assets };
        return (env.Model(design), element.Id);
    }

    public static ImageContent Content(EditorModel model, Guid id) => (ImageContent)model.Design.FindElement(id)!.Content;

    /// The element's mask, decoded, or null when it has none.
    public static MaskBitmap? AppliedMask(EditorModel model, Guid id) =>
        Content(model, id).MaskAssetId is { } maskId ? MaskBitmap.FromPng(model.Design.Assets[maskId]) : null;

    /// Where preview snapshots are written for looking at (outside the repository).
    public static string SnapshotPath(string name)
    {
        var dir = Environment.GetEnvironmentVariable("WHEELHOUSE_SNAPSHOT_DIR") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Path.GetTempPath(), "wheelhouse-cutout-previews");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, name);
    }

    public static void Save(SKImage image, string name) => File.WriteAllBytes(SnapshotPath(name), CutoutImages.Png(image));

    /// RGBA (unpremultiplied) of one pixel.
    public static SKColor Pixel(SKImage image, int x, int y)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(1, 1, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        Assert.True(image.ReadPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes, x, y));
        return bitmap.GetPixel(0, 0);
    }
}

/// A cut-out engine the tests control: subject detection can be turned off, scripted, held at a
/// gate or made to fail, and every call is counted. Everything else is the real engine.
sealed class ScriptedCutoutEngine : ICutoutEngine
{
    int _analyses, _keys, _refines;

    public bool Available { get; set; } = true;
    /// Returned instead of running the model (when set).
    public Func<SKImage, SubjectAnalysis>? Analysis { get; set; }
    /// Thrown by detection (when set).
    public Exception? DetectionError { get; set; }
    /// Detection waits for this before finishing (when set).
    public TaskCompletionSource? DetectionGate { get; set; }

    public int AnalysisCalls => _analyses;
    public int ColorKeyCalls => _keys;
    public int RefineCalls => _refines;
    public List<CancellationToken> DetectionTokens { get; } = [];

    public bool IsSubjectDetectionAvailable => Available;

    public async Task<SubjectAnalysis> AnalyzeSubjectsAsync(SKImage image, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _analyses);
        lock (DetectionTokens) DetectionTokens.Add(cancellationToken);
        if (DetectionGate is { } gate) await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (DetectionError is { } error) throw error;
        if (Analysis is { } make) return make(image);
        return await CutoutEngine.Shared.AnalyzeSubjectsAsync(image, cancellationToken).ConfigureAwait(false);
    }

    public Task<MaskBitmap> ColorKeyMaskAsync(SKImage image, RGBAColor key, double tolerance, bool contiguous, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _keys);
        return CutoutEngine.Shared.ColorKeyMaskAsync(image, key, tolerance, contiguous, cancellationToken);
    }

    public Task<MaskBitmap> RefineAsync(MaskBitmap mask, int edgeShift, double feather, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _refines);
        return CutoutEngine.Shared.RefineAsync(mask, edgeShift, feather, cancellationToken);
    }

    public RGBAColor DominantEdgeColor(SKImage image) => CutoutEngine.Shared.DominantEdgeColor(image);

    /// Two subjects for an image: subject 1 = left half (largest), subject 2 = a square on the right.
    public static SubjectAnalysis TwoSubjects(SKImage image)
    {
        int w = image.Width, h = image.Height;
        var left = new MaskBitmap(w, h);
        var right = new MaskBitmap(w, h);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w / 2; x++) left[x, y] = 255;
        }
        for (int y = h / 4; y < h / 2; y++)
        {
            for (int x = w * 3 / 4; x < w * 7 / 8; x++) right[x, y] = 255;
        }
        return new SubjectAnalysis(w, h, new Dictionary<int, MaskBitmap> { [1] = left, [2] = right });
    }
}

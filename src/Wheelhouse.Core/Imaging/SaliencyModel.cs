using Microsoft.ML.OnnxRuntime;
using SkiaSharp;

namespace Wheelhouse.Core;

/// The on-device salient-object model that finds subjects for background removal: ISNet
/// ("isnet-general-use", Apache-2.0) run on the CPU with ONNX Runtime. Nothing leaves the computer.
/// See <c>models/README.md</c> for why this model was chosen and how to fetch it.
///
/// Thread-safe. Predictions run one at a time (each needs several hundred MB of working memory);
/// <see cref="Dispose"/> waits for a running prediction to finish.
public sealed class SaliencyModel : IDisposable
{
    /// File name of the model, looked for in a <c>models</c> folder next to the app.
    public const string FileName = "isnet-general-use.onnx";

    /// SHA-256 of the published model file (rembg release v0.0.0).
    public const string Sha256 = "60920e99c45464f2ba57bee2ad08c919a52bbf852739e96947fbb4358c0d964a";

    /// The model's fixed input: a square RGB image of this size.
    public const int InputSize = 1024;

    /// Where the app ships the model: <c>&lt;app folder&gt;/models/isnet-general-use.onnx</c>.
    public static string DefaultPath => System.IO.Path.Combine(AppContext.BaseDirectory, "models", FileName);

    public string Path { get; }

    readonly InferenceSession session;
    readonly string inputName;
    readonly string outputName;
    readonly SemaphoreSlim gate = new(1, 1);
    bool disposed;

    /// Loads the model (takes a second or so). Throws <see cref="BackgroundRemovalException"/>
    /// with <see cref="BackgroundRemovalError.ModelUnavailable"/> if the file is missing or unreadable.
    public SaliencyModel(string path)
    {
        Path = path;
        if (!File.Exists(path)) throw new BackgroundRemovalException(BackgroundRemovalError.ModelUnavailable);
        try
        {
            using var options = new SessionOptions
            {
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                // Without the arena and memory patterns the peak footprint roughly halves, and it
                // is no slower for one large image at a time.
                EnableCpuMemArena = false,
                EnableMemoryPattern = false,
            };
            options.AppendExecutionProvider_CPU();
            session = new InferenceSession(path, options);
            inputName = session.InputMetadata.Keys.First();
            // The first output is the final, full-resolution prediction (ISNet also exposes its
            // side outputs and intermediate features).
            outputName = session.OutputMetadata.Keys.First();
        }
        catch (OnnxRuntimeException error)
        {
            throw new BackgroundRemovalException(BackgroundRemovalError.ModelUnavailable, error);
        }
    }

    /// Predicts how likely each part of the image is to be the subject (0 = background,
    /// 1 = subject). The map covers the whole image, at the model's resolution.
    public SaliencyMap Predict(SKImage image, CancellationToken cancellationToken = default)
    {
        var (input, content) = Preprocess(image) ?? throw new BackgroundRemovalException(BackgroundRemovalError.UnsupportedImage);
        cancellationToken.ThrowIfCancellationRequested();
        gate.Wait(cancellationToken);
        float[] output;
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            using var tensor = OrtValue.CreateTensorValueFromMemory(input, [1, 3, InputSize, InputSize]);
            using var runOptions = new RunOptions();
            using var registration = cancellationToken.Register(() => runOptions.Terminate = true);
            try
            {
                using var outputs = session.Run(runOptions, [inputName], [tensor], [outputName]);
                var values = outputs[0].GetTensorDataAsSpan<float>();
                if (values.Length != InputSize * InputSize) throw new BackgroundRemovalException(BackgroundRemovalError.UnsupportedImage);
                output = values.ToArray();
            }
            catch (OnnxRuntimeException) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
        }
        finally
        {
            gate.Release();
        }
        // ISNet's output already went through a sigmoid; keep it within 0…1 regardless.
        var map = new float[content.Width * content.Height];
        for (int y = 0; y < content.Height; y++)
        {
            for (int x = 0; x < content.Width; x++)
            {
                float v = output[(content.Top + y) * InputSize + content.Left + x];
                map[y * content.Width + x] = float.IsNaN(v) ? 0 : Math.Clamp(v, 0, 1);
            }
        }
        return new SaliencyMap(map, content.Width, content.Height);
    }

    /// Fraction of the square left as margin on each side when artwork is letterboxed.
    const double LetterboxMargin = 0.08;

    /// The model input — planar RGB scaled to 0…1 and centred (ISNet's mean 0.5, std 1) — and the
    /// part of the square the image occupies.
    ///
    /// Photos are stretched to fill the square, as the model was trained. Artwork on a transparent
    /// or plain background is letterboxed instead, with a margin of that background, so lettering
    /// that touches the image edge isn't mistaken for background; transparent areas are filled
    /// with a colour that contrasts with the artwork.
    static (float[] Input, SKRectI Content)? Preprocess(SKImage image)
    {
        if (image.Width <= 0 || image.Height <= 0) return null;
        var backdrop = PlainBackdrop(image);
        SKRectI content;
        if (backdrop is null)
        {
            content = new SKRectI(0, 0, InputSize, InputSize);
        }
        else
        {
            double scale = InputSize * (1 - 2 * LetterboxMargin) / Math.Max(image.Width, image.Height);
            int w = Math.Max(1, (int)Math.Round(image.Width * scale)), h = Math.Max(1, (int)Math.Round(image.Height * scale));
            int left = (InputSize - w) / 2, top = (InputSize - h) / 2;
            content = new SKRectI(left, top, left + w, top + h);
        }
        var info = new SKImageInfo(InputSize, InputSize, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb());
        using var surface = SKSurface.Create(info);
        if (surface is null) return null;
        surface.Canvas.Clear(backdrop ?? SKColors.White);
        surface.Canvas.DrawImage(image, SKRect.Create(content.Left, content.Top, content.Width, content.Height),
                                 ImagePixels.QualitySampling(image.Width, image.Height, content.Width, content.Height));
        var rgba = new byte[InputSize * InputSize * 4];
        if (!ReadPixels(surface, info, rgba)) return null;
        const int count = InputSize * InputSize;
        var input = new float[3 * count];
        for (int i = 0; i < count; i++)
        {
            input[i] = rgba[i * 4] / 255f - 0.5f;
            input[count + i] = rgba[i * 4 + 1] / 255f - 0.5f;
            input[2 * count + i] = rgba[i * 4 + 2] / 255f - 0.5f;
        }
        return (input, content);
    }

    static unsafe bool ReadPixels(SKSurface surface, SKImageInfo info, byte[] destination)
    {
        fixed (byte* p = destination) return surface.ReadPixels(info, (IntPtr)p, info.RowBytes, 0, 0);
    }

    /// The colour to surround artwork with, or null for photos. Artwork means a mostly transparent
    /// border (filled with white behind dark or colourful artwork, black behind light artwork) or
    /// a border that is almost entirely one colour (filled with that colour).
    static SKColor? PlainBackdrop(SKImage image)
    {
        int w = Math.Min(image.Width, 256), h = Math.Min(image.Height, 256);
        var rgba = ImagePixels.ReadRgba(image, SKAlphaType.Premul, w, h);
        if (rgba is null) return null;
        var border = new List<int>(2 * (w + h));
        for (int x = 0; x < w; x++) { border.Add(x); border.Add((h - 1) * w + x); }
        for (int y = 1; y < h - 1; y++) { border.Add(y * w); border.Add(y * w + w - 1); }

        if (image.AlphaType != SKAlphaType.Opaque)
        {
            int transparent = border.Count(i => rgba[i * 4 + 3] < 128);
            if (transparent >= border.Count / 4)
            {
                double luminance = 0, weight = 0;
                for (int i = 0; i < w * h; i++)
                {
                    int a = rgba[i * 4 + 3];
                    if (a == 0) continue;
                    // Premultiplied values over total alpha = the alpha-weighted mean colour.
                    luminance += 0.2126 * rgba[i * 4] + 0.7152 * rgba[i * 4 + 1] + 0.0722 * rgba[i * 4 + 2];
                    weight += a;
                }
                return weight > 0 && luminance / weight > 0.75 ? SKColors.Black : SKColors.White;
            }
        }

        // Plain background: nearly every border pixel close to the median border colour.
        int Median(int channel)
        {
            var values = border.Select(i => (int)rgba[i * 4 + channel]).Order().ToList();
            return values[values.Count / 2];
        }
        int mr = Median(0), mg = Median(1), mb = Median(2);
        int close = border.Count(i =>
        {
            int dr = rgba[i * 4] - mr, dg = rgba[i * 4 + 1] - mg, db = rgba[i * 4 + 2] - mb;
            return rgba[i * 4 + 3] == 255 && dr * dr + dg * dg + db * db <= 18 * 18;
        });
        return close >= border.Count * 0.9 ? new SKColor((byte)mr, (byte)mg, (byte)mb) : null;
    }

    public void Dispose()
    {
        gate.Wait();
        try
        {
            if (disposed) return;
            disposed = true;
            session.Dispose();
        }
        finally
        {
            gate.Release();
        }
    }
}

/// A saliency prediction covering a whole image (row-major, top row first, values 0…1).
public sealed record SaliencyMap(float[] Values, int Width, int Height);

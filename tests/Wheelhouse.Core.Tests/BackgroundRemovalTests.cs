using System.Diagnostics;
using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Core.Tests;

/// How a saliency prediction becomes pickable subjects. Uses hand-made saliency maps, so it runs
/// without the model.
public class SubjectSplittingTests
{
    /// A 200 × 100 saliency map with soft-edged discs (centre x, centre y, radius, value).
    static SaliencyMap Map(params (double X, double Y, double R, float Value)[] discs)
    {
        const int w = 200, h = 100;
        var values = new float[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                foreach (var d in discs)
                {
                    double dist = Math.Sqrt((x + 0.5 - d.X) * (x + 0.5 - d.X) + (y + 0.5 - d.Y) * (y + 0.5 - d.Y));
                    // 2-px soft edge.
                    float v = d.Value * (float)Math.Clamp((d.R + 1 - dist) / 2, 0, 1);
                    values[y * w + x] = Math.Max(values[y * w + x], v);
                }
            }
        }
        return new SaliencyMap(values, w, h);
    }

    static SubjectAnalysis Split(SaliencyMap map, byte[]? alpha = null) =>
        SubjectSplitter.Split(map, 800, 400, alpha, TestContext.Current.CancellationToken);

    [Fact]
    public void SeparateObjectsBecomeSubjectsLargestFirst()
    {
        // Map coordinates ×4 = image coordinates.
        var analysis = Split(Map((50, 50, 20, 1), (150, 50, 15, 1)));
        Assert.Equal([1, 2], analysis.SubjectIndices);
        Assert.False(analysis.IsEmpty);
        Assert.Equal((800, 400), (analysis.Width, analysis.Height));
        Assert.True(analysis.Subjects[1][200, 200] > 250);
        Assert.Equal(0, analysis.Subjects[2][200, 200]);
        Assert.True(analysis.Subjects[2][600, 200] > 250);
        Assert.Equal(0, analysis.Subjects[1][600, 200]);
        Assert.True(analysis.Subjects[1].Coverage > analysis.Subjects[2].Coverage);

        Assert.Equal(1, analysis.SubjectAt(new PointD(200, 200)));
        Assert.Equal(2, analysis.SubjectAt(new PointD(600, 200)));
        Assert.Null(analysis.SubjectAt(new PointD(10, 390)));
        Assert.Null(analysis.SubjectAt(new PointD(-5, 10)));
        Assert.Null(analysis.SubjectAt(new PointD(800, 10)));

        var both = analysis.Mask([1, 2]);
        Assert.Equal(MaskBitmap.Union(analysis.Subjects[1], analysis.Subjects[2]), both);
        Assert.Equal(analysis.Subjects[1], analysis.Mask([1, 99]));
        Assert.Equal(0, analysis.Mask([]).Coverage);
    }

    [Fact]
    public void SubjectsKeepTheirSoftEdges()
    {
        var analysis = Split(Map((100, 50, 30, 1)));
        var mask = analysis.Subjects[1];
        // The map's 2-px soft edge becomes ~8 px at 4× and must survive with intermediate values.
        int soft = 0;
        for (int x = 400; x < 800; x++) if (mask[x, 200] is > 10 and < 245) soft++;
        Assert.InRange(soft, 4, 16);
        for (int x = 401; x < 800; x++) Assert.True(mask[x, 200] <= mask[x - 1, 200] + 1);
    }

    [Fact]
    public void SpecksAndFaintAreasFarFromSubjectsAreDropped()
    {
        var map = Map((50, 50, 20, 1), (100, 90, 1.5, 1), (150, 12, 8, 0.3f));
        var analysis = Split(map);
        Assert.Equal([1], analysis.SubjectIndices);
        var mask = analysis.Mask(analysis.SubjectIndices);
        Assert.Equal(0, mask[400, 360]); // the speck
        Assert.Equal(0, mask[600, 48]);  // the faint blob
        Assert.True(mask[200, 200] > 250);
    }

    [Fact]
    public void FaintAreasNextToASubjectStay()
    {
        // A faint shadow touching the subject is part of it (the model's soft "maybe").
        var analysis = Split(Map((50, 50, 20, 1), (73, 50, 6, 0.3f)));
        var mask = analysis.Subjects[1];
        Assert.InRange(mask[4 * 74, 200], 60, 90);
    }

    [Fact]
    public void NearbyPartsFormOneSubject()
    {
        // Letters of a word: parts 2 map px (8 image px) apart join up.
        var letters = Split(Map((40, 50, 9, 1), (60, 50, 9, 1), (80, 50, 9, 1)));
        Assert.Equal([1], letters.SubjectIndices);
        var spread = Split(Map((30, 50, 9, 1), (100, 50, 9, 1), (170, 50, 9, 1)));
        Assert.Equal([1, 2, 3], spread.SubjectIndices);
    }

    [Fact]
    public void AtMostEightSubjectsAndNothingIsLost()
    {
        var discs = Enumerable.Range(0, 10).Select(i => (X: 10.0 + i * 20, Y: 50.0, R: 6.0 - i * 0.2, Value: 1f)).ToArray();
        var analysis = Split(Map(discs));
        Assert.Equal(8, analysis.Subjects.Count);
        var union = analysis.Mask(analysis.SubjectIndices);
        foreach (var d in discs) Assert.True(union[(int)(d.X * 4), 200] > 250);
    }

    [Fact]
    public void NoSolidAreaMeansNoSubject()
    {
        var error = Assert.Throws<BackgroundRemovalException>(() => Split(Map((50, 50, 30, 0.4f))));
        Assert.Equal(BackgroundRemovalError.NoSubjectFound, error.Error);
        Assert.Equal("No clear subject was found. Try Colour Key for logos and flat backgrounds, or paint the area to keep.", error.Message);
        Assert.Throws<BackgroundRemovalException>(() => Split(Map((50, 50, 1, 1)))); // only a speck
    }

    [Fact]
    public void TransparentPixelsStayOut()
    {
        var alpha = Enumerable.Repeat((byte)255, 800 * 400).ToArray();
        for (int y = 0; y < 400; y++) for (int x = 0; x < 200; x++) alpha[y * 800 + x] = 0;
        var analysis = Split(Map((50, 50, 20, 1)), alpha);
        Assert.Equal(0, analysis.Subjects[1][150, 200]);
        Assert.True(analysis.Subjects[1][250, 200] > 250);
    }

    [Fact]
    public void LabelsWorkWithoutAMap()
    {
        var mask = new MaskBitmap(10, 10);
        mask[3, 3] = 200;
        var analysis = new SubjectAnalysis(10, 10, new Dictionary<int, MaskBitmap> { [4] = mask });
        Assert.Equal(4, analysis.SubjectAt(new PointD(3.7, 3.2)));
        Assert.Null(analysis.SubjectAt(new PointD(5, 5)));
        Assert.Null(analysis.SubjectAt(new PointD(10, 0)));
    }
}

/// Subject detection with the real model. Skipped when the model hasn't been downloaded
/// (<c>scripts/fetch-model.sh</c> or <c>scripts/fetch-model.ps1</c>).
public class BackgroundRemovalTests
{
    static readonly string? ModelFile = FindModel();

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

    static void RequireModel()
    {
        Assert.SkipWhen(ModelFile is null, $"{SaliencyModel.FileName} not found; run scripts/fetch-model.sh to test subject detection.");
        BackgroundRemover.ModelPath = ModelFile;
    }

    static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void MissingModelIsReported()
    {
        var error = Assert.Throws<BackgroundRemovalException>(() => new SaliencyModel(Path.Combine(Path.GetTempPath(), "no-such-model.onnx")));
        Assert.Equal(BackgroundRemovalError.ModelUnavailable, error.Error);
        Assert.EndsWith(Path.Combine("models", SaliencyModel.FileName), SaliencyModel.DefaultPath);
    }

    [Fact]
    public async Task FindsEachObjectInAScene()
    {
        RequireModel();
        using var image = TestImages.Scene(800, 600, objects: true);
        var analysis = await BackgroundRemover.AnalyzeSubjectsAsync(image, Token);
        Assert.Equal(2, analysis.Subjects.Count);
        int? disc = analysis.SubjectAt(new PointD(216, 330)), panel = analysis.SubjectAt(new PointD(592, 318));
        Assert.NotNull(disc);
        Assert.NotNull(panel);
        Assert.NotEqual(disc, panel);
        var mask = analysis.Mask(analysis.SubjectIndices);
        Assert.Equal(800, mask.Width);
        Assert.True(mask[216, 330] > 240 && mask[592, 318] > 240);
        Assert.True(mask[5, 5] < 30 && mask[400, 100] < 30 && mask[400, 590] < 30);
        Assert.InRange(mask.Coverage, 0.12, 0.25);
        // Picking one subject leaves the other out.
        var discOnly = analysis.Mask([disc!.Value]);
        Assert.True(discOnly[592, 318] < 30);
    }

    [Fact]
    public async Task PlainImagesHaveNoSubject()
    {
        RequireModel();
        using var grey = TestImages.Solid(640, 480, new SKColor(128, 128, 128));
        var error = await Assert.ThrowsAsync<BackgroundRemovalException>(() => BackgroundRemover.AnalyzeSubjectsAsync(grey, Token));
        Assert.Equal(BackgroundRemovalError.NoSubjectFound, error.Error);
        using var gradient = TestImages.Scene(800, 600, objects: false);
        error = await Assert.ThrowsAsync<BackgroundRemovalException>(() => BackgroundRemover.AnalyzeSubjectsAsync(gradient, Token));
        Assert.Equal(BackgroundRemovalError.NoSubjectFound, error.Error);
    }

    [Fact]
    public void ArtworkOnWhiteIsFound()
    {
        RequireModel();
        using var image = TestImages.Draw(600, 600, canvas =>
        {
            canvas.Clear(SKColors.White);
            using var ring = new SKPaint { Color = RGBAColor.BrandOrange.ToSKColor(), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 60 };
            canvas.DrawCircle(300, 330, 170, ring);
            using var bar = new SKPaint { Color = RGBAColor.BrandOrange.ToSKColor(), IsAntialias = true };
            canvas.DrawRoundRect(250, 60, 80, 300, 40, 40, bar);
        });
        var analysis = BackgroundRemover.AnalyzeSubjects(image, Token);
        Assert.Single(analysis.Subjects);
        var mask = analysis.Subjects[1];
        Assert.True(mask[130, 330] > 230 && mask[290, 100] > 230); // ring and bar
        Assert.True(mask[5, 5] < 30 && mask[590, 590] < 30);
    }

    [Fact]
    public void TransparentArtworkTouchingTheEdgesIsKept()
    {
        // Tightly cropped lettering on a transparent background (like a logo PNG) touches the image
        // edges; it must not be mistaken for background.
        RequireModel();
        using var image = TestImages.Draw(900, 260, canvas =>
        {
            canvas.Clear(SKColors.Transparent);
            using var paint = new SKPaint { Color = RGBAColor.BrandBlue.ToSKColor(), IsAntialias = true };
            for (int i = 0; i < 6; i++) canvas.DrawRect(i * 155, 0, 120, 260, paint);
        });
        var mask = BackgroundRemover.AnalyzeSubjects(image, Token).Mask(Enumerable.Range(1, 8));
        for (int i = 0; i < 6; i++)
        {
            Assert.True(mask[i * 155 + 60, 130] > 230, $"bar {i}");
            Assert.True(mask[i * 155 + 60, 3] > 200, $"bar {i} top");
            if (i < 5) Assert.Equal(0, mask[i * 155 + 137, 130]); // transparent gap
        }
    }

    [Fact]
    public async Task CancellationStopsDetection()
    {
        RequireModel();
        using var image = TestImages.Scene(800, 600, objects: true);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BackgroundRemover.AnalyzeSubjectsAsync(image, cancelled.Token));

        await BackgroundRemover.PreloadModelAsync();
        using var soon = new CancellationTokenSource();
        var stopwatch = Stopwatch.StartNew();
        var task = BackgroundRemover.AnalyzeSubjectsAsync(image, soon.Token);
        soon.CancelAfter(150);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        TestContext.Current.SendDiagnosticMessage($"Cancelled after {stopwatch.ElapsedMilliseconds} ms");
        // Detection still works afterwards.
        Assert.Equal(2, (await BackgroundRemover.AnalyzeSubjectsAsync(image, Token)).Subjects.Count);
    }

    [Fact]
    public async Task LargePhotosAreQuick()
    {
        RequireModel();
        using var small = TestImages.Scene(800, 600, objects: true);
        using var image = TestImages.Draw(4000, 3000, canvas =>
            canvas.DrawImage(small, new SKRect(0, 0, 4000, 3000), new SKSamplingOptions(SKCubicResampler.Mitchell)));
        await BackgroundRemover.PreloadModelAsync();
        var stopwatch = Stopwatch.StartNew();
        var analysis = await BackgroundRemover.AnalyzeSubjectsAsync(image, Token);
        long elapsed = stopwatch.ElapsedMilliseconds;
        TestContext.Current.SendDiagnosticMessage($"4000×3000 subject detection: {elapsed} ms");
        Assert.Equal(2, analysis.Subjects.Count);
        Assert.Equal(4000, analysis.Subjects[1].Width);
        Assert.True(elapsed < 20_000, $"Detection took {elapsed} ms");
    }

    [Fact]
    public async Task FindsTheSubjectInTheWheelchairLogo()
    {
        // Port of the Mac's Vision test. Uses the user's own logo when present (never committed).
        RequireModel();
        var path = Path.Combine(LogoLibrary.DefaultFolder, "wheelchair-only-logo-coloured.png");
        Assert.SkipUnless(File.Exists(path), "The Wheelie Mods logo folder isn't on this computer.");
        using var image = SKImage.FromEncodedData(path);
        var analysis = await BackgroundRemover.AnalyzeSubjectsAsync(image, Token);
        Assert.False(analysis.IsEmpty);
        var mask = analysis.Mask(analysis.SubjectIndices);
        Assert.Equal(image.Width, mask.Width);
        Assert.True(mask[5, 5] < 30); // corner is background
        Assert.InRange(mask.Coverage, 0.1, 0.9);
    }
}

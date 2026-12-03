using SkiaSharp;
using Wheelhouse.Core;

namespace Wheelhouse.Editor.Tests;

/// A temporary folder plus services that never touch the real settings, fonts or Core renderers.
sealed class TestEnvironment : IDisposable
{
    public TestEnvironment()
    {
        Root = Path.Combine(Path.GetTempPath(), "wheelhouse-editor-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        LogoFolder = Path.Combine(Root, "Logo");
        Preferences = new Preferences(Path.Combine(Root, "settings.json"), LogoFolder);
        Services = new EditorServices
        {
            Preferences = Preferences,
            Importer = Importer,
            LogoFolders = LogoFolders,
            BackgroundRemover = Remover,
            TextMetrics = Text,
            Time = Clock,
        };
    }

    public string Root { get; }
    public string LogoFolder { get; }
    public Preferences Preferences { get; }
    public FakeImporter Importer { get; } = new();
    public LogoFolderService LogoFolders { get; } = new();
    public FakeRemover Remover { get; } = new();
    public FakeTextMetrics Text { get; } = new();
    public FakeClock Clock { get; } = new();
    public EditorServices Services { get; }

    public string PathFor(string name) => Path.Combine(Root, name);

    public EditorModel Model(Design? design = null) => new(design ?? new Design(new SizeD(1080, 1080)), Services);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

/// A clock the tests move by hand.
sealed class FakeClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(double seconds) => Now = Now.AddSeconds(seconds);
}

/// Text metrics with simple, predictable numbers: every character is half the font size wide,
/// lines are font size × line height tall, and words wrap at the box width. Curved text, as in
/// Core, gets a box of its own whatever the width: narrower and taller the more it bends.
sealed class FakeTextMetrics : ITextMetrics
{
    public HashSet<string> InstalledFamilies { get; } = ["Segoe UI", "Georgia", "Consolas", "Bahnschrift", "Arial"];
    /// Families that have no bold or italic faces.
    public HashSet<string> SingleFaceFamilies { get; } = ["Consolas"];

    public SizeD NaturalSize(TextContent content)
    {
        var lines = content.DisplayText.Split('\n');
        var straight = new SizeD(lines.Max(l => l.Length) * content.FontSize * 0.5, lines.Length * LineHeight(content));
        return content.IsCurved ? ArcSize(content, straight) : straight;
    }

    /// The box of curved text: 30% narrower and that much taller at Curve ±100.
    public static SizeD ArcSize(TextContent content, SizeD straight)
    {
        double bend = 0.3 * Math.Abs(content.Curve) / 100;
        return new SizeD(Math.Ceiling(straight.Width * (1 - bend)), Math.Ceiling(straight.Height + straight.Width * bend));
    }

    public SizeD LayoutSize(TextContent content, double width)
    {
        if (content.IsCurved) return NaturalSize(content);
        double charWidth = content.FontSize * 0.5;
        int lines = 0;
        double widest = 0;
        foreach (var paragraph in content.DisplayText.Split('\n'))
        {
            double lineWidth = paragraph.Length * charWidth;
            int count = Math.Max(1, (int)Math.Ceiling(lineWidth / Math.Max(1, width) - 1e-9));
            lines += count;
            widest = Math.Max(widest, Math.Min(lineWidth, width));
        }
        return new SizeD(widest, lines * LineHeight(content));
    }

    static double LineHeight(TextContent content) => content.FontSize * content.LineHeight;

    public bool IsInstalled(string family) => InstalledFamilies.Contains(family);

    public FontFaceTraits Traits(TextContent content) =>
        new(content.PostScriptName.Contains("Bold", StringComparison.Ordinal) ? 700 : 400,
            content.PostScriptName.Contains("Italic", StringComparison.Ordinal));

    public string? PostScriptName(string family, int weight, bool italic)
    {
        if (!IsInstalled(family)) return null;
        var compact = family.Replace(" ", "", StringComparison.Ordinal);
        if (SingleFaceFamilies.Contains(family)) return compact;
        var style = (weight >= 600 ? "Bold" : "") + (italic ? "Italic" : "");
        return style.Length == 0 ? compact : $"{compact}-{style}";
    }
}

/// Import results set up per file; image data becomes a 200 × 100 image.
sealed class FakeImporter : IAssetImporter
{
    public Dictionary<string, Func<SvgImportResult>> Files { get; } = new(StringComparer.Ordinal);
    public SizeD ImageSize { get; set; } = new(200, 100);
    public List<(string Path, bool Linked)> FileRequests { get; } = [];

    public SvgImportResult ElementsFromFile(string path, bool linked = false)
    {
        FileRequests.Add((path, linked));
        if (Files.TryGetValue(path, out var make)) return make();
        throw new FileNotFoundException("The file couldn't be opened.", path);
    }

    public SvgImportResult ElementsFromImageData(byte[] data, string? name = null)
    {
        if (data.Length == 0) throw new ImageImportException();
        var id = Guid.NewGuid();
        var element = new Element(new RectD(PointD.Zero, ImageSize), new ImageContent(id, ImageSize), name);
        return new SvgImportResult { Size = ImageSize, Elements = [element], Assets = new AssetMap { [id] = data } };
    }

    public ImageImport.Prepared PrepareImage(byte[] data) =>
        data.Length == 0 ? throw new ImageImportException() : new ImageImport.Prepared(data, ImageSize);

    /// A vector logo result: one square path in a 100 × 50 view box at the origin.
    public static SvgImportResult Vector(double width = 100, double height = 50, string? sourcePath = null, RGBAColor? fill = null)
    {
        var path = new VectorPath(PathData.Parse($"M0 0 H{width} V{height} H0 Z"), fill ?? RGBAColor.BrandBlue);
        var source = sourcePath is null ? null : new LinkedSource(sourcePath, DateTimeOffset.UtcNow);
        var content = new VectorContent([path], new RectD(0, 0, width, height), source);
        return new SvgImportResult { Size = new SizeD(width, height), Elements = [new Element(new RectD(0, 0, width, height), content)] };
    }
}

/// A cut-out mask with fixed numbers.
sealed class FakeMask(double coverage, bool fullyOpaque = false) : ICutoutMask
{
    public int Width => 10;
    public int Height => 10;
    public double Coverage => coverage;
    public bool IsFullyOpaque => fullyOpaque;
    public byte[]? PngData() => [1, 2, 3];
}

/// Background removal with scripted results.
sealed class FakeRemover : IBackgroundRemover
{
    public ICutoutMask? SubjectMask { get; set; } = new FakeMask(0.5);
    public ICutoutMask ColorKeyMask { get; set; } = new FakeMask(0.6);
    public TaskCompletionSource? Gate { get; set; }

    public SKImage? Decode(byte[] data)
    {
        using var bitmap = new SKBitmap(4, 4);
        return SKImage.FromBitmap(bitmap);
    }

    public async Task<ICutoutMask> SubjectMaskAsync(SKImage image, CancellationToken cancellationToken = default)
    {
        if (Gate is { } gate) await gate.Task;
        return SubjectMask ?? throw new InvalidOperationException("No subject found.");
    }

    public RGBAColor DominantEdgeColor(SKImage image) => RGBAColor.White;

    public Task<ICutoutMask> ColorKeyMaskAsync(SKImage image, RGBAColor key, double tolerance, bool contiguous,
                                               CancellationToken cancellationToken = default) => Task.FromResult(ColorKeyMask);
}

/// An in-memory clipboard.
sealed class MemoryPasteboard : IPasteboard
{
    public byte[]? Elements { get; set; }
    public List<string> Files { get; set; } = [];
    public byte[]? Svg { get; set; }
    public byte[]? Image { get; set; }
    public string? PlainText { get; set; }

    public byte[]? ElementsData() => Elements;
    public IReadOnlyList<string> FilePaths() => Files;
    public byte[]? SvgData() => Svg;
    public byte[]? ImageData() => Image;
    public string? Text() => PlainText;

    public bool HasElements => Elements is not null;
    public bool HasFiles => Files.Count > 0;
    public bool HasSvg => Svg is not null;
    public bool HasImage => Image is not null;
    public bool HasText => PlainText is not null;
}

static class Make
{
    public static Element Rect(double x, double y, double w, double h, string? name = null) =>
        new(new RectD(x, y, w, h), new ShapeContent(ShapeKind.Rectangle), name);

    public static Element Text(string text, double x = 100, double y = 100, double width = 400, double fontSize = 40) =>
        new(new RectD(x, y, width, fontSize * 1.15), new TextContent(text) { FontFamily = "Segoe UI", PostScriptName = "SegoeUI", FontSize = fontSize });

    public static Element Image(Guid assetId, double x = 0, double y = 0, double w = 200, double h = 100) =>
        new(new RectD(x, y, w, h), new ImageContent(assetId, new SizeD(w, h)));

    public static Design Design(params Element[] elements) =>
        new(new SizeD(1080, 1080)) { Elements = new ValueList<Element>(elements) };
}

static class Fixtures
{
    public static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
}

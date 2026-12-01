using System.Text.Json.Nodes;
using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Editor.Tests;

public class PreferencesTests
{
    [Fact]
    public void DefaultsMatchTheMac()
    {
        using var env = new TestEnvironment();
        var preferences = env.Preferences;
        Assert.Equal(env.LogoFolder, preferences.LogoFolder);
        Assert.True(preferences.SvgTextAsOutlines);
        Assert.True(preferences.SnappingEnabled);
        Assert.Empty(preferences.RecentFonts);
        Assert.Equal("png", preferences.LastExportFormat);
        Assert.Equal(2, preferences.LastExportScale);
        Assert.False(File.Exists(preferences.FilePath)); // nothing written until something changes
    }

    [Fact]
    public void SettingsArePersistedUnderTheMacKeyNames()
    {
        using var env = new TestEnvironment();
        var path = env.PathFor("settings.json");
        var preferences = new Preferences(path, env.LogoFolder)
        {
            LogoFolder = env.PathFor("Brand"),
            SvgTextAsOutlines = false,
            SnappingEnabled = false,
            LastExportFormat = "svg",
            LastExportScale = 300.0 / 96,
        };
        preferences.NoteFontUsed("Georgia");

        var json = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal(env.PathFor("Brand"), json["LogoFolderPath"]!.GetValue<string>());
        Assert.False(json["SVGTextAsOutlines"]!.GetValue<bool>());
        Assert.Equal("Georgia", json["RecentFontFamilies"]![0]!.GetValue<string>());

        var reloaded = new Preferences(path, env.LogoFolder);
        Assert.Equal(env.PathFor("Brand"), reloaded.LogoFolder);
        Assert.False(reloaded.SvgTextAsOutlines);
        Assert.False(reloaded.SnappingEnabled);
        Assert.Equal("svg", reloaded.LastExportFormat);
        Assert.Equal(300.0 / 96, reloaded.LastExportScale);
        Assert.Equal(["Georgia"], reloaded.RecentFonts);
    }

    [Fact]
    public void UnknownKeysAreKeptAndDamagedFilesGiveDefaults()
    {
        using var env = new TestEnvironment();
        var path = env.PathFor("settings.json");
        File.WriteAllText(path, """{"FutureSetting": 42, "SnappingEnabled": false}""");
        var preferences = new Preferences(path, env.LogoFolder);
        Assert.False(preferences.SnappingEnabled);
        preferences.LastExportFormat = "pdf";
        Assert.Equal(42, JsonNode.Parse(File.ReadAllText(path))!["FutureSetting"]!.GetValue<int>());

        File.WriteAllText(path, "{ damaged");
        Assert.True(new Preferences(path, env.LogoFolder).SnappingEnabled);
    }

    [Fact]
    public void RecentListsAreMostRecentFirstAndCapped()
    {
        using var env = new TestEnvironment();
        var preferences = env.Preferences;
        for (int i = 0; i < 10; i++) preferences.NoteFontUsed($"Font {i}");
        preferences.NoteFontUsed("Font 5");
        Assert.Equal(Preferences.MaxRecentFonts, preferences.RecentFonts.Count);
        Assert.Equal(["Font 5", "Font 9", "Font 8"], preferences.RecentFonts.Take(3));

        for (int i = 0; i < 12; i++) preferences.NoteDocumentOpened(env.PathFor($"{i}.wheelhouse"));
        preferences.NoteDocumentOpened(env.PathFor("3.wheelhouse"));
        Assert.Equal(Preferences.MaxRecentDocuments, preferences.RecentDocuments.Count);
        Assert.Equal(env.PathFor("3.wheelhouse"), preferences.RecentDocuments[0]);
        Assert.Equal(1, preferences.RecentDocuments.Count(p => p == env.PathFor("3.wheelhouse")));
        preferences.ClearRecentDocuments();
        Assert.Empty(preferences.RecentDocuments);
    }

    [Fact]
    public void ChangesAreAnnounced()
    {
        using var env = new TestEnvironment();
        var changed = new List<string?>();
        env.Preferences.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        env.Preferences.LogoFolder = env.PathFor("Other");
        env.Preferences.SnappingEnabled = false;
        env.Preferences.SnappingEnabled = false;
        Assert.Equal([nameof(Preferences.LogoFolder), nameof(Preferences.SnappingEnabled)], changed);
    }

    [Fact]
    public void TheEditorRemembersSnapping()
    {
        using var env = new TestEnvironment();
        var model = env.Model();
        Assert.True(model.SnappingEnabled);
        model.SnappingEnabled = false;
        Assert.False(env.Preferences.SnappingEnabled);
        Assert.False(env.Model().SnappingEnabled);
    }
}

public class LogoLibraryTests
{
    static void Touch(string folder, params string[] names)
    {
        Directory.CreateDirectory(folder);
        foreach (var name in names) File.WriteAllText(Path.Combine(folder, name), "x");
    }

    [Fact]
    public void ScanListsSvgFirstThenNamesInNaturalOrder()
    {
        using var env = new TestEnvironment();
        Touch(env.LogoFolder, "Logo 10.png", "logo 2.png", "wheel-mark.svg", "Badge.SVG", ".hidden.svg", "notes.txt", "photo.jpeg");
        var files = new LogoFolderService().Scan(env.LogoFolder);
        Assert.Equal(["Badge", "Wheel Mark", "Logo 2", "Logo 10", "Photo"], files.Select(f => f.Name));
        Assert.Equal(LogoFileKind.Svg, files[0].Kind);
        Assert.Equal("SVG", files[0].FileExtension);
        Assert.Equal(LogoFileKind.Raster, files[^1].Kind);
        Assert.Empty(new LogoFolderService().Scan(env.PathFor("missing")));
    }

    [Fact]
    public async Task ReloadingKeepsThumbnailsOfUnchangedFiles()
    {
        using var env = new TestEnvironment();
        Touch(env.LogoFolder, "a.svg", "b.png");
        var service = new CountingService();
        using var library = new LogoLibraryModel(env.Preferences, service, loadNow: false);

        await library.Reload();
        Assert.Equal(2, library.Items.Count);
        Assert.All(library.Items, i => Assert.NotNull(i.Thumbnail));
        Assert.Equal(2, service.Thumbnails);
        Assert.False(library.FolderMissing);
        Assert.Equal([RGBAColor.BrandOrange], library.BrandColors);

        File.SetLastWriteTimeUtc(Path.Combine(env.LogoFolder, "b.png"), DateTime.UtcNow.AddMinutes(5));
        await library.ReloadIfChanged();
        Assert.Equal(3, service.Thumbnails); // only b.png was drawn again

        await library.ReloadIfChanged();
        Assert.Equal(3, service.Thumbnails);
    }

    [Fact]
    public async Task AMissingFolderIsReported()
    {
        using var env = new TestEnvironment();
        using var library = new LogoLibraryModel(env.Preferences, new CountingService(), loadNow: false);
        await library.Reload();
        Assert.True(library.FolderMissing);
        Assert.Empty(library.Items);
    }

    [Fact]
    public async Task ChoosingAnotherFolderReloads()
    {
        using var env = new TestEnvironment();
        var other = env.PathFor("Other");
        Touch(other, "x.svg");
        using var library = new LogoLibraryModel(env.Preferences, new CountingService(), loadNow: false);
        var reloaded = new TaskCompletionSource();
        library.Reloaded += (_, _) => reloaded.TrySetResult();
        env.Preferences.LogoFolder = other;
        await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(other, library.Folder);
        Assert.Single(library.Items);
    }

    [Fact]
    public async Task NewFilesInTheFolderShowUp()
    {
        using var env = new TestEnvironment();
        Touch(env.LogoFolder, "first.svg");
        using var library = new LogoLibraryModel(env.Preferences, new CountingService(), loadNow: false) { DebounceInterval = TimeSpan.FromMilliseconds(50) };
        await library.Reload();
        Assert.Single(library.Items);

        var seen = new TaskCompletionSource();
        library.Reloaded += (_, _) => { if (library.Items.Count == 2) seen.TrySetResult(); };
        Touch(env.LogoFolder, "second.svg");
        await seen.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Assert.Equal(["First", "Second"], library.Items.Select(i => i.Name));
    }

    [Fact]
    public void BrandPaletteStartsWithTheWheelieModsColours()
    {
        var library = new[] { RGBAColor.BrandOrange, RGBAColor.FromHex("#00aa00")!.Value };
        Assert.Equal([RGBAColor.BrandBlue, RGBAColor.BrandOrange, RGBAColor.FromHex("#00aa00")!.Value], BrandPalette.Colors(library));
        var strip = BrandPalette.SwatchStrip(library);
        Assert.Equal(8, strip.Count);
        Assert.Equal(RGBAColor.Black, strip[^1]);
    }

    /// Scans the real folder but draws 1 × 1 thumbnails and reports one brand colour.
    sealed class CountingService : ILogoFolderService
    {
        readonly LogoFolderService _real = new();
        int _thumbnails;
        public int Thumbnails => _thumbnails;
        public string DefaultFolder => _real.DefaultFolder;
        public IReadOnlyList<LogoFile> Scan(string folder) => _real.Scan(folder);
        public IReadOnlyList<RGBAColor> BrandColors(IReadOnlyList<LogoFile> files) => [RGBAColor.BrandOrange];

        public SKImage? Thumbnail(LogoFile file, int maxSide)
        {
            Interlocked.Increment(ref _thumbnails);
            using var bitmap = new SKBitmap(1, 1);
            return SKImage.FromBitmap(bitmap);
        }

        public string? ResolveLinkedSource(LinkedSource source, string logoFolder) => _real.ResolveLinkedSource(source, logoFolder);
    }
}

public class ExportTests
{
    static byte[] Encode(SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(8, 4);
        bitmap.Erase(SKColors.Coral);
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(format, 90).ToArray();
    }

    [Fact]
    public void PngAndJpegCarryTheResolution()
    {
        var png = ImageDpi.SetPngDpi(Encode(SKEncodedImageFormat.Png), 300);
        Assert.Equal(300, ImageDpi.ReadDpi(png)!.Value, 0);
        png = ImageDpi.SetPngDpi(png, 600); // replaces, doesn't duplicate
        Assert.Equal(600, ImageDpi.ReadDpi(png)!.Value, 0);
        using (var decoded = SKBitmap.Decode(png))
        {
            Assert.Equal(8, decoded.Width); // still a valid PNG
        }

        var jpeg = ImageDpi.SetJpegDpi(Encode(SKEncodedImageFormat.Jpeg), 150);
        Assert.Equal(150, ImageDpi.ReadDpi(jpeg));
        using (var decoded = SKBitmap.Decode(jpeg))
        {
            Assert.Equal(4, decoded.Height);
        }

        Assert.Equal([1, 2, 3], ImageDpi.SetPngDpi([1, 2, 3], 300));
    }

    [Fact]
    public void JpegHeadersAreAddedWhenMissing()
    {
        var bare = Encode(SKEncodedImageFormat.Jpeg);
        if (bare[2] == 0xFF && bare[3] == 0xE0)
        {
            // Strip the JFIF segment to simulate an encoder that doesn't write one.
            int length = (bare[4] << 8) | bare[5];
            bare = [.. bare.AsSpan(0, 2), .. bare.AsSpan(4 + length)];
        }
        var jpeg = ImageDpi.SetJpegDpi(bare, 72);
        Assert.Equal(72, ImageDpi.ReadDpi(jpeg));
        using var decoded = SKBitmap.Decode(jpeg);
        Assert.Equal(8, decoded.Width);
    }

    [Fact]
    public void PrintDesignsOfferDpiAndScreenDesignsMultiples()
    {
        var screen = new Design(new SizeD(1080, 1080));
        var print = new Design(new SizeD(793.7, 1122.5)) { Unit = MeasurementUnit.Mm };
        Assert.False(DesignExporter.IsPhysical(screen));
        Assert.True(DesignExporter.IsPhysical(print));
        Assert.Equal(DesignExporter.ScaleChoices, DesignExporter.ScaleOptions(screen));
        Assert.Equal(300.0 / 96, DesignExporter.DefaultScale(print, 2));
        Assert.Equal(2, DesignExporter.DefaultScale(screen, 300.0 / 96));
        Assert.Equal(3, DesignExporter.DefaultScale(screen, 3));
        Assert.Equal("300 DPI", DesignExporter.ScaleLabel(print, 300.0 / 96));
        Assert.Equal("0.5×", DesignExporter.ScaleLabel(screen, 0.5));
        Assert.Equal((2160, 1080), DesignExporter.PixelSize(new RectD(0, 0, 1080, 540), 2));
        Assert.Equal("285.7 × 285.7 mm", DesignExporter.PhysicalSizeLabel(screen, screen.Bounds)); // 285.74999… mm
        Assert.Equal(ExportFormat.Jpeg, ExportFormatExtensions.FromRawValue("jpeg"));
        Assert.Equal("jpg", ExportFormat.Jpeg.FileExtension());
    }

    [Fact]
    public void TheDialogStartsFromTheLastChoices()
    {
        using var env = new TestEnvironment();
        env.Preferences.LastExportFormat = "svg";
        env.Preferences.SvgTextAsOutlines = false;
        var model = env.Model(new Design(new SizeD(100, 100), transparent: true));
        var settings = DesignExporter.InitialSettings(model);
        Assert.Equal(ExportFormat.Svg, settings.Format);
        Assert.True(settings.Transparent);
        Assert.False(settings.TextAsOutlines);
        Assert.Equal(2, settings.Scale);
    }

    [Fact]
    public void FlatteningDropsTransparencyOntoWhite()
    {
        using var bitmap = new SKBitmap(2, 2);
        bitmap.Erase(SKColors.Transparent);
        using var image = SKImage.FromBitmap(bitmap);
        using var flat = DesignExporter.Flatten(image);
        using var pixels = SKBitmap.FromImage(flat);
        Assert.Equal(SKColors.White, pixels.GetPixel(1, 1));
    }
}

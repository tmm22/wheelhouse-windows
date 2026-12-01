using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Core.Tests;

/// The logo folder: scanning, change detection, linked logos and brand colours.
public sealed class LogoLibraryTests : IDisposable
{
    readonly string folder = Path.Combine(Path.GetTempPath(), "wheelhouse-logo-tests-" + Guid.NewGuid().ToString("N"));

    public LogoLibraryTests() => Directory.CreateDirectory(folder);

    public void Dispose()
    {
        try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
    }

    const string TwoColourSvg = """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 40" width="100" height="40">
          <rect x="0" y="0" width="40" height="40" fill="#e35f41"/>
          <circle cx="60" cy="20" r="10" fill="#e35f41"/>
          <path d="M70 0 L100 0 L100 40 Z" fill="#4e88ca" stroke="#333333" stroke-width="2"/>
          <rect x="45" y="30" width="10" height="10" fill="#ffffff"/>
          <rect x="45" y="0" width="10" height="10" fill="#000000"/>
        </svg>
        """;

    string Write(string name, string contents = "x", DateTime? modified = null)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, contents);
        if (modified is { } date) File.SetLastWriteTimeUtc(path, date);
        return path;
    }

    static byte[] PngBytes(int width, int height)
    {
        using var image = TestImages.Solid(width, height, SKColors.CornflowerBlue);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [Fact]
    public void DisplayNames()
    {
        Assert.Equal("Stacked Logo Coloured", LogoLibrary.DisplayName("stacked-logo-coloured.svg"));
        Assert.Equal("Stacked Logo Coloured", LogoLibrary.DisplayName("stacked-logo_coloured.svg"));
        Assert.Equal("One Line Logo", LogoLibrary.DisplayName("/Users/x/Desktop/Production Designs/Logo/one-line-logo.svg"));
        Assert.Equal("Png Logo", LogoLibrary.DisplayName(@"C:\Users\x\Desktop\Production Designs\Logo\png-logo.png"));
        Assert.Equal(".hidden", LogoLibrary.DisplayName(".hidden"));
    }

    [Fact]
    public void DefaultFolderIsOnTheDesktop()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        Assert.Equal(Path.Combine(desktop, "Production Designs", "Logo"), LogoLibrary.DefaultFolder);
    }

    [Fact]
    public void ScanListsSvgsFirstThenRasterInFinderOrder()
    {
        var modified = new DateTime(2026, 3, 19, 10, 0, 0, DateTimeKind.Utc);
        Write("wheelchair-only-logo.svg", modified: modified);
        Write("A Logo 10.png");
        Write("a logo 2.PNG");
        Write("Banner.jpeg");
        Write(".hidden.svg");
        Write("notes.txt");
        Write("Logo.lbrn2");
        Write("stacked-logo.dxf");
        Write("Bumper.svg");
        Directory.CreateDirectory(Path.Combine(folder, "folder.svg"));

        var assets = LogoLibrary.Scan(folder);
        Assert.Equal(["Bumper.svg", "wheelchair-only-logo.svg", "a logo 2.PNG", "A Logo 10.png", "Banner.jpeg"],
                     assets.Select(a => Path.GetFileName(a.Path)));
        Assert.Equal([LogoAssetKind.Svg, LogoAssetKind.Svg, LogoAssetKind.Raster, LogoAssetKind.Raster, LogoAssetKind.Raster],
                     assets.Select(a => a.Kind));
        var wheelchair = assets[1];
        Assert.Equal("Wheelchair Only Logo", wheelchair.Name);
        Assert.Equal("SVG", wheelchair.FileExtension);
        Assert.Equal(wheelchair.Path, wheelchair.Id);
        Assert.Equal(new DateTimeOffset(modified), wheelchair.Modified);
        Assert.Equal("PNG", assets[2].FileExtension);

        Assert.Empty(LogoLibrary.Scan(Path.Combine(folder, "missing")));
    }

    [Fact]
    public void ChangeDetection()
    {
        var logo = Write("logo.svg", modified: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var known = LogoLibrary.Scan(folder);
        Assert.False(LogoLibrary.HasChanged(known, folder, out _));

        File.SetLastWriteTimeUtc(logo, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        Assert.True(LogoLibrary.HasChanged(known, folder, out var current));
        Assert.False(LogoLibrary.HasChanged(current, folder, out _));

        Write("notes.txt"); // not a logo: no change
        Assert.False(LogoLibrary.HasChanged(current, folder, out _));
        Write("new.png");
        Assert.True(LogoLibrary.HasChanged(current, folder, out current));
        Assert.Equal(2, current.Count);

        Assert.True(LogoLibrary.IsRelevantChange(Path.Combine(folder, "Logo.SVG")));
        Assert.True(LogoLibrary.IsRelevantChange("photo.webp"));
        Assert.False(LogoLibrary.IsRelevantChange("Logo.lbrn2"));
        Assert.False(LogoLibrary.IsRelevantChange(".logo.svg"));
        Assert.False(LogoLibrary.IsRelevantChange("~$logo.png"));
        Assert.Equal(LogoAssetKind.Raster, LogoLibrary.KindOf("x.HEIC"));
        Assert.Null(LogoLibrary.KindOf("x.svgz"));
    }

    [Fact]
    public void LinkedSourcesFromAMacResolveByName()
    {
        var local = Write("one-line-logo.svg");
        var mac = new LinkedSource("/Users/someone/Desktop/Production Designs/Logo/one-line-logo.svg", DateTimeOffset.UtcNow);
        Assert.Equal(local, LogoLibrary.ResolveLinkedSource(mac, folder));

        // Its own path wins when it exists.
        Assert.Equal(local, LogoLibrary.ResolveLinkedSource(new LinkedSource(local, null), Path.Combine(folder, "elsewhere")));

        // Names that differ only in case.
        var caseDifferent = new LinkedSource("/Users/someone/Desktop/Production Designs/Logo/ONE-LINE-LOGO.svg", null);
        var resolved = LogoLibrary.ResolveLinkedSource(caseDifferent, folder);
        Assert.NotNull(resolved);
        Assert.Equal("one-line-logo.svg", Path.GetFileName(resolved), ignoreCase: true);

        Assert.Null(LogoLibrary.ResolveLinkedSource(new LinkedSource("/Users/someone/Logo/missing.svg", null), folder));
        Assert.Null(LogoLibrary.ResolveLinkedSource(new LinkedSource("", null), folder));
        Assert.Null(LogoLibrary.ResolveLinkedSource(new LinkedSource("/x/a.svg", null), Path.Combine(folder, "missing")));

        // Windows paths are understood too.
        var windows = new LinkedSource(@"C:\Users\someone\Desktop\Production Designs\Logo\one-line-logo.svg", null);
        Assert.Equal(local, LogoLibrary.ResolveLinkedSource(windows, folder));
    }

    [Fact]
    public void OutdatedLinkedLogos()
    {
        var saved = new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc);
        Write("logo.svg", modified: saved);
        VectorContent Linked(DateTimeOffset? modified) =>
            new([], new RectD(0, 0, 10, 10), new LinkedSource("/Users/someone/Desktop/Production Designs/Logo/logo.svg", modified));

        Assert.False(LogoLibrary.IsSourceOutdated(Linked(new DateTimeOffset(saved)), folder));
        Assert.False(LogoLibrary.IsSourceOutdated(Linked(new DateTimeOffset(saved).AddSeconds(-0.5)), folder)); // within a second
        Assert.True(LogoLibrary.IsSourceOutdated(Linked(new DateTimeOffset(saved).AddMinutes(-5)), folder));
        Assert.False(LogoLibrary.IsSourceOutdated(Linked(null), folder));
        Assert.False(LogoLibrary.IsSourceOutdated(new VectorContent([], new RectD(0, 0, 1, 1)), folder));
    }

    // MARK: Needs the SVG importer and image import (pass once those ports are merged)

    [Fact]
    public void BrandColoursSkipNeutralsMostUsedFirst()
    {
        Write("a.svg", TwoColourSvg);
        Write("b.svg", """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 10 10"><rect width="10" height="10" fill="#4e88ca" fill-opacity="0.5"/><rect width="5" height="5" fill="#4e88ca"/></svg>""");
        Write("broken.svg", "<svg");
        File.WriteAllBytes(Path.Combine(folder, "c.png"), PngBytes(4, 4));
        var colours = LogoLibrary.BrandColors(LogoLibrary.Scan(folder));
        // Blue: 1 + 2 (alpha ignored); orange: 2; neutrals (#333, white, black) left out.
        Assert.Equal([RGBAColor.BrandBlue, RGBAColor.BrandOrange], colours);
    }

    [Fact]
    public void LogosArePlacedLinked()
    {
        var path = Write("two-colour.svg", TwoColourSvg);
        var asset = LogoLibrary.Scan(folder).Single();
        var result = LogoLibrary.ElementsFromAsset(asset);
        var vector = result.Elements.Select(e => e.Content).OfType<VectorContent>().First();
        Assert.Equal(path, vector.Source?.Path);
        Assert.Null(LogoLibrary.ElementsFromFile(path).Elements.Select(e => e.Content).OfType<VectorContent>().First().Source);
    }

    [Fact]
    public void RasterLogosBecomeImageElements()
    {
        var path = Path.Combine(folder, "png-logo.png");
        File.WriteAllBytes(path, PngBytes(30, 20));
        var result = LogoLibrary.ElementsFromFile(path);
        var element = Assert.Single(result.Elements);
        var image = Assert.IsType<ImageContent>(element.Content);
        Assert.Equal("Png Logo", element.Name);
        Assert.Equal(new SizeD(30, 20), image.PixelSize);
        Assert.Equal(new RectD(0, 0, 30, 20), element.Frame);
        Assert.True(result.Assets.ContainsKey(image.AssetId));
        Assert.Equal(new SizeD(30, 20), result.Size);

        // SVG data pasted as an image is imported as vectors.
        var pasted = LogoLibrary.ElementsFromImageData(System.Text.Encoding.UTF8.GetBytes(TwoColourSvg));
        Assert.Contains(pasted.Elements, e => e.Content is VectorContent);
    }

    [Fact]
    public void LinkedLogosRefreshFromTheLibrary()
    {
        var macPath = "/Users/someone/Desktop/Production Designs/Logo/two-colour.svg";
        var element = new Element(new RectD(100, 100, 200, 200),
                                  new VectorContent([], new RectD(0, 0, 50, 50), new LinkedSource(macPath, new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero))));
        Assert.Null(LogoLibrary.RefreshedFromSource(element, folder)); // file not in the library yet

        Write("two-colour.svg", TwoColourSvg);
        var refreshed = LogoLibrary.RefreshedFromSource(element, folder)!;
        // Same centre, fitted to the new artwork's 100 × 40 proportions.
        Assert.Equal(new RectD(100, 160, 200, 80), refreshed.Frame);
        var vector = Assert.IsType<VectorContent>(refreshed.Content);
        Assert.NotEmpty(vector.Paths);
        Assert.Equal(macPath, vector.Source!.Path); // still links on the Mac that made it
        Assert.True(vector.Source.Modified > new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(element.Id, refreshed.Id);
        Assert.Empty(((VectorContent)element.Content).Paths); // the original is untouched
    }
}

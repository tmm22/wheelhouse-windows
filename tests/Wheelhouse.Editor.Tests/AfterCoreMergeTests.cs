using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Editor.Tests;

/// End-to-end checks through the real Core modules (text layout, rendering, SVG import/export).
/// In a checkout where those modules are still contract stubs, these fail with
/// NotImplementedException; run the rest with <c>-- --filter-not-trait "Requires=CoreMerge"</c>.
[Trait("Requires", "CoreMerge")]
public class AfterCoreMergeTests
{
    static TestEnvironment CoreEnvironment(out EditorServices services)
    {
        var env = new TestEnvironment();
        services = new EditorServices { Preferences = env.Preferences, Time = env.Clock };
        return env;
    }

    [Fact]
    public void TextBoxesFollowTheRealTextLayout()
    {
        using var env = CoreEnvironment(out var services);
        var model = new EditorModel(new Design(new SizeD(1080, 1080)), services);
        model.AddText(TextPreset.All[2], edit: false);
        var element = model.Design.Elements[0];
        var oneLine = element.Frame.Height;
        model.SetText(element.Id, string.Join(" ", Enumerable.Repeat("Wheelie Mods", 20)));
        Assert.True(model.Design.Elements[0].Frame.Height > oneLine * 2);
        Assert.Equal(element.Frame.Y, model.Design.Elements[0].Frame.Y, 6);
    }

    [Fact]
    public void CopiesIncludePngAndSvgForOtherApps()
    {
        using var env = CoreEnvironment(out _);
        var shape = Make.Rect(10, 10, 100, 50);
        var contents = ElementClipboard.Copy([shape], Make.Design(shape), env.Preferences)!;
        Assert.NotNull(contents.Png);
        Assert.NotNull(contents.Svg);
        Assert.Contains("<svg", System.Text.Encoding.UTF8.GetString(contents.Svg!));
    }

    [Fact]
    public void PngExportsHaveTheRequestedSizeAndResolution()
    {
        var design = new Design(new SizeD(400, 200)) { Unit = MeasurementUnit.Mm };
        design.Elements.Add(Make.Rect(10, 10, 100, 50));
        var png = DesignExporter.Export(design, new ExportSettings { Format = ExportFormat.Png, Scale = 300.0 / 96 }, design.Bounds);
        Assert.Equal(300, ImageDpi.ReadDpi(png)!.Value, 0);
        using var bitmap = SkiaSharp.SKBitmap.Decode(png);
        Assert.Equal(1250, bitmap.Width);
    }

    [Fact]
    public void SvgLogosImportAsLinkedVectors()
    {
        var result = AssetImportService.Shared.ElementsFromFile(Fixtures.PathOf("test-logo.svg"), linked: true);
        var vector = Assert.IsType<VectorContent>(result.Elements[0].Content);
        Assert.Equal("test-logo.svg", vector.Source!.FileName);
        Assert.NotEmpty(LogoFolderService.Shared.BrandColors([new LogoFile(Fixtures.PathOf("test-logo.svg"), LogoFileKind.Svg, null)]));
    }

    [Fact]
    public void TheSelectionCanBeSavedToTheLogoLibrary()
    {
        using var env = CoreEnvironment(out var services);
        var shape = Make.Rect(10, 10, 100, 50);
        var model = new EditorModel(Make.Design(shape), services);
        model.Select(shape.Id);
        var path = Path.Combine(env.LogoFolder, model.SuggestedLogoFileName);
        Assert.True(model.SaveSelectionToLogoLibrary(path));
        Assert.Equal("rectangle.svg", Path.GetFileName(path));
        Assert.True(File.Exists(path));
    }
}

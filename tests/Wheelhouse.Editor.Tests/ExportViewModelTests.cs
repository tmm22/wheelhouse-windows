using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Editor.Tests;

/// The export dialog's state, preview and file writing.
public class ExportViewModelTests
{
    static Design Poster(MeasurementUnit unit = MeasurementUnit.Px, RGBAColor? background = null)
    {
        var design = Make.Design(Make.Rect(100, 100, 200, 100, "Box"), Make.Rect(600, 600, 300, 300, "Square"));
        design.Unit = unit;
        design.Background = background;
        return design;
    }

    [Fact]
    public void StartsFromTheLastChoices()
    {
        using var env = new TestEnvironment();
        env.Preferences.LastExportFormat = "svg";
        env.Preferences.LastExportScale = 3;
        env.Preferences.SvgTextAsOutlines = false;
        var vm = new ExportViewModel(env.Model(Poster()), "Poster");
        Assert.Equal(ExportFormat.Svg, vm.Format);
        Assert.Equal(3, vm.Scale);
        Assert.False(vm.TextAsOutlines);
        Assert.True(vm.Transparent); // no background
        Assert.False(vm.CanExportSelection);
        Assert.Equal("Size", vm.ScaleTitle);
        Assert.Equal(["0.5×", "1×", "2×", "3×", "4×"], vm.ScaleOptions.Select(o => o.Label));
        Assert.Equal("3×", vm.SelectedScaleOption?.Label);
        Assert.Equal("Poster.svg", vm.SuggestedFileName);
        Assert.Equal("SVG vector graphic (*.svg)|*.svg", vm.FileFilter);

        // A print design offers DPI and drops a pixel scale it doesn't offer.
        var print = new ExportViewModel(env.Model(Poster(MeasurementUnit.Mm, RGBAColor.White)), "Label");
        Assert.True(print.IsPhysical);
        Assert.Equal("Resolution", print.ScaleTitle);
        Assert.Equal(["72 DPI", "150 DPI", "300 DPI", "600 DPI"], print.ScaleOptions.Select(o => o.Label));
        Assert.Equal(300.0 / 96, print.Scale);
        Assert.False(print.Transparent);
    }

    [Fact]
    public void SizesFollowTheChoices()
    {
        using var env = new TestEnvironment();
        var model = env.Model(Poster(MeasurementUnit.Mm));
        model.Select(model.Design.Elements[0].Id);
        var vm = new ExportViewModel(model, "Label");
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.Format = ExportFormat.Png;
        Assert.True(vm.ShowsScale);
        vm.SelectedScaleOption = vm.ScaleOptions.Single(o => o.Label == "150 DPI");
        Assert.Contains(nameof(ExportViewModel.PixelSizeText), changed);
        vm.SelectedScaleOption = vm.ScaleOptions.Single(o => o.Label == "300 DPI");
        Assert.Equal("3375 × 3375", vm.PixelSizeText); // 1080 px × 300 / 96
        Assert.Equal("Print size", vm.PhysicalSizeTitle);
        Assert.Equal("285.7 × 285.7 mm", vm.PhysicalSizeText);

        Assert.True(vm.CanExportSelection);
        vm.SelectionOnly = true;
        Assert.Equal(new RectD(100, 100, 200, 100), vm.Region);
        Assert.Equal("625 × 313", vm.PixelSizeText);
        Assert.Equal("52.9 × 26.5 mm", vm.PhysicalSizeText);
        vm.SelectedScaleOption = vm.ScaleOptions.Single(o => o.Label == "72 DPI");
        Assert.Equal("150 × 75", vm.PixelSizeText);

        vm.Format = ExportFormat.Pdf;
        Assert.False(vm.ShowsScale);
        Assert.True(vm.ShowsTransparent);
        Assert.Equal("Page size", vm.PhysicalSizeTitle);
        vm.Format = ExportFormat.Jpeg;
        Assert.False(vm.ShowsTransparent);
        Assert.True(vm.ShowsJpegQuality);
        vm.JpegQuality = 0.1;
        Assert.Equal("40%", vm.JpegQualityText);
        vm.JpegQuality = 0.856;
        Assert.Equal("86%", vm.JpegQualityText);
        Assert.Equal("Label.jpg", vm.SuggestedFileName);
        vm.Format = ExportFormat.Svg;
        Assert.True(vm.ShowsTextAsOutlines);
        Assert.Equal("Size", vm.PhysicalSizeTitle);
        vm.TextAsOutlines = false;
        Assert.Equal("Text stays editable but needs the same fonts installed.", vm.TextAsOutlinesHint);
        Assert.Equal(new ExportSettings
        {
            Format = ExportFormat.Svg,
            SelectionOnly = true,
            Scale = 72.0 / 96,
            Transparent = true,
            JpegQuality = 0.856,
            TextAsOutlines = false,
        }, vm.Settings);
    }

    [Fact]
    public async Task ExportsAPngWithItsDpiAndRemembersTheFolder()
    {
        using var env = new TestEnvironment();
        var model = env.Model(Poster(background: RGBAColor.White));
        var vm = new ExportViewModel(model, "Poster");
        vm.Format = ExportFormat.Png;
        vm.Scale = 0.5;
        var folder = env.PathFor("Exports");
        var path = Path.Combine(folder, vm.SuggestedFileName);

        Assert.True(await vm.ExportAsync(path));
        Assert.False(vm.IsExporting);
        Assert.Null(vm.ErrorText);
        var data = File.ReadAllBytes(path);
        Assert.Equal(48, ImageDpi.ReadDpi(data)!.Value, 1);
        using (var image = ImageImport.Decode(data)!) Assert.Equal((540, 540), (image.Width, image.Height));
        Assert.Equal("Exported Poster.png", model.Toast);
        Assert.Equal("png", env.Preferences.LastExportFormat);
        Assert.Equal(0.5, env.Preferences.LastExportScale);
        Assert.Equal(Path.GetFullPath(folder), env.Preferences.LastExportFolder);
        Assert.Equal(Path.GetFullPath(folder), new ExportViewModel(model, "Poster").InitialDirectory);

        // The folder is saved with the other settings.
        var reloaded = new Preferences(env.Preferences.FilePath, env.LogoFolder);
        Assert.Equal(Path.GetFullPath(folder), reloaded.LastExportFolder);
        reloaded.LastExportFolder = null;
        Assert.Null(new Preferences(env.Preferences.FilePath, env.LogoFolder).LastExportFolder);
    }

    [Fact]
    public async Task ExportsSelectionOnlyAsPdfAndSvg()
    {
        using var env = new TestEnvironment();
        var model = env.Model(Poster(MeasurementUnit.Mm));
        model.Select(model.Design.Elements[1].Id);
        var vm = new ExportViewModel(model, "Plate") { SelectionOnly = true, Format = ExportFormat.Pdf };
        var pdf = env.PathFor("plate.pdf");
        Assert.True(await vm.ExportAsync(pdf));
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(pdf), 0, 4));

        vm.Format = ExportFormat.Svg;
        vm.TextAsOutlines = false;
        var svgPath = env.PathFor("plate.svg");
        Assert.True(await vm.ExportAsync(svgPath));
        var svg = File.ReadAllText(svgPath);
        Assert.Contains("width=\"79.375mm\"", svg); // 300 px in millimetres
        Assert.Contains("viewBox=\"600 600 300 300\"", svg);
        Assert.Contains("data-name=\"Square\"", svg);
        Assert.DoesNotContain("data-name=\"Box\"", svg);
        Assert.False(env.Preferences.SvgTextAsOutlines);
        Assert.Equal("svg", env.Preferences.LastExportFormat);
    }

    [Fact]
    public async Task ReportsFailuresInTheDialog()
    {
        using var env = new TestEnvironment();
        var huge = new Design(new SizeD(6000, 6000)) { Elements = new ValueList<Element>([Make.Rect(0, 0, 10, 10)]) };
        var vm = new ExportViewModel(env.Model(huge), "Huge") { Format = ExportFormat.Png, Scale = 4 };
        Assert.False(await vm.ExportAsync(env.PathFor("huge.png")));
        Assert.Equal("The design couldn't be rendered at that size. Try a smaller size.", vm.ErrorText);
        Assert.False(File.Exists(env.PathFor("huge.png")));

        // Choosing something else clears the message; an unwritable place reports the file.
        vm.Format = ExportFormat.Svg;
        Assert.Null(vm.ErrorText);
        File.WriteAllText(env.PathFor("not-a-folder"), "");
        Assert.False(await vm.ExportAsync(Path.Combine(env.PathFor("not-a-folder"), "huge.svg")));
        Assert.StartsWith("“huge.svg” couldn't be saved.", vm.ErrorText);
        Assert.False(vm.IsExporting);
    }

    [Fact]
    public async Task PreviewShowsWhatWillBeSaved()
    {
        using var env = new TestEnvironment();
        var model = env.Model(Poster());
        var vm = new ExportViewModel(model, "Poster") { Format = ExportFormat.Png, Transparent = true };
        long revision = vm.PreviewRevision;
        using (var png = (await vm.RenderPreviewAsync())!)
        {
            Assert.Equal((440, 440), (png.Width, png.Height));
            Assert.Equal(0, CutoutFixture.Pixel(png, 5, 5).Alpha);
        }
        vm.Format = ExportFormat.Jpeg;
        Assert.True(vm.PreviewRevision > revision);
        using (var jpeg = (await vm.RenderPreviewAsync(200))!)
        {
            Assert.Equal((200, 200), (jpeg.Width, jpeg.Height));
            Assert.Equal(SKColors.White, CutoutFixture.Pixel(jpeg, 2, 2)); // flattened onto white, as saved
            CutoutFixture.Save(jpeg, "export-preview-jpeg.png");
        }
    }

    [Fact]
    public void SuggestedNamesAreValidFileNames()
    {
        using var env = new TestEnvironment();
        var model = env.Model(Poster());
        Assert.Equal("Sale - 50-off.png", new ExportViewModel(model, "Sale - 50/off") { Format = ExportFormat.Png }.SuggestedFileName);
        Assert.Equal("a-b-c.pdf", new ExportViewModel(model, "a:b?c") { Format = ExportFormat.Pdf }.SuggestedFileName);
        Assert.Equal("Design.jpg", new ExportViewModel(model, "  ") { Format = ExportFormat.Jpeg }.SuggestedFileName);
        Assert.Equal("Design.svg", new ExportViewModel(model, "...") { Format = ExportFormat.Svg }.SuggestedFileName);
    }
}

using System.Text;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Core.Tests;

// Port of the Mac version's SVGTests.swift (all three suites).

public class SvgPathParserTests
{
    static PointD P(double x, double y) => new(x, y);

    [Fact]
    public void AbsoluteAndRelativeCommands()
    {
        var path = SvgPathParser.Parse("M10 10 L20 10 l0 10 h-10 v-10 z");
        Assert.Equal([
            PathCommand.Move(P(10, 10)), PathCommand.Line(P(20, 10)), PathCommand.Line(P(20, 20)),
            PathCommand.Line(P(10, 20)), PathCommand.Line(P(10, 10)), PathCommand.Close,
        ], path.Commands);
    }

    [Fact]
    public void ImplicitLinetoAndCompactNumbers()
    {
        var path = SvgPathParser.Parse("m1.5.5 2-1e1-3,4");
        Assert.Equal([
            PathCommand.Move(P(1.5, 0.5)), PathCommand.Line(P(3.5, -9.5)), PathCommand.Line(P(0.5, -5.5)),
        ], path.Commands);
    }

    [Fact]
    public void SmoothCurvesReflectControlPoints()
    {
        var path = SvgPathParser.Parse("M0 0 C0 10 10 10 10 0 S20 -10 20 0");
        var cubic = path.Commands[2];
        Assert.Equal(PathCommandKind.Cubic, cubic.Kind);
        Assert.Equal(P(10, -10), cubic.P1);
        Assert.Equal(P(20, 0), cubic.P3);
    }

    [Fact]
    public void ArcsBecomeCubicsEndingAtTarget()
    {
        var path = SvgPathParser.Parse("M0 50 A50 50 0 0 1 100 50");
        Assert.True(path.Commands.Length >= 3);
        var last = path.Commands[^1];
        Assert.Equal(PathCommandKind.Cubic, last.Kind);
        Assert.True(Math.Abs(last.P3.X - 100) < 1e-6 && Math.Abs(last.P3.Y - 50) < 1e-6);
        // A half circle of radius 50 above the line reaches y ≈ 0.
        Assert.True(Math.Abs(path.Bounds.MinY - 0) < 0.5);
    }

    [Fact]
    public void ArcFlagsWithoutSeparators()
    {
        var path = SvgPathParser.Parse("M0 0a5 5 0 1010 0");
        Assert.True(path.Commands.Length > 1);
    }

    [Fact]
    public void RoundTripThroughSvgString()
    {
        var original = SvgPathParser.Parse("M0 0 Q5 5 10 0 C12 2 14 2 16 0 Z");
        var again = SvgPathParser.Parse(original.SvgString());
        Assert.Equal(original, again);
    }

    [Fact]
    public void RejectsGarbage()
    {
        Assert.Throws<SvgPathException>(() => SvgPathParser.Parse("10 10 L 5"));
    }
}

public class SvgImportTests
{
    static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

    [Fact]
    public void ColorsAndStyles()
    {
        Assert.Equal(RGBAColor.FromHex("4e88ca"), SvgValues.Color("#4e88ca"));
        Assert.Equal(new RGBAColor(1, 0, 0), SvgValues.Color("rgb(255, 0, 0)"));
        Assert.Equal(0.5, SvgValues.Color("rgba(0,0,255,0.5)")?.Alpha);
        Assert.Equal(RGBAColor.FromHex("008080"), SvgValues.Color("teal"));
        Assert.True(SvgValues.Length("25.4mm")!.Value - 96 < 1e-9);
        Assert.Equal(96, SvgValues.Length("1in"));
    }

    [Fact]
    public void GroupsTransformsClassesAndUse()
    {
        var svg = """
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="200" height="100" viewBox="0 0 200 100">
              <style>.brand { fill: #e35f41 } #special { fill: rgb(0, 128, 0); }</style>
              <defs><rect id="tile" width="10" height="10"/></defs>
              <g transform="translate(10 20)" fill="#4e88ca">
                <rect width="20" height="10"/>
                <circle class="brand" cx="50" cy="5" r="5"/>
                <use xlink:href="#tile" x="100" y="0"/>
                <rect id="special" x="150" width="10" height="10"/>
              </g>
              <g display="none"><rect width="500" height="500"/></g>
            </svg>
            """;
        var result = SvgImporter.ImportSvg(Utf8(svg));
        Assert.Equal(new SizeD(200, 100), result.Size);
        Assert.Single(result.Elements);
        var vector = Assert.IsType<VectorContent>(result.Elements[0].Content);
        Assert.Equal(4, vector.Paths.Count);
        Assert.Equal(RGBAColor.FromHex("#4e88ca"), vector.Paths[0].Fill);
        Assert.Equal(RGBAColor.FromHex("#e35f41"), vector.Paths[1].Fill);
        Assert.Equal(RGBAColor.FromHex("#4e88ca"), vector.Paths[2].Fill);
        Assert.Equal("#008000", vector.Paths[3].Fill?.HexString);
        var frame = result.Elements[0].Frame;
        Assert.True(Math.Abs(frame.MinX - 10) < 0.001 && Math.Abs(frame.MinY - 20) < 0.001);
        Assert.True(Math.Abs(frame.MaxX - 170) < 0.001);
    }

    [Fact]
    public void PhysicalUnitsBecomeCssPixels()
    {
        var svg = """<svg xmlns="http://www.w3.org/2000/svg" width="100mm" height="50mm" viewBox="0 0 100 50"><rect width="100" height="50"/></svg>""";
        var result = SvgImporter.ImportSvg(Utf8(svg));
        Assert.True(Math.Abs(result.Size.Width - 377.95) < 0.01);
        Assert.True(Math.Abs(result.Elements[0].Frame.Width - 377.95) < 0.01);
    }

    /// Needs the rendering port (FontResolver, TextLayout).
    [Fact]
    public void TextBecomesEditableText()
    {
        var svg = """
            <svg xmlns="http://www.w3.org/2000/svg" width="400" height="200">
              <text x="200" y="80" font-family="Helvetica, sans-serif" font-size="40" font-weight="bold" fill="#e35f41" text-anchor="middle">Wheelie Mods</text>
            </svg>
            """;
        var result = SvgImporter.ImportSvg(Utf8(svg));
        var text = Assert.IsType<TextContent>(result.Elements.FirstOrDefault()?.Content);
        Assert.Equal("Wheelie Mods", text.Text);
        Assert.Equal(40, text.FontSize);
        Assert.Equal(TextAlignment.Center, text.Alignment);
        Assert.Equal(RGBAColor.FromHex("e35f41"), text.Color);
        Assert.True(Math.Abs(result.Elements[0].Frame.MidX - 200) < 2);
    }

    [Fact]
    public void NotSvgIsRejected()
    {
        Assert.Throws<SvgImportException>(() => SvgImporter.ImportSvg(Utf8("<html></html>")));
    }

    public static readonly TheoryData<string> LogoFiles =
    [
        "stacked-logo-coloured.svg", "one-line-logo-coloured.svg", "wheelchair-only-logo-coloured.svg",
        "stacked-logo.svg", "one-line-logo.svg", "wheelchair-only-logo.svg",
    ];

    /// The Wheelie Mods logo folder (the Mac version's default location); these tests skip when it isn't there.
    internal static string LogoFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Production Designs", "Logo");

    [Theory]
    [MemberData(nameof(LogoFiles))]
    public void ImportsWheelieModsLogos(string file)
    {
        var path = Path.Combine(LogoFolder, file);
        Assert.SkipUnless(File.Exists(path), $"{path} not found");
        var result = SvgImporter.ImportSvg(path, linked: true);
        var element = Assert.Single(result.Elements);
        var vector = Assert.IsType<VectorContent>(element.Content);
        Assert.True(vector.Paths.Count >= 2);
        Assert.Equal(Path.GetFullPath(path), vector.Source?.Path);
        // Artwork should sit inside the SVG's page.
        var page = new RectD(PointD.Zero, result.Size).InsetBy(-2, -2);
        Assert.True(page.Contains(element.Frame));
        if (file.Contains("coloured", StringComparison.Ordinal))
        {
            Assert.Contains(vector.Colors, c => c.HexString == "#e35f41");
        }
    }
}

public class SvgExportTests
{
    /// Needs the rendering port (TextLayout).
    internal static Design SampleDesign()
    {
        var design = new Design(new SizeD(400, 300), RGBAColor.White);
        design.Elements.Add(new Element(new RectD(20, 20, 100, 60),
            new ShapeContent(ShapeKind.Rectangle) { Fill = RGBAColor.BrandBlue, CornerRadius = 8 }) { Rotation = 15 });
        var text = new TextContent("Hello\nWheelhouse")
        {
            FontFamily = "Helvetica", PostScriptName = "Helvetica-Bold", FontSize = 32,
            Color = RGBAColor.BrandOrange, Alignment = TextAlignment.Center,
        };
        var size = new TextLayout(text, 260).Size;
        design.Elements.Add(new Element(new RectD(new PointD(60, 120), size), text));
        var vector = new VectorContent([new VectorPath(SvgPathParser.Parse("M0 0 L10 0 L10 10 Z"), RGBAColor.Black)],
                                       new RectD(0, 0, 10, 10));
        design.Elements.Add(new Element(new RectD(300, 200, 50, 50), vector));
        return design;
    }

    /// Needs the rendering port (ShapeGeometry, TextLayout, FontResolver).
    [Fact]
    public void ExportIsWellFormedAndReimports()
    {
        var design = SampleDesign();
        var svg = SvgExporter.Export(design, new SvgExportOptions { TextAsOutlines = false });
        Assert.Contains("<svg", svg);
        Assert.Contains("Wheelhouse", svg);
        var result = SvgImporter.ImportSvg(Encoding.UTF8.GetBytes(svg));
        Assert.Equal(design.Size, result.Size);
        var kinds = result.Elements.Select(e => e.Kind).ToList();
        Assert.Contains(ElementKind.Text, kinds);
        Assert.Contains(ElementKind.Vector, kinds);
        var text = result.Elements.First(e => e.Kind == ElementKind.Text);
        var content = Assert.IsType<TextContent>(text.Content);
        Assert.Equal("Hello\nWheelhouse", content.Text);
        Assert.Equal(TextAlignment.Center, content.Alignment);
        Assert.True(Math.Abs(text.Frame.MidX - design.Elements[1].Frame.MidX) < 3);
    }

    /// Needs the rendering port (ShapeGeometry, TextLayout).
    [Fact]
    public void OutlinedTextHasNoTextElements()
    {
        var svg = SvgExporter.Export(SampleDesign(), new SvgExportOptions { TextAsOutlines = true });
        Assert.DoesNotContain("<text", svg);
        Assert.All(SvgImporter.ImportSvg(Encoding.UTF8.GetBytes(svg)).Elements, e => Assert.Equal(ElementKind.Vector, e.Kind));
    }

    [Fact]
    public void PhysicalUnitsAreWritten()
    {
        var design = new Design(new SizeD(MeasurementUnit.Mm.ToPixels(100), MeasurementUnit.Mm.ToPixels(50))) { Unit = MeasurementUnit.Mm };
        var svg = SvgExporter.Export(design);
        Assert.Contains("width=\"100mm\"", svg);
        Assert.Contains("height=\"50mm\"", svg);
    }

    [Fact]
    public void LogoRoundTripKeepsGeometry()
    {
        var path = Path.Combine(SvgImportTests.LogoFolder, "stacked-logo-coloured.svg");
        Assert.SkipUnless(File.Exists(path), $"{path} not found");
        var imported = SvgImporter.ImportSvg(path);
        var design = new Design(imported.Size, transparent: true) { Elements = new ValueList<Element>(imported.Elements) };
        var svg = SvgExporter.Export(design);
        var again = SvgImporter.ImportSvg(Encoding.UTF8.GetBytes(svg));
        RectD a = imported.Elements[0].Frame, b = again.Elements[0].Frame;
        Assert.True(Math.Abs(a.MinX - b.MinX) < 0.05 && Math.Abs(a.Width - b.Width) < 0.05 && Math.Abs(a.Height - b.Height) < 0.05);
    }
}

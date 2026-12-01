using System.Diagnostics;
using System.Text;
using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Core.Tests;

/// Importer behaviour beyond the Mac test suite: styling rules, viewports, references, robustness and
/// security. Expected values were checked against the Mac version's importer.
public class SvgImportBehaviourTests
{
    static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

    static SvgImportResult Import(string svg, string? baseDirectory = null) => SvgImporter.ImportSvg(Utf8(svg), baseDirectory);

    static VectorContent SingleVector(SvgImportResult result) => Assert.IsType<VectorContent>(Assert.Single(result.Elements).Content);

    static string TempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wheelhouse-svg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static byte[] TinyPng(int width = 4, int height = 2)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Red);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    // MARK: - Errors

    [Fact]
    public void ErrorsHaveTheMacMessages()
    {
        var malformed = Assert.Throws<SvgImportException>(() => Import("<svg><rect></svg>"));
        Assert.Equal(SvgImportErrorKind.MalformedXml, malformed.Kind);
        Assert.StartsWith("The SVG file could not be read (", malformed.Message);

        var notSvg = Assert.Throws<SvgImportException>(() => Import("<html><body/></html>"));
        Assert.Equal(SvgImportErrorKind.NotSvg, notSvg.Kind);
        Assert.Equal("The file is not an SVG document.", notSvg.Message);

        var empty = Assert.Throws<SvgImportException>(() =>
            Import("""<svg xmlns="http://www.w3.org/2000/svg"><defs><rect id="x" width="1" height="1"/></defs><rect width="0" height="0"/></svg>"""));
        Assert.Equal(SvgImportErrorKind.Empty, empty.Kind);
        Assert.Equal("The SVG file doesn't contain anything Wheelhouse can show.", empty.Message);

        Assert.Equal(SvgImportErrorKind.MalformedXml, Assert.Throws<SvgImportException>(() => SvgImporter.ImportSvg([])).Kind);
        Assert.Equal(SvgImportErrorKind.MalformedXml, Assert.Throws<SvgImportException>(() => Import("<svg/><svg/>")).Kind);
    }

    [Fact]
    public void LooksLikeSvg()
    {
        Assert.True(SvgImporter.LooksLikeSvg(Utf8("<?xml version=\"1.0\"?>\n<svg width=\"1\"/>")));
        Assert.False(SvgImporter.LooksLikeSvg(Utf8("<html></html>")));
        Assert.False(SvgImporter.LooksLikeSvg(Utf8(new string(' ', 5000) + "<svg/>")));
        Assert.False(SvgImporter.LooksLikeSvg([]));
    }

    // MARK: - Shapes and geometry

    [Fact]
    public void BasicShapesUseCoreGraphicsConstruction()
    {
        var result = Import("""
            <svg xmlns="http://www.w3.org/2000/svg" width="300" height="200">
              <rect x="120" y="80" width="10" height="5"/>
              <circle cx="200" cy="50" r="30"/>
              <rect x="10" y="20" width="100" height="50" rx="8" ry="5"/>
              <polyline points="10,10 20,30 30,10 40" fill="none" stroke="purple"/>
              <polygon points="100 100 150 100 125 150"/>
              <line x1="0" y1="0" x2="100" y2="100" stroke="black" fill="red"/>
              <rect width="0" height="5"/>
              <path d="M0 0 L10 10 X 5"/>
            </svg>
            """);
        var paths = SingleVector(result).Paths;
        Assert.Equal(6, paths.Count);
        Assert.Equal("M120,80L130,80L130,85L120,85Z", paths[0].Data.SvgString(null));
        Assert.Equal("M230,50C230,66.568542494 216.56854249399998,80 200,80C183.43145750600002,80 170,66.568542494 170,50"
                     + "C170,33.431457506 183.43145750600002,20 200,20C216.56854249399998,20 230,33.431457506 230,50Z",
                     paths[1].Data.SvgString(null));
        Assert.Equal("M110,45L110,65C110,67.761 106.418,70 102,70L18,70C13.582,70 10,67.761 10,65L10,25C10,22.239 13.582,20 18,20"
                     + "L102,20C106.418,20 110,22.239 110,25Z", paths[2].Data.SvgString());
        Assert.Equal("M10,10L20,30L30,10", paths[3].Data.SvgString());
        Assert.Equal("M100,100L150,100L125,150Z", paths[4].Data.SvgString());
        Assert.Null(paths[5].Fill); // lines are never filled
        Assert.Equal(new RectD(0, 0, 230, 150), result.Elements[0].Frame);
    }

    [Fact]
    public void ThinArtworkIsWidenedToOnePixel()
    {
        var result = Import("""<svg xmlns="http://www.w3.org/2000/svg" width="100" height="100"><path d="M10 10 L10 50" stroke="black"/></svg>""");
        Assert.Equal(new RectD(9.5, 10, 1, 40), result.Elements[0].Frame);
        var dot = Import("""<svg xmlns="http://www.w3.org/2000/svg"><path d="M50 50" stroke="black"/></svg>""");
        Assert.Equal(new RectD(49.5, 49.5, 1, 1), dot.Elements[0].Frame);
        // A move directly followed by another move doesn't count; a trailing move does (as in Core Graphics).
        var moves = Import("""<svg xmlns="http://www.w3.org/2000/svg"><path d="M0 0 M10 10 L20 20" stroke="black"/><path d="M50 50 L60 60 M70 0" stroke="black"/></svg>""");
        Assert.Equal(new RectD(10, 0, 60, 60), moves.Elements[0].Frame);
    }

    [Fact]
    public void BoundsFollowCurveExtremaNotControlPoints()
    {
        var bounds = PathGeometry.TightBounds(SvgPathParser.Parse("M0 0 C0 -100 100 -100 100 0 Q50 50 0 0"));
        Assert.Equal(0, bounds.MinX, 12);
        Assert.Equal(-75, bounds.MinY, 9);
        Assert.Equal(100, bounds.MaxX, 12);
        Assert.Equal(25, bounds.MaxY, 9);
        Assert.True(PathGeometry.TightBounds(PathData.Empty).IsNull);
        Assert.True(PathGeometry.TightBounds(new PathData([PathCommand.Close])).IsNull);
    }

    // MARK: - Viewports and units

    [Theory]
    [InlineData("""width="4in" height="2in" viewBox="-10 -10 100 100" preserveAspectRatio="xMaxYMin meet" """, 384, 192, 211.2, 19.2, 96, 96)]
    [InlineData("""width="200" viewBox="0 0 100 50" preserveAspectRatio="xMinYMax slice" """, 200, 100, 0, 0, 100, 100)]
    [InlineData("""width="200pt" height="100mm" viewBox="0 0 100 50" preserveAspectRatio="none" """, 266.6666666666667, 377.9527559055118, 0, 0, 133.33333333333334, 377.9527559055118)]
    [InlineData("""height="3cm" viewBox="0 0 200 100" """, 226.77165354330708, 113.38582677165354, 0, 0, 56.69291338582677, 56.69291338582677)]
    [InlineData("""width="50%" viewBox="0 0 200 100" """, 100, 50, 0, 0, 25, 25)]
    [InlineData("", 300, 150, 0, 0, 50, 50)]
    public void ViewportsScaleIntoCssPixels(string attributes, double width, double height, double x, double y, double w, double h)
    {
        var result = Import($"""<svg xmlns="http://www.w3.org/2000/svg" {attributes}><rect width="50" height="50"/></svg>""");
        Assert.Equal(width, result.Size.Width, 9);
        Assert.Equal(height, result.Size.Height, 9);
        var frame = result.Elements[0].Frame;
        Assert.Equal(x, frame.X, 9);
        Assert.Equal(y, frame.Y, 9);
        Assert.Equal(w, frame.Width, 9);
        Assert.Equal(h, frame.Height, 9);
    }

    [Fact]
    public void NestedSvgGetsItsOwnViewport()
    {
        var result = Import("""
            <svg xmlns="http://www.w3.org/2000/svg" width="400" height="400">
              <svg x="200" y="200" width="100" height="50" viewBox="0 0 10 10"><rect width="10" height="10"/></svg>
            </svg>
            """);
        Assert.Equal(new RectD(225, 200, 50, 50), result.Elements[0].Frame);
    }

    [Theory]
    [InlineData("12", 12)]
    [InlineData(" 12px ", 12)]
    [InlineData("2.54cm", 96)]
    [InlineData("72pt", 96)]
    [InlineData("1pc", 16)]
    [InlineData("2em", 20)]
    [InlineData("2ex", 10)]
    [InlineData("50%", 40)]
    [InlineData("1 in", 96)]
    [InlineData(".5e1", 5)]
    public void Lengths(string text, double expected)
    {
        Assert.Equal(expected, SvgValues.Length(text, reference: 80, fontSize: 10)!.Value, 9);
    }

    [Theory]
    [InlineData("")]
    [InlineData("px")]
    [InlineData("12 34")]
    [InlineData("inf")]
    [InlineData("NaN")]
    [InlineData("1e999")]
    [InlineData("0x10")]
    [InlineData("auto")]
    public void InvalidLengthsAreIgnored(string text)
    {
        Assert.Null(SvgValues.Length(text));
    }

    [Fact]
    public void Numbers()
    {
        Assert.Equal(0.5, SvgValues.Number("50%"));
        Assert.Equal(0.25, SvgValues.Number(" .25 "));
        Assert.Null(SvgValues.Number("50 %"));
        Assert.Null(SvgValues.Number(null));
    }

    // MARK: - Transforms

    [Fact]
    public void TransformListsApplyRightToLeft()
    {
        var t = SvgValues.Transform("translate(100,50) rotate(90) scale(2 1.5)");
        var p = t.Transform(new PointD(10, 10));
        Assert.Equal(100 - 15, p.X, 9);
        Assert.Equal(50 + 20, p.Y, 9);

        var aboutPoint = SvgValues.Transform("rotate(180 10 10)").Transform(new PointD(0, 0));
        Assert.Equal(20, aboutPoint.X, 9);
        Assert.Equal(20, aboutPoint.Y, 9);

        Assert.Equal(new AffineD(1, 0, Math.Tan(45 * Math.PI / 180), 1, 0, 0), SvgValues.Transform("skewX(45)"));
        Assert.Equal(new AffineD(1, Math.Tan(-30 * Math.PI / 180), 0, 1, 0, 0), SvgValues.Transform("skewY(-30)"));
        Assert.Equal(new AffineD(1, 2, 3, 4, 5, 6), SvgValues.Transform("matrix(1,2,3,4,5,6)"));
        Assert.Equal(AffineD.Scale(3, 3), SvgValues.Transform("scale(3)"));
        Assert.Equal(AffineD.Translation(7, 0), SvgValues.Transform(" , translate(7)"));
        // Unknown functions, wrong argument counts and unterminated lists are ignored.
        Assert.Equal(AffineD.Identity, SvgValues.Transform("perspective(3) matrix(1 2 3) rotate()"));
        Assert.Equal(AffineD.Translation(1, 2), SvgValues.Transform("translate(1 2) scale(5"));
        Assert.Equal(AffineD.Identity, SvgValues.Transform(null));
    }

    // MARK: - Paint and colour

    [Fact]
    public void Paints()
    {
        Assert.Equal(SvgPaint.None, SvgValues.Paint("none"));
        Assert.Equal(SvgPaint.None, SvgValues.Paint("transparent"));
        Assert.Equal(SvgPaint.Current, SvgValues.Paint(" currentColor "));
        Assert.Equal(new SvgPaint.Color(RGBAColor.FromHex("ff0000")!.Value), SvgValues.Paint("RED"));
        Assert.Equal(new SvgPaint.Reference("grad", null), SvgValues.Paint("url(#grad)"));
        Assert.Equal(new SvgPaint.Reference("g2", RGBAColor.FromHex("ff8800")), SvgValues.Paint("url('#g2') #ff8800"));
        Assert.Equal(SvgPaint.None, SvgValues.Paint("url(#broken"));
        Assert.Null(SvgValues.Paint("notacolor"));
        Assert.Null(SvgValues.Paint("  "));
    }

    [Fact]
    public void Colours()
    {
        Assert.Equal(new RGBAColor(0.1, 0.2, 0.3), SvgValues.Color("rgb(10%, 20%, 30%)"));
        Assert.Equal(new RGBAColor(1, 0, 0, 0.25), SvgValues.Color("rgba(255 0 0 / 0.25)"));
        Assert.Equal("#40bf40", SvgValues.Color("hsl(120, 50%, 50%)")?.HexString);
        Assert.Equal(0.5, SvgValues.Color("hsla(200deg, 100%, 25%, 0.5)")?.Alpha);
        Assert.Equal(RGBAColor.FromWhite(0.5), SvgValues.Color("hsl(0, 0%, 50%)"));
        Assert.Equal(RGBAColor.FromHex("#ff00ff88"), SvgValues.Color("#F0F8"));
        Assert.Equal(RGBAColor.FromHex("daa520"), SvgValues.Color("GoldenRod"));
        Assert.Null(SvgValues.Color("rgb(1, 2)"));
        Assert.Null(SvgValues.Color("rgb"));
        Assert.Null(SvgValues.Color("#12345"));
    }

    // MARK: - Styles

    [Fact]
    public void StyleSheetsCascadeBySpecificityThenOrder()
    {
        var result = Import("""
            <svg xmlns="http://www.w3.org/2000/svg" width="300" height="300">
              <style type="text/css"><![CDATA[
                /* comment */ rect { fill: #111 } .a { fill: #222 !important; stroke: #333 } rect.a { fill: #444 }
                #b, .c { fill: lime; stroke-width: 3px; } g > rect { fill: pink } .d:hover { fill: red } * { stroke-linecap: round }
                .e.f { fill: rgb(1,2,3) } [x] { fill: red }
              ]]></style>
              <rect width="10" height="10"/>
              <rect class="a" x="20" width="10" height="10"/>
              <rect class=" a  " id="b" x="40" width="10" height="10"/>
              <circle class="c" cx="70" cy="5" r="5" style="fill: purple; stroke: black"/>
              <circle class="e f" cx="90" cy="5" r="5"/>
              <circle class="e" cx="110" cy="5" r="5" fill="maroon"/>
              <rect x="130" width="10" height="10" fill="url(#grad)"/>
            </svg>
            """);
        var paths = SingleVector(result).Paths;
        string?[] fills = [.. paths.Select(p => p.Fill?.HexString)];
        Assert.Equal(["#111111", "#444444", "#00ff00", "#800080", "#010203", "#800000", "#111111"], fills);
        Assert.Null(paths[0].Stroke);
        Assert.Equal(new Stroke(RGBAColor.FromHex("333333")!.Value, 1, cap: StrokeCap.Round), paths[1].Stroke);
        Assert.Equal(3, paths[2].Stroke!.Width);
        Assert.Equal(RGBAColor.Black, paths[3].Stroke!.Color);
    }

    [Fact]
    public void UnterminatedCommentSwallowsTheRestOfTheCss()
    {
        var result = Import("""
            <svg xmlns="http://www.w3.org/2000/svg">
              <style>rect { fill: #111 } /* unterminated</style>
              <style>.g { fill: red }</style>
              <rect class="g" width="10" height="10"/>
            </svg>
            """);
        Assert.Equal("#111111", SingleVector(result).Paths[0].Fill?.HexString);
    }

    [Fact]
    public void DeclarationsParse()
    {
        var d = SvgStyleSheet.Declarations(" Fill : RED ; stroke:#000 !important;;bad; :x; font-family: 'A', B");
        Assert.Equal(new Dictionary<string, string> { ["fill"] = "RED", ["stroke"] = "#000", ["font-family"] = "'A', B" }, d);
    }

    [Fact]
    public void StrokesInheritAndScale()
    {
        var result = Import("""
            <svg xmlns="http://www.w3.org/2000/svg" width="100" height="100" fill-rule="evenodd" stroke-linejoin="bevel">
              <g transform="scale(2)" stroke="#0f0" stroke-opacity="50%" font-size="4">
                <path d="M0 0h10v10H0z" stroke-width="1.5em" stroke-dasharray="none"/>
                <path d="M0 0h1" stroke-width="2" stroke-dasharray="1 2" stroke-linecap="round"/>
                <path d="M0 0h1" stroke-width="1" stroke-dasharray="5,1"/>
                <path d="M0 0h1" stroke-dasharray="0 0" stroke-width="0"/>
              </g>
            </svg>
            """);
        var paths = SingleVector(result).Paths;
        Assert.Equal(4, paths.Count);
        Assert.Equal(FillRule.EvenOdd, paths[0].FillRule);
        Assert.Equal(new Stroke(RGBAColor.FromHex("00ff00")!.Value.WithAlpha(0.5), 12, StrokeDash.Solid, StrokeJoin.Bevel), paths[0].Stroke);
        Assert.Equal(StrokeDash.Dotted, paths[1].Stroke!.Dash);
        Assert.Equal(StrokeCap.Round, paths[1].Stroke!.Cap);
        Assert.Equal(StrokeDash.Dashed, paths[2].Stroke!.Dash);
        Assert.Null(paths[3].Stroke); // zero width: no stroke, but the fill stays
        Assert.Equal(RGBAColor.Black, paths[3].Fill);
    }

    [Fact]
    public void OpacityMultipliesAndClamps()
    {
        var result = Import("""
            <svg xmlns="http://www.w3.org/2000/svg" width="100" height="100" opacity="0.5">
              <g opacity="2"><rect width="10" height="10" opacity="-1"/>
              <rect x="20" width="10" height="10" opacity="50%" fill-opacity="1.5" stroke="red" stroke-opacity="0.25"/></g>
            </svg>
            """);
        var paths = SingleVector(result).Paths;
        Assert.Equal(0, paths[0].Opacity);
        Assert.Equal(0.25, paths[1].Opacity);
        Assert.Equal(1, paths[1].Fill!.Value.Alpha);
        Assert.Equal(0.25, paths[1].Stroke!.Color.Alpha);
    }

    [Fact]
    public void VisibilityAndDisplay()
    {
        var result = Import("""
            <svg xmlns="http://www.w3.org/2000/svg">
              <path d="M0 90 L100 90" stroke="#0f0" visibility="hidden"/>
              <g visibility="hidden"><path d="M0 95 L100 95" stroke="#0f0" visibility="visible"/></g>
              <g style="display:none"><rect width="5" height="5"/></g>
              <rect width="5" height="5" display=" none "/>
            </svg>
            """);
        var path = Assert.Single(SingleVector(result).Paths);
        Assert.Equal("M0,95L100,95", path.Data.SvgString());
    }

    [Fact]
    public void CurrentColorAndGradients()
    {
        var result = Import("""
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" color="red">
              <defs>
                <linearGradient id="grad"><stop offset="0" stop-color="#ff0000"/><stop offset="1" style="stop-color:#0000ff;stop-opacity:0.5"/></linearGradient>
                <radialGradient id="grad2" xlink:href="#grad"/>
              </defs>
              <g fill="currentColor"><rect width="10" height="10"/><g color="blue"><rect x="20" width="10" height="10" stroke="currentColor"/></g></g>
              <rect y="20" width="20" height="20" fill="url(#grad)"/>
              <rect y="40" width="20" height="20" fill="url(#grad2)" fill-opacity="0.5"/>
              <rect y="60" width="20" height="20" fill="url('#missing') #ff8800"/>
              <rect y="80" width="20" height="20" fill="url(#missing)" stroke="black"/>
            </svg>
            """);
        var paths = SingleVector(result).Paths;
        Assert.Equal(RGBAColor.FromHex("ff0000"), paths[0].Fill);
        Assert.Equal(RGBAColor.FromHex("0000ff"), paths[1].Fill);
        Assert.Equal(RGBAColor.FromHex("0000ff"), paths[1].Stroke!.Color);
        Assert.Equal(new RGBAColor(0.5, 0, 0.5, 0.75), paths[2].Fill);
        Assert.Equal(new RGBAColor(0.5, 0, 0.5, 0.375), paths[3].Fill);
        Assert.Equal(RGBAColor.FromHex("ff8800"), paths[4].Fill);
        Assert.Null(paths[5].Fill);
    }

    // MARK: - References

    [Fact]
    public void SymbolsAndUseInheritFromTheUse()
    {
        var result = Import("""
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="300" height="300">
              <defs>
                <symbol id="sym" viewBox="0 0 10 10"><rect width="10" height="10"/></symbol>
                <path id="p" d="M0 0 L10 0 L10 10 Z"/>
              </defs>
              <use xlink:href="#sym" x="10" y="10" fill="green"/>
              <use href="#p" transform="scale(2)" x="50" fill="blue"/>
              <use href="#nothing"/>
              <use href="other.svg#p"/>
              <a href="https://example.com"><rect x="200" width="10" height="10"/></a>
              <switch><rect x="220" width="10" height="10"/><rect x="240" width="10" height="10"/></switch>
            </svg>
            """);
        var paths = SingleVector(result).Paths;
        Assert.Equal(["M10,10L20,10L20,20L10,20Z", "M100,0L120,0L120,20Z", "M200,0L210,0L210,10L200,10Z",
                      "M220,0L230,0L230,10L220,10Z", "M240,0L250,0L250,10L240,10Z"], paths.Select(p => p.Data.SvgString()));
        Assert.Equal("#008000", paths[0].Fill?.HexString);
        Assert.Equal("#0000ff", paths[1].Fill?.HexString);
    }

    /// A <c>use</c> that (indirectly) contains itself is followed 16 levels deep, then stops — as on the Mac.
    [Fact]
    public void UseCyclesStopAtTheDepthLimit()
    {
        var result = Import("""
            <svg xmlns="http://www.w3.org/2000/svg">
              <defs><g id="loop"><rect width="1" height="1"/><use href="#loop" x="2"/></g></defs>
              <use href="#loop"/>
              <g id="self"><use href="#self"/></g>
              <rect id="r" x="100" width="1" height="1"/><use href="#r" x="1"/>
            </svg>
            """);
        var paths = SingleVector(result).Paths;
        Assert.Equal(SvgImporter.Context.MaxUseDepth + 2, paths.Count);
        Assert.Equal("M30,0L31,0L31,1L30,1Z", paths[SvgImporter.Context.MaxUseDepth - 1].Data.SvgString());
    }

    [Fact]
    public void GradientReferenceCyclesEndWithTheFallback()
    {
        var result = Import("""
            <svg xmlns="http://www.w3.org/2000/svg">
              <linearGradient id="a" href="#b"/><linearGradient id="b" href="#a"/>
              <rect width="1" height="1" fill="url(#a) red"/>
            </svg>
            """);
        Assert.Equal("#ff0000", SingleVector(result).Paths[0].Fill?.HexString);
    }

    // MARK: - XML handling and security

    [Fact]
    public void NamespacePrefixesAreToleratedAndDropped()
    {
        var prefixed = Import("""<svg:svg xmlns:svg="http://www.w3.org/2000/svg" width="10" height="10"><svg:rect width="5" height="5" fill="#123456"/></svg:svg>""");
        Assert.Equal("#123456", SingleVector(prefixed).Paths[0].Fill?.HexString);
        // xlink: is never declared here; the Mac's parser accepts it, and so do we.
        var undeclared = Import("""<svg><defs><rect id="r" width="5" height="5"/></defs><use xlink:href="#r" x="3"/></svg>""");
        Assert.Equal(new RectD(3, 0, 5, 5), undeclared.Elements[0].Frame);
    }

    [Fact]
    public void InternalEntitiesExpand()
    {
        // Older Illustrator files declare their namespaces and styles as entities.
        var result = Import("""
            <?xml version="1.0"?>
            <!DOCTYPE svg PUBLIC "-//W3C//DTD SVG 1.1//EN" "http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd" [
              <!ENTITY ns_svg "http://www.w3.org/2000/svg"> <!ENTITY st "fill:#ff0000">
            ]>
            <svg xmlns="&ns_svg;" width="20" height="20"><rect width="10" height="10" style="&st;"/></svg>
            """);
        Assert.Equal("#ff0000", SingleVector(result).Paths[0].Fill?.HexString);
    }

    [Fact]
    public void ExternalEntitiesAreNeverLoaded()
    {
        var dir = TempDirectory();
        try
        {
            var css = Path.Combine(dir, "secret.css");
            File.WriteAllText(css, "rect { fill: #ff0000 }");
            var dtd = Path.Combine(dir, "evil.dtd");
            File.WriteAllText(dtd, """<!ENTITY red "#ff0000">""");
            var cssUri = new Uri(css).AbsoluteUri;
            var dtdUri = new Uri(dtd).AbsoluteUri;

            var external = Import($"""
                <?xml version="1.0"?>
                <!DOCTYPE svg [<!ENTITY x SYSTEM "{cssUri}">]>
                <svg xmlns="http://www.w3.org/2000/svg"><style>&x;</style><rect width="10" height="10"/></svg>
                """);
            Assert.Equal("#000000", SingleVector(external).Paths[0].Fill?.HexString);

            var parameter = $"""
                <?xml version="1.0"?>
                <!DOCTYPE svg [<!ENTITY % ext SYSTEM "{dtdUri}"> %ext;]>
                <svg xmlns="http://www.w3.org/2000/svg"><rect width="10" height="10" fill="&red;"/></svg>
                """;
            var e = Assert.Throws<SvgImportException>(() => Import(parameter));
            Assert.Equal(SvgImportErrorKind.MalformedXml, e.Kind);

            var externalSubset = $"""
                <?xml version="1.0"?>
                <!DOCTYPE svg SYSTEM "{dtdUri}">
                <svg xmlns="http://www.w3.org/2000/svg"><rect width="10" height="10" fill="&red;"/></svg>
                """;
            Assert.Equal(SvgImportErrorKind.MalformedXml, Assert.Throws<SvgImportException>(() => Import(externalSubset)).Kind);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void EntityBombsAreRejectedQuickly()
    {
        var levels = string.Concat(Enumerable.Range(1, 8).Select(i =>
            $"<!ENTITY e{i} \"{string.Concat(Enumerable.Repeat($"&e{i - 1};", 10))}\">"));
        var svg = $"""<?xml version="1.0"?><!DOCTYPE svg [<!ENTITY e0 "aaaaaaaaaa">{levels}]><svg xmlns="http://www.w3.org/2000/svg"><rect width="1" height="1" class="&e8;"/></svg>""";
        var watch = Stopwatch.StartNew();
        var e = Assert.Throws<SvgImportException>(() => Import(svg));
        Assert.Equal(SvgImportErrorKind.MalformedXml, e.Kind);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void DeepNestingNeitherCrashesNorLosesContent()
    {
        static string Nested(int depth) =>
            """<svg xmlns="http://www.w3.org/2000/svg">""" + string.Concat(Enumerable.Repeat("<g>", depth))
            + """<rect width="10" height="10"/>""" + string.Concat(Enumerable.Repeat("</g>", depth)) + "</svg>";
        Assert.Single(Import(Nested(2000)).Elements);
        // Far deeper than any real file.
        Assert.Equal(new RectD(0, 0, 10, 10), Import(Nested(100_000)).Elements.Single().Frame);
    }

    [Fact]
    public void OddButValidFilesImport()
    {
        // BOM, comments, processing instructions, CDATA, foreign elements, unknown attributes, path errors.
        var svg = "\uFEFF" + """
            <?xml version="1.0" encoding="UTF-8" standalone="no"?>
            <!-- comment --><?pi data?>
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:inkscape="x" inkscape:version="1" width="10" height="10" viewBox="0 0 0 10">
              <metadata><rdf:RDF xmlns:rdf="y"/></metadata>
              <foreignObject><div xmlns="http://www.w3.org/1999/xhtml">hi</div></foreignObject>
              <path d="M0 0 L10 10 Q" stroke="black"/>
              <rect width="5" height="5" rx="-3" transform="rotate(nope)" fill="#xyz"/>
              <polyline points="1 2 3"/>
              <circle r="-2"/>
            </svg>
            """;
        var result = SvgImporter.ImportSvg(Encoding.UTF8.GetBytes(svg));
        Assert.Equal(new SizeD(10, 10), result.Size);
        Assert.Equal("M0,0L5,0L5,5L0,5Z", SingleVector(result).Paths.Single().Data.SvgString());
        // UTF-16 documents are read too.
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("""<svg xmlns="http://www.w3.org/2000/svg"><rect width="2" height="2"/></svg>""")).ToArray();
        Assert.Single(SvgImporter.ImportSvg(utf16).Elements);
    }

    // MARK: - Files and images

    [Fact]
    public void LinkedImportRecordsTheFileAndItsModificationTime()
    {
        var dir = TempDirectory();
        try
        {
            var path = Path.Combine(dir, "my-logo_v2.svg");
            File.WriteAllText(path, """<svg xmlns="http://www.w3.org/2000/svg" width="10mm" height="10mm"><rect width="5" height="5"/></svg>""");
            var modified = new DateTime(2025, 8, 12, 10, 30, 15, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(path, modified);

            var linked = SvgImporter.ImportSvg(path, linked: true);
            var vector = SingleVector(linked);
            Assert.Equal(Path.GetFullPath(path), vector.Source!.Path);
            Assert.Equal(new DateTimeOffset(modified), vector.Source.Modified);
            Assert.Equal("My Logo V2", linked.Elements[0].Name);

            Assert.Null(SingleVector(SvgImporter.ImportSvg(path)).Source);
            Assert.Throws<FileNotFoundException>(() => SvgImporter.ImportSvg(Path.Combine(dir, "missing.svg")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void EachVectorGetsItsOwnLinkedSource()
    {
        var source = new LinkedSource("/logos/a.svg", null);
        var result = SvgImporter.ImportSvg(Utf8("""
            <svg xmlns="http://www.w3.org/2000/svg"><rect width="5" height="5"/><text> </text><image/><rect x="10" width="5" height="5"/></svg>
            """), source: source);
        Assert.Single(result.Elements); // the empty text and the image without a source don't split the artwork
        Assert.NotSame(source, SingleVector(result).Source);
        Assert.Equal(source, SingleVector(result).Source);
    }

    [Fact]
    public void DataUrlsDecode()
    {
        Assert.Equal([1, 2, 3], SvgImporter.DecodeDataUrl("data:image/png;base64,AQID"));
        Assert.Equal([1, 2, 3], SvgImporter.DecodeDataUrl("data:image/png;base64, AQ\n ID "));
        Assert.Null(SvgImporter.DecodeDataUrl("data:image/png;base64,AQI"));
        Assert.Null(SvgImporter.DecodeDataUrl("data:image/png;base64,A*ID"));
        Assert.Equal(Utf8("<svg a=\"é\"/>"), SvgImporter.DecodeDataUrl("data:image/svg+xml,%3Csvg%20a=%22%C3%A9%22/%3E"));
        Assert.Equal(Utf8("é"), SvgImporter.DecodeDataUrl("data:text/plain,é"));
        Assert.Null(SvgImporter.DecodeDataUrl("data:text/plain,%zz"));
        Assert.Null(SvgImporter.DecodeDataUrl("data:text/plain,%C3"));
        Assert.Null(SvgImporter.DecodeDataUrl("data:image/png;base64"));
    }

    [Fact]
    public void LocalImagesResolveAgainstTheSvgFolder()
    {
        var dir = TempDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "images"));
            var image = Path.Combine(dir, "images", "dot.png");
            File.WriteAllBytes(image, [7, 8, 9]);

            Assert.Equal([7, 8, 9], SvgImporter.ReadLocalImage("images/dot.png", dir));
            Assert.Equal([7, 8, 9], SvgImporter.ReadLocalImage("./images/../images/dot.png", dir));
            Assert.Equal([7, 8, 9], SvgImporter.ReadLocalImage(image, Path.GetTempPath()));
            Assert.Equal([7, 8, 9], SvgImporter.ReadLocalImage(new Uri(image).AbsoluteUri, Path.GetTempPath()));
            if (OperatingSystem.IsWindows())
            {
                Assert.Equal([7, 8, 9], SvgImporter.ReadLocalImage(@"images\dot.png", dir));
            }
            Assert.Null(SvgImporter.ReadLocalImage("images/missing.png", dir));
            Assert.Null(SvgImporter.ReadLocalImage("images", dir));
            // Never the network.
            Assert.Null(SvgImporter.ReadLocalImage("https://example.com/dot.png", dir));
            Assert.Null(SvgImporter.ReadLocalImage("//server/share/dot.png", dir));
            Assert.Null(SvgImporter.ReadLocalImage(@"\\server\share\dot.png", dir));
            Assert.Null(SvgImporter.ReadLocalImage("file://server/share/dot.png", dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ImagesThatCantBeReadAreSkipped()
    {
        var result = Import("""
            <svg xmlns="http://www.w3.org/2000/svg">
              <image href="dot.png" width="10" height="10"/>
              <image href="data:image/png;base64,%%%" width="10" height="10"/>
              <rect width="5" height="5"/>
            </svg>
            """);
        Assert.Equal(ElementKind.Vector, Assert.Single(result.Elements).Kind);
    }

    /// Needs the rendering port (ImageImport).
    [Fact]
    public void EmbeddedAndLinkedImagesBecomeImageElements()
    {
        var dir = TempDirectory();
        try
        {
            var png = TinyPng();
            Directory.CreateDirectory(Path.Combine(dir, "img"));
            File.WriteAllBytes(Path.Combine(dir, "img", "tiny.png"), png);
            var svgPath = Path.Combine(dir, "art.svg");
            File.WriteAllText(svgPath, $"""
                <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="200" height="200">
                  <rect width="5" height="5"/>
                  <g transform="translate(100 50) rotate(90)" opacity="0.5">
                    <image x="0" y="0" width="40" height="20" xlink:href="data:image/png;base64,{Convert.ToBase64String(png)}"/>
                  </g>
                  <image x="10" y="100" href="img/tiny.png" transform="scale(2)"/>
                  <image x="10" y="150" width="20" href="img/tiny.png"/>
                </svg>
                """);
            var result = SvgImporter.ImportSvg(svgPath);
            Assert.Equal([ElementKind.Vector, ElementKind.Image, ElementKind.Image, ElementKind.Image], result.Elements.Select(e => e.Kind));
            Assert.Equal(3, result.Assets.Count);

            var rotated = result.Elements[1];
            Assert.Equal(90, rotated.Rotation, 9);
            Assert.Equal(0.5, rotated.Opacity);
            Assert.Equal(90, rotated.Frame.MidX, 9);
            Assert.Equal(70, rotated.Frame.MidY, 9);
            Assert.Equal(40, rotated.Frame.Width, 9);
            Assert.Equal(20, rotated.Frame.Height, 9);
            var content = Assert.IsType<ImageContent>(rotated.Content);
            Assert.Equal(new SizeD(4, 2), content.PixelSize);
            Assert.True(result.Assets.ContainsKey(content.AssetId));

            // Missing width and height come from the pixel size (and keep its aspect ratio).
            Assert.Equal(new RectD(20, 200, 8, 4), result.Elements[2].Frame);
            Assert.Equal(new RectD(10, 150, 20, 10), result.Elements[3].Frame);

            // Without a base folder, relative files aren't read.
            var noBase = SvgImporter.ImportSvg(File.ReadAllBytes(svgPath));
            Assert.Equal(2, noBase.Elements.Count);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // MARK: - Text (needs the rendering port: FontResolver, TextLayout)

    [Fact]
    public void TextSpansBecomeLines()
    {
        var result = Import("""
            <svg xmlns="http://www.w3.org/2000/svg" width="400" height="300">
              <text x="10" y="40" font-size="20" letter-spacing="2" fill="blue" fill-opacity="0.5" opacity="0.5">
                <tspan x="10" y="40">First   line</tspan>
                <tspan x="10" y="70">Second &amp; <tspan font-weight="bold">bold</tspan></tspan>
                <tspan x="10" dy="30"> Third</tspan>
              </text>
              <text transform="translate(100 200) rotate(-30) scale(2)" font-family="'No Such Font', serif" font-style="italic"
                    text-anchor="end">Rotated<a>dropped</a></text>
              <text x="5" y="5"> </text>
            </svg>
            """);
        Assert.Equal(2, result.Elements.Count);
        var lines = Assert.IsType<TextContent>(result.Elements[0].Content);
        Assert.Equal("First   line\nSecond & bold\nThird", lines.Text);
        Assert.Equal(20, lines.FontSize);
        Assert.Equal(2, lines.LetterSpacing);
        Assert.Equal(TextAlignment.Left, lines.Alignment);
        Assert.Equal(RGBAColor.FromHex("0000ff")!.Value.WithAlpha(0.25), lines.Color);
        Assert.Equal(1, result.Elements[0].Opacity);
        Assert.InRange(lines.LineHeight, 0.5, 4);

        var rotated = result.Elements[1];
        var text = Assert.IsType<TextContent>(rotated.Content);
        Assert.Equal("Rotated", text.Text);
        Assert.Equal(32, text.FontSize);
        Assert.Equal(TextAlignment.Right, text.Alignment);
        Assert.Equal(-30, rotated.Rotation, 9);
    }
}

using System.Globalization;
using System.Text.RegularExpressions;
using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Core.Tests;

/// Checks the SVG port against output written by the Mac version's own code (Fixtures/mac).
public partial class SvgFixtureTests
{
    static Guid Id(int n) => Guid.Parse($"00000000-0000-4000-8000-{n:D12}");

    static Design MacDesign() => Design.Decode(Fixtures.Bytes("mac/everything.wheelhouse"));

    static string MacSvg(string name) => File.ReadAllText(Fixtures.PathOf($"mac/{name}"));

    static List<string> Lines(string svg) => [.. svg.Split('\n')];

    // MARK: - Import

    /// The vector element in everything.wheelhouse is the Mac's import of test-logo.svg.
    [Fact]
    public void ImportingTestLogoMatchesTheMac()
    {
        var path = Fixtures.PathOf("mac/test-logo.svg");
        var result = SvgImporter.ImportSvg(path, linked: true);
        Assert.Equal(new SizeD(100, 60), result.Size);
        var element = Assert.Single(result.Elements);
        var ours = Assert.IsType<VectorContent>(element.Content);
        var theirs = MacDesign().Elements.Select(e => e.Content).OfType<VectorContent>().Single();

        AssertClose(new RectD(0, 0, 97, 60.00000000000001), element.Frame);
        AssertClose(theirs.ViewBox, ours.ViewBox);
        Assert.Equal(theirs.Paths.Count, ours.Paths.Count);
        for (int i = 0; i < ours.Paths.Count; i++)
        {
            VectorPath a = theirs.Paths[i], b = ours.Paths[i];
            Assert.Equal(a.Fill, b.Fill);
            Assert.Equal(a.FillRule, b.FillRule);
            Assert.Equal(a.Stroke, b.Stroke);
            Assert.Equal(a.Opacity, b.Opacity);
            Assert.Equal(a.Data.Commands.Length, b.Data.Commands.Length);
            for (int j = 0; j < a.Data.Commands.Length; j++)
            {
                PathCommand ca = a.Data.Commands[j], cb = b.Data.Commands[j];
                Assert.Equal(ca.Kind, cb.Kind);
                foreach (var (pa, pb) in new[] { (ca.P1, cb.P1), (ca.P2, cb.P2), (ca.P3, cb.P3) })
                {
                    Assert.True(Math.Abs(pa.X - pb.X) < 1e-9 && Math.Abs(pa.Y - pb.Y) < 1e-9, $"path {i} command {j}: {pa} vs {pb}");
                }
            }
        }
        Assert.Equal(Path.GetFullPath(path), ours.Source?.Path);
        // Linked-file times are kept to the millisecond (see LinkedSource.Modified).
        var written = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
        Assert.True(ours.Source?.Modified is { } m && Math.Abs((m - written).TotalMilliseconds) <= 0.5, $"{ours.Source?.Modified} vs {written}");
        Assert.Equal("Test Logo", element.Name);
    }

    static void AssertClose(RectD expected, RectD actual)
    {
        Assert.True(Math.Abs(expected.X - actual.X) < 1e-9 && Math.Abs(expected.Y - actual.Y) < 1e-9
                    && Math.Abs(expected.Width - actual.Width) < 1e-9 && Math.Abs(expected.Height - actual.Height) < 1e-9,
                    $"expected {expected}, got {actual}");
    }

    // MARK: - Export, whole document

    /// Exports everything.wheelhouse and compares with the Mac's SVG line by line. Everything must be
    /// identical except what depends on fonts and image codecs: glyph-outline path data (outlined text),
    /// tspan positions (text as text), and the PNG bytes of the cut-out image, whose pixels are compared
    /// instead. Needs the rendering port (ShapeGeometry, TextLayout, FontResolver, ImageStore, ImageImport).
    [Theory]
    [InlineData("everything-outlined.svg", true)]
    [InlineData("everything-text.svg", false)]
    public void ExportMatchesTheMac(string fixture, bool outlined)
    {
        var design = MacDesign();
        var ours = SvgExporter.Export(design, new SvgExportOptions { TextAsOutlines = outlined });
        var differences = CompareWithMac(Lines(ours), Lines(MacSvg(fixture)), design);
        Assert.True(differences.Count == 0, string.Join("\n", differences.Take(10)));
    }

    /// Element content allowed to differ, by element kind; see <see cref="ExportMatchesTheMac"/>.
    static List<string> CompareWithMac(List<string> ours, List<string> theirs, Design design)
    {
        var differences = new List<string>();
        if (ours.Count != theirs.Count) differences.Add($"line count {ours.Count} vs Mac {theirs.Count}");
        var visible = design.Elements.Where(e => !e.IsHidden).ToList();
        int elementIndex = -1;
        for (int i = 0; i < Math.Min(ours.Count, theirs.Count); i++)
        {
            string a = ours[i], b = theirs[i];
            if (b.StartsWith("  <g id=\"wh-", StringComparison.Ordinal)) elementIndex++;
            if (a == b) continue;
            var element = elementIndex >= 0 && elementIndex < visible.Count ? visible[elementIndex] : null;
            if (element?.Content is TextContent && PathLine().Match(a) is { Success: true } pa && PathLine().Match(b) is { Success: true } pb
                && pa.Groups["indent"].Value == pb.Groups["indent"].Value && pa.Groups["rest"].Value == pb.Groups["rest"].Value)
            {
                continue; // glyph outlines
            }
            if (element?.Content is TextContent && TspanLine().Match(a) is { Success: true } ta && TspanLine().Match(b) is { Success: true } tb
                && ta.Groups["indent"].Value == tb.Groups["indent"].Value && ta.Groups["text"].Value == tb.Groups["text"].Value
                && IsNumber(ta.Groups["x"].Value) && IsNumber(ta.Groups["y"].Value))
            {
                continue; // font-metric-dependent positions
            }
            if (element?.Content is ImageContent { MaskAssetId: not null } && PngLine().Match(a) is { Success: true } ia
                && PngLine().Match(b) is { Success: true } ib
                && ia.Groups["before"].Value == ib.Groups["before"].Value && ia.Groups["after"].Value == ib.Groups["after"].Value)
            {
                if (SamePixels(ia.Groups["png"].Value, ib.Groups["png"].Value) is { } pixelDifference)
                {
                    differences.Add($"line {i + 1}: cut-out image pixels differ ({pixelDifference})");
                }
                continue;
            }
            differences.Add($"line {i + 1}:\n  ours: {Shorten(a)}\n  Mac:  {Shorten(b)}");
        }
        return differences;
    }

    static bool IsNumber(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v);

    static string Shorten(string s) => s.Length > 300 ? s[..300] + "…" : s;

    /// Null when both PNGs decode to the same image: identical alpha (the mask) within rounding, and colour
    /// within what different JPEG decoders produce for the source photo.
    static string? SamePixels(string base64A, string base64B)
    {
        using var a = Decode(base64A);
        using var b = Decode(base64B);
        if (a is null || b is null) return "undecodable PNG";
        if (a.Width != b.Width || a.Height != b.Height) return $"size {a.Width}x{a.Height} vs {b.Width}x{b.Height}";
        int maxAlpha = 0, maxColour = 0;
        for (int y = 0; y < a.Height; y++)
        {
            for (int x = 0; x < a.Width; x++)
            {
                SKColor pa = a.GetPixel(x, y), pb = b.GetPixel(x, y);
                maxAlpha = Math.Max(maxAlpha, Math.Abs(pa.Alpha - pb.Alpha));
                // Compare premultiplied colour so invisible pixels don't count.
                foreach (var (ca, cb) in new[] { (pa.Red, pb.Red), (pa.Green, pb.Green), (pa.Blue, pb.Blue) })
                {
                    maxColour = Math.Max(maxColour, Math.Abs(ca * pa.Alpha / 255 - cb * pb.Alpha / 255));
                }
            }
        }
        return maxAlpha <= 2 && maxColour <= 12 ? null : $"max alpha difference {maxAlpha}, max colour difference {maxColour}";
    }

    static SKBitmap? Decode(string base64) => SKBitmap.Decode(Convert.FromBase64String(base64));

    [GeneratedRegex("""^(?<indent>\s*)<path d="[^"]*"(?<rest>.*)$""")]
    private static partial Regex PathLine();

    [GeneratedRegex("""^(?<indent>\s*)<tspan x="(?<x>[^"]*)" y="(?<y>[^"]*)">(?<text>.*)</tspan>$""")]
    private static partial Regex TspanLine();

    [GeneratedRegex("""^(?<before>.*xlink:href="data:image/png;base64,)(?<png>[^"]*)(?<after>".*)$""")]
    private static partial Regex PngLine();

    // MARK: - Export, parts that don't need the rendering port

    /// A document split into its header, <c>defs</c> entries, background and element groups (by data-name).
    sealed record SvgParts(List<string> Header, List<string> Defs, string? Background, List<List<string>> Elements);

    static SvgParts Split(string svg)
    {
        var lines = Lines(svg);
        var header = lines.Take(3).ToList();
        var defs = new List<string>();
        string? background = null;
        var elements = new List<List<string>>();
        List<string>? current = null;
        bool inDefs = false;
        foreach (var line in lines.Skip(3))
        {
            if (line == "  <defs>") { inDefs = true; continue; }
            if (line == "  </defs>") { inDefs = false; continue; }
            if (inDefs) { defs.Add(line); continue; }
            if (line.StartsWith("  <rect ", StringComparison.Ordinal) && current is null) { background = line; continue; }
            if (line.StartsWith("  <g id=\"wh-", StringComparison.Ordinal)) { current = [line]; continue; }
            if (current is null) continue;
            current.Add(line);
            if (line == "  </g>") { elements.Add(current); current = null; }
        }
        return new SvgParts(header, defs, background, elements);
    }

    /// Renumbers generated ids (wh-N, shadow-N, clip-N) in order of appearance, so fragments exported on
    /// their own can be compared with the same fragment inside the full document.
    static List<string> Renumber(IEnumerable<string> lines)
    {
        var map = new Dictionary<string, string>();
        return lines.Select(line => GeneratedId().Replace(line, m =>
        {
            if (!map.TryGetValue(m.Value, out var replacement))
            {
                replacement = $"{m.Groups["prefix"].Value}-#{map.Count + 1}";
                map[m.Value] = replacement;
            }
            return replacement;
        })).ToList();
    }

    [GeneratedRegex(@"\b(?<prefix>wh|shadow|clip)-\d+\b")]
    private static partial Regex GeneratedId();

    [Theory]
    [InlineData("everything-outlined.svg", true)]
    [InlineData("everything-text.svg", false)]
    public void VectorElementAndBackgroundMatchTheMac(string fixture, bool outlined)
    {
        var design = MacDesign();
        var ours = Split(SvgExporter.Export(design, new SvgExportOptions
        {
            TextAsOutlines = outlined,
            OnlyElements = new HashSet<Guid> { Id(20) },
        }));
        var theirs = Split(MacSvg(fixture));
        Assert.Equal(theirs.Header, ours.Header);
        Assert.Equal(theirs.Background, ours.Background);
        Assert.Empty(ours.Defs);
        var element = Assert.Single(ours.Elements);
        var macElement = theirs.Elements.Single(e => e[0].Contains("data-name=\"Test Logo\"", StringComparison.Ordinal));
        Assert.Equal(Renumber(macElement), Renumber(element));
    }

    /// The cropped, rounded, flipped and rotated photo, without its cut-out mask so no rendering is needed:
    /// identical to the Mac's output apart from the embedded data (the original JPEG instead of the masked PNG).
    [Fact]
    public void CroppedImageMatchesTheMac()
    {
        var design = MacDesign();
        var photo = design.FindElement(Id(10))!;
        var image = (ImageContent)photo.Content;
        image.MaskAssetId = null;
        var ours = Split(SvgExporter.Export(design, new SvgExportOptions { OnlyElements = new HashSet<Guid> { photo.Id } }));
        var theirs = Split(MacSvg("everything-outlined.svg"));

        Assert.Equal(Renumber(theirs.Defs.Where(d => d.Contains("clipPath", StringComparison.Ordinal))), Renumber(ours.Defs));
        var macElement = theirs.Elements.Single(e => e[0].Contains("data-name=\"Image\"", StringComparison.Ordinal));
        var element = Assert.Single(ours.Elements);
        var jpeg = $"data:image/jpeg;base64,{Convert.ToBase64String(design.Assets[image.AssetId])}";
        var expected = macElement.Select(l => DataUrl().Replace(l, jpeg)).ToList();
        Assert.Equal(Renumber(expected), Renumber(element));
    }

    [GeneratedRegex("data:image/png;base64,[^\"]*")]
    private static partial Regex DataUrl();

    [Fact]
    public void HiddenElementsAreNotExported()
    {
        var design = MacDesign();
        var hidden = design.FindElement(Id(14))!;
        Assert.True(hidden.IsHidden);
        var svg = SvgExporter.Export(design, new SvgExportOptions { OnlyElements = new HashSet<Guid> { hidden.Id } });
        Assert.Empty(Split(svg).Elements);
        Assert.DoesNotContain("<g id=", svg);
    }
}

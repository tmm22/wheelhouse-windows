using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Core.Tests;

/// Font resolution: exact faces by PostScript name, closest faces, Mac ↔ Windows substitutes and
/// CSS generic names. Uses fonts installed on both macOS and Windows.
public class RenderFontTests
{
    static TextContent Text(string family, string postScriptName) =>
        new("Aa") { FontFamily = family, PostScriptName = postScriptName, FontSize = 20 };

    [Theory]
    [InlineData("Arial", "ArialMT")]
    [InlineData("Arial", "Arial-BoldMT")]
    [InlineData("Arial", "Arial-BoldItalicMT")]
    [InlineData("Georgia", "Georgia-Italic")]
    [InlineData("Times New Roman", "TimesNewRomanPSMT")]
    [InlineData("Courier New", "CourierNewPS-BoldMT")]
    [InlineData("Verdana", "Verdana-Bold")]
    public void ResolvesExactFaces(string family, string postScriptName)
    {
        var typeface = FontResolver.Typeface(Text(family, postScriptName));
        Assert.Equal(postScriptName, typeface.PostScriptName);
        Assert.Same(typeface, FontResolver.TypefaceForPostScriptName(postScriptName));
        // Found by PostScript name even when the document names another family.
        Assert.Equal(postScriptName, FontResolver.Typeface(Text("Some Other Family", postScriptName)).PostScriptName);
        using var font = FontResolver.Font(Text(family, postScriptName), 33);
        Assert.Equal(33, font.Size);
        Assert.Same(typeface, font.Typeface);
    }

    [Fact]
    public void MissingFaceUsesTheClosestFaceOfTheFamily()
    {
        // A heavy weight that isn't installed resolves to the heaviest close face of the family: Arial
        // Bold on macOS; on Windows, where DirectWrite lists Arial Black inside the Arial family, Arial Black.
        var heavy = FontResolver.Typeface(Text("Arial", "Arial-HeavyCondensedBold"));
        Assert.Contains(heavy.PostScriptName, new[] { "Arial-BoldMT", "Arial-Black" });
        Assert.True(heavy.FontWeight >= 700, $"{heavy.PostScriptName} weight {heavy.FontWeight}");
        Assert.Equal("Georgia-Italic", FontResolver.Typeface(Text("Georgia", "Georgia-LightItalic")).PostScriptName);
        Assert.Equal("Georgia", FontResolver.Typeface(Text("Georgia", "")).PostScriptName);
    }

    [Fact]
    public void MacFamiliesMapToInstalledEquivalents()
    {
        // Helvetica Neue is the Mac default; elsewhere it becomes Arial (same weight and slant).
        var bold = FontResolver.Typeface(Text("Helvetica Neue", "HelveticaNeue-BoldItalic"));
        if (FontResolver.IsInstalled("Helvetica Neue"))
        {
            Assert.Equal("HelveticaNeue-BoldItalic", bold.PostScriptName);
        }
        else
        {
            Assert.Equal("Arial", bold.FamilyName);
            Assert.True(FontResolver.IsItalic(bold));
            Assert.Equal(700, FontResolver.CssWeight(bold));
        }
        Assert.NotNull(FontResolver.InstalledFamilyName("Menlo"));      // Menlo or Consolas or Courier New
        Assert.NotNull(FontResolver.InstalledFamilyName("New York"));   // New York or Georgia
        Assert.NotNull(FontResolver.InstalledFamilyName("SF Pro Text"));
        Assert.Equal("Georgia", FontResolver.InstalledFamilyName("georgia")); // installed spelling
        // Unknown families fall back to the default family, keeping the requested style.
        var unknown = FontResolver.Typeface(Text("No Such Font 123", "NoSuchFont-Bold"));
        Assert.Contains(unknown.FamilyName, new[] { "Helvetica Neue", "Arial", "Segoe UI", "Liberation Sans", "DejaVu Sans" });
        Assert.Equal(700, FontResolver.CssWeight(unknown));
    }

    [Fact]
    public void GenericAndListedFamilies()
    {
        foreach (var generic in new[] { "sans-serif", "serif", "monospace", "system-ui", "ui-monospace", "-apple-system" })
        {
            var family = FontResolver.FirstInstalledFamily([generic]);
            Assert.NotNull(family);
            Assert.True(FontResolver.IsInstalled(family!));
        }
        Assert.Equal("Georgia", FontResolver.FirstInstalledFamily(["No Such Font", "'Georgia'", "serif"]));
        Assert.Equal("Arial", FontResolver.FirstInstalledFamily(["\"Arial\"", "sans-serif"]));
        Assert.Null(FontResolver.FirstInstalledFamily(["No Such Font", "Another Missing One"]));
        Assert.Equal(FontResolver.FirstInstalledFamily(["sans-serif"]), FontResolver.InstalledFamilyName("sans-serif"));
    }

    [Theory]
    [InlineData("Avenir-HeavyOblique", 800, true)]
    [InlineData("HelveticaNeue-UltraLight", 200, false)]
    [InlineData("TimesNewRomanPS-BoldItalicMT", 700, true)]
    [InlineData("ArialMT", 400, false)]
    [InlineData("MinionPro-SemiboldIt", 600, true)]
    [InlineData("SFProText-Medium", 500, false)]
    [InlineData("Georgia", 400, false)]
    [InlineData("Montserrat-ExtraBoldItalic", 800, true)]
    [InlineData("Inter-Black", 900, false)]
    [InlineData("Roboto-Light", 300, false)]
    public void ReadsStyleFromPostScriptNames(string name, int weight, bool italic)
    {
        Assert.Equal((weight, italic), FontResolver.StyleFromPostScriptName(name));
    }

    [Fact]
    public void PostScriptNamesForStyles()
    {
        Assert.Equal("Arial-BoldMT", FontResolver.PostScriptName("Arial", 700, false));
        Assert.Equal("Arial-ItalicMT", FontResolver.PostScriptName("Arial", 400, true));
        Assert.Equal("ArialMT", FontResolver.PostScriptName("arial", 300, false));
        Assert.Equal("Georgia-BoldItalic", FontResolver.PostScriptName("Georgia", 800, true));
        Assert.Null(FontResolver.PostScriptName("No Such Font", 400, false));
        Assert.Equal("Georgia-Bold", FontResolver.Typeface("Georgia", 700, false)!.PostScriptName);
    }

    [Fact]
    public void TraitsForExport()
    {
        var bold = FontResolver.TypefaceForPostScriptName("Arial-BoldMT")!;
        var italic = FontResolver.TypefaceForPostScriptName("Georgia-Italic")!;
        Assert.Equal(700, FontResolver.CssWeight(bold));
        Assert.Equal(400, FontResolver.CssWeight(italic));
        Assert.True(FontResolver.IsItalic(italic));
        Assert.False(FontResolver.IsItalic(bold));
    }

    [Fact]
    public void ListsInstalledFamiliesAndFaces()
    {
        var families = FontResolver.InstalledFamilies;
        Assert.Contains("Arial", families);
        Assert.Equal(families.Order(StringComparer.OrdinalIgnoreCase), families);
        Assert.DoesNotContain(families, f => f.StartsWith('.'));
        var arial = FontResolver.Family("Arial")!;
        Assert.Equal("Arial", arial.Name);
        Assert.Contains(arial.Faces, f => f is { PostScriptName: "Arial-BoldMT", Weight: 700, IsItalic: false });
        Assert.Contains(arial.Faces, f => f is { PostScriptName: "Arial-ItalicMT", IsItalic: true });
        Assert.All(arial.Faces, f => Assert.False(string.IsNullOrEmpty(f.StyleName)));
        Assert.Equal(arial.Faces.OrderBy(f => f.Weight).ThenBy(f => f.IsItalic).Select(f => f.PostScriptName),
                     arial.Faces.Select(f => f.PostScriptName));
        Assert.Null(FontResolver.Family("No Such Font"));
    }

    [Fact]
    public void ResolvesFromManyThreads()
    {
        string[] names = ["ArialMT", "Arial-BoldMT", "Georgia-Italic", "TimesNewRomanPSMT", "Verdana", "CourierNewPSMT"];
        var results = new string?[120];
        Parallel.For(0, results.Length, i =>
        {
            var ps = names[i % names.Length];
            results[i] = FontResolver.Typeface(new TextContent("x") { FontFamily = "", PostScriptName = ps }).PostScriptName;
        });
        for (int i = 0; i < results.Length; i++) Assert.Equal(names[i % names.Length], results[i]);
    }

    [Fact]
    public void MetricsComeFromTheFontTables()
    {
        // Core Text's values for Arial Bold 56 pt (hhea ascender/descender/lineGap, post underline).
        var content = Text("Arial", "Arial-BoldMT");
        content.FontSize = 56;
        Assert.Equal(64.39453125, FontResolver.NaturalLineHeight(content), 1e-9);
        var face = FaceData.For(FontResolver.Typeface(content));
        Assert.Equal(1854.0 / 2048, face.Ascent, 1e-12);
        Assert.Equal(434.0 / 2048, face.Descent, 1e-12);
        Assert.Equal(67.0 / 2048, face.Leading, 1e-12);
        Assert.Equal(-217.0 / 2048, face.UnderlinePosition, 1e-12);
        Assert.Equal(215.0 / 2048, face.UnderlineThickness, 1e-12);
        Assert.Equal(1062.0 / 2048, face.XHeight, 1e-12);
        Assert.Equal((51.0, 12.0, 2.0), face.RoundedLineMetrics(56));
    }
}

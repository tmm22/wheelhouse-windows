using System.Globalization;
using Wheelhouse.Core;
using Wheelhouse.Editor.Panels;
using Xunit;

namespace Wheelhouse.Editor.Tests;

public class PanelNumberTests
{
    static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-GB");
    static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    [Fact]
    public void FormatsLikeTheMacWithoutTrailingZerosOrGrouping()
    {
        var px = NumberDisplay.Length(MeasurementUnit.Px);
        Assert.Equal("1080", px.Format(1080, English));
        Assert.Equal("1080", px.Format(1079.6, English));
        var mm = NumberDisplay.Length(MeasurementUnit.Mm, showSuffix: true);
        Assert.Equal("210", mm.Format(210, English));
        Assert.Equal("12.5", mm.Format(12.46, English));
        Assert.Equal("12,5", mm.Format(12.46, German));
        Assert.Equal("210 mm", mm.FormatWithSuffix(210, English));
        Assert.Equal("85%", NumberDisplay.Percent.FormatWithSuffix(0.849, English));
        Assert.Equal("1.15×", NumberDisplay.Multiplier.FormatWithSuffix(1.15, English));
        Assert.Equal("-12.5°", NumberDisplay.Degrees.FormatWithSuffix(-12.5, English));
        Assert.Equal("0", NumberDisplay.Degrees.Format(-0.01, English)); // no "-0"
    }

    [Fact]
    public void ReadsTypedAndDictatedNumbers()
    {
        var px = NumberDisplay.Length(MeasurementUnit.Px);
        Assert.Equal(120, px.Parse("120", English));
        Assert.Equal(120, px.Parse(" 120 px ", English));
        Assert.Equal(-40, px.Parse("−40", English)); // Unicode minus
        Assert.Equal(1080, px.Parse("1,080", English));
        Assert.Equal(1.5, px.Parse("1,5", English)); // a decimal comma on an English system
        Assert.Equal(1.5, px.Parse("1.5", German)); // a decimal point on a German system
        Assert.Equal(1080, px.Parse("1.080", German));
        Assert.Equal(12.5, px.Parse("12,5", German));
        Assert.Null(px.Parse("", English));
        Assert.Null(px.Parse("abc", English));
        Assert.Null(px.Parse("12 apples", English));
    }

    [Fact]
    public void ConvertsLengthsTypedInAnotherUnit()
    {
        var px = NumberDisplay.Length(MeasurementUnit.Px);
        Assert.Equal(96, px.Parse("1 in", English)!.Value, 6);
        Assert.Equal(96 / 25.4 * 10, px.Parse("10mm", English)!.Value, 6);
        var mm = NumberDisplay.Length(MeasurementUnit.Mm);
        Assert.Equal(25.4, mm.Parse("1 inch", English)!.Value, 6);
        Assert.Equal(20, mm.Parse("2 cm", English)!.Value, 6);
        Assert.Equal(20, mm.Parse("20 mm", English)!.Value, 6);
        // Fields without a unit don't take lengths.
        Assert.Null(NumberDisplay.Degrees.Parse("10 mm", English));
    }

    [Fact]
    public void PercentagesAndSuffixesAreOptional()
    {
        Assert.Equal(0.5, NumberDisplay.Percent.Parse("50", English));
        Assert.Equal(0.5, NumberDisplay.Percent.Parse("50 %", English));
        Assert.Equal(0.5, NumberDisplay.Percent.Parse("50 percent", English));
        Assert.Equal(45, NumberDisplay.Degrees.Parse("45°", English));
        Assert.Equal(45, NumberDisplay.Degrees.Parse("45 degrees", English));
        Assert.Equal(1.5, NumberDisplay.Multiplier.Parse("1.5x", English));
        Assert.Equal(24, new NumberDisplay(1, "pt").Parse("24pt", English));
    }

    [Fact]
    public void StepsAreTenTimesLargerWithShift()
    {
        Assert.Equal(11, NumberDisplay.Stepped(10, 1, +1, large: false));
        Assert.Equal(0, NumberDisplay.Stepped(10, 1, -1, large: true));
        Assert.Equal(-140, NumberDisplay.Stepped(10, 15, -1, large: true));
    }
}

public class PanelColorTests
{
    [Fact]
    public void HsvRoundTripsEveryEightBitColour()
    {
        var random = new Random(7);
        for (int i = 0; i < 500; i++)
        {
            var color = new RGBAColor(random.Next(256) / 255.0, random.Next(256) / 255.0, random.Next(256) / 255.0);
            var back = HsvColor.FromRgb(color).ToRgb();
            Assert.Equal(color.SwatchKey, back.SwatchKey);
        }
        var blue = HsvColor.FromRgb(RGBAColor.BrandBlue);
        Assert.Equal(212, blue.Hue, 0);
        Assert.Equal(0.79, blue.Value, 2);
    }

    [Fact]
    public void GreysKeepThePickersHue()
    {
        var grey = HsvColor.FromRgb(RGBAColor.FromWhite(0.5), hueForGrey: 120);
        Assert.Equal(120, grey.Hue);
        Assert.Equal(0, grey.Saturation);
        Assert.Equal(new HsvColor(0, 1, 1, 0.5).ToRgb(), new RGBAColor(1, 0, 0, 0.5));
        Assert.Equal(new RGBAColor(0, 0, 1), new HsvColor(240, 1, 1).ToRgb());
        Assert.Equal(new RGBAColor(1, 0, 0), new HsvColor(360, 1, 1).ToRgb());
    }

    [Fact]
    public void HexCodesReadAndWrite()
    {
        Assert.Equal("#4E88CA", ColorText.Hex(RGBAColor.BrandBlue));
        Assert.Equal("#4E88CA80", ColorText.HexWithAlpha(RGBAColor.BrandBlue.WithAlpha(0.5)));
        Assert.Equal(RGBAColor.BrandBlue, ColorText.ParseHex("4e88ca"));
        Assert.Equal(RGBAColor.BrandBlue, ColorText.ParseHex(" # 4E 88 CA "));
        Assert.Equal(RGBAColor.BrandBlue, ColorText.ParseHex("hash 4e88ca"));
        Assert.Equal(RGBAColor.BrandBlue.WithAlpha(0.25), ColorText.ParseHex("#4e88ca", alpha: 0.25));
        Assert.Equal(0x80 / 255.0, ColorText.ParseHex("#4e88ca80", alpha: 0.25)!.Value.Alpha, 6);
        Assert.Equal(RGBAColor.White, ColorText.ParseHex("#fff"));
        Assert.Null(ColorText.ParseHex("blue"));
        Assert.Null(ColorText.ParseHex("#12345"));
    }

    [Fact]
    public void ColoursHavePlainNamesForNarratorAndVoiceControl()
    {
        Assert.Equal("brand blue", ColorText.Describe(RGBAColor.BrandBlue));
        Assert.Equal("brand orange", ColorText.Describe(RGBAColor.BrandOrange));
        Assert.Equal("white", ColorText.Describe(RGBAColor.White));
        Assert.Equal("black", ColorText.Describe(RGBAColor.Black));
        Assert.Equal("light grey", ColorText.Describe(RGBAColor.FromWhite(0.85)));
        Assert.Equal("dark grey", ColorText.Describe(RGBAColor.FromWhite(0.2)));
        Assert.Equal("red", ColorText.Describe(new RGBAColor(0.9, 0.1, 0.1)));
        Assert.Equal("dark green", ColorText.Describe(new RGBAColor(0.05, 0.35, 0.1)));
        Assert.Equal("light blue", ColorText.Describe(new RGBAColor(0.7, 0.8, 0.95)));
        Assert.Equal("brown", ColorText.Describe(new RGBAColor(0.5, 0.3, 0.1)));
        Assert.Equal("transparent", ColorText.Describe(RGBAColor.Clear));
        Assert.Equal("black, 35% opaque", ColorText.Describe(RGBAColor.FromWhite(0, 0.35)));
        Assert.Equal("Colour #4E88CA, brand blue", ColorText.AccessibleName(RGBAColor.BrandBlue));
    }

    [Fact]
    public void RecentColoursAreKeptMostRecentFirstWithoutDuplicates()
    {
        using var env = new TestEnvironment();
        var preferences = env.Preferences;
        preferences.NoteColorUsed(RGBAColor.BrandBlue);
        preferences.NoteColorUsed(RGBAColor.White);
        preferences.NoteColorUsed(RGBAColor.BrandBlue);
        preferences.NoteColorUsed(RGBAColor.FromWhite(0, 0.5));
        Assert.Equal([RGBAColor.FromWhite(0, 128 / 255.0), RGBAColor.BrandBlue, RGBAColor.White], preferences.RecentColors);
        for (int i = 0; i < 20; i++) preferences.NoteColorUsed(new RGBAColor(i / 20.0, 0, 0));
        Assert.Equal(Preferences.MaxRecentColors, preferences.RecentColors.Count);

        var reloaded = new Preferences(preferences.FilePath, env.LogoFolder);
        Assert.Equal(preferences.RecentColors, reloaded.RecentColors);
    }

    [Fact]
    public void ColourSourcesFollowTheDesignAndLibrary()
    {
        using var env = new TestEnvironment();
        var model = env.Model(Make.Design(Make.Rect(0, 0, 10, 10)));
        var sources = new ColorSources(model);
        var changes = new List<string?>();
        sources.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        Assert.Equal([RGBAColor.BrandBlue, RGBAColor.BrandOrange], sources.Brand);
        Assert.Equal(7, sources.SwatchStrip.Count);
        Assert.Equal([RGBAColor.White, RGBAColor.BrandBlue], sources.InUse);

        sources.AddToPalette(RGBAColor.BrandOrange.WithAlpha(0.5));
        Assert.Equal([RGBAColor.BrandOrange], sources.DocumentPalette);
        Assert.True(sources.IsInPalette(RGBAColor.BrandOrange));
        Assert.Contains(nameof(ColorSources.DocumentPalette), changes);

        sources.NoteUsed(RGBAColor.White);
        Assert.Contains(nameof(ColorSources.Recent), changes);
        sources.Detach();
        changes.Clear();
        sources.RemoveFromPalette(RGBAColor.BrandOrange);
        Assert.Empty(changes);
        Assert.Empty(sources.DocumentPalette);
    }
}

/// Fonts with fixed faces for the font picker tests.
sealed class FakeFontCatalog : IFontCatalog
{
    public IReadOnlyList<string> Families { get; } = ["Arial", "Bahnschrift", "Consolas", "Georgia", "Segoe UI", "Segoe UI Emoji"];

    public IReadOnlyList<InstalledFontFace> Faces(string family) => family switch
    {
        "Segoe UI" =>
        [
            new("Segoe UI", "SegoeUI-Light", "Light", 300, false, 5),
            new("Segoe UI", "SegoeUI", "Regular", 400, false, 5),
            new("Segoe UI", "SegoeUI-Italic", "Italic", 400, true, 5),
            new("Segoe UI", "SegoeUI-Bold", "Bold", 700, false, 5),
        ],
        "Consolas" => [new("Consolas", "Consolas", "Regular", 400, false, 5)],
        _ when Families.Contains(family) => [new(family, family.Replace(" ", ""), "Regular", 400, false, 5)],
        _ => [],
    };
}

public class PanelFontTests
{
    [Fact]
    public void RecentFontsComeFirstOnlyWhenNotSearching()
    {
        var catalog = new FakeFontCatalog();
        var rows = FontList.Rows(catalog.Families, ["Georgia", "Helvetica Neue", "Arial"], "", "Arial");
        Assert.Equal(["Recent", "Georgia", "Arial", "All fonts", "Arial", "Bahnschrift"], rows.Take(6).Select(r => r.Text));
        Assert.True(rows[0].IsHeader);
        Assert.True(rows[2].IsCurrent);
        Assert.Equal("Arial, current font", rows[2].AccessibleName);
        Assert.Equal(2 + 1 + catalog.Families.Count + 1, rows.Count);
        // Arial is listed under Recent and under All fonts: two distinct rows.
        var arials = rows.Where(r => r.Text == "Arial").ToList();
        Assert.Equal(2, arials.Count);
        Assert.NotEqual(arials[0], arials[1]);

        var results = FontList.Rows(catalog.Families, ["Georgia"], "segoe", null);
        Assert.Equal(["Results", "Segoe UI", "Segoe UI Emoji"], results.Select(r => r.Text));
        Assert.Equal(["Results", "Segoe UI", "Segoe UI Emoji"], FontList.Rows(catalog.Families, [], "SEGOEUI", null).Select(r => r.Text));
        Assert.Equal(["Results"], FontList.Rows(catalog.Families, [], "zzz", null).Select(r => r.Text));
    }

    [Fact]
    public void TheStyleMenuListsFacesAndKeepsAnUnlistedCurrentFace()
    {
        var catalog = new FakeFontCatalog();
        var faces = FontList.FaceOptions(catalog.Faces("Segoe UI"), "segoeui-bold");
        Assert.Equal(["Light", "Regular", "Italic", "Bold"], faces.Select(f => f.Name));
        Assert.Equal("SegoeUI-Bold", FontList.Find(faces, "SEGOEUI-BOLD")!.PostScriptName);

        var unknown = FontList.FaceOptions(catalog.Faces("Segoe UI"), "SegoeUI-Black");
        Assert.Equal(new FontFaceOption("SegoeUI-Black", "Regular"), unknown[^1]);
        Assert.Single(FontList.FaceOptions(catalog.Faces("Consolas"), "Consolas"));
    }

    [Fact]
    public void PickerSearchesAndPicks()
    {
        using var env = new TestEnvironment();
        env.Preferences.NoteFontUsed("Georgia");
        var picker = new FontPickerViewModel(new FakeFontCatalog(), env.Preferences);
        string? picked = null;
        picker.Picked = f => picked = f;
        picker.Reset("Arial");
        Assert.Equal("Recent", picker.Rows[0].Text);
        picker.SearchText = "bahn";
        Assert.Equal(["Results", "Bahnschrift"], picker.Rows.Select(r => r.Text));
        Assert.Equal(1, picker.FamilyCount);
        picker.Pick("Bahnschrift");
        Assert.Equal("Bahnschrift", picked);
        picker.Reset("Bahnschrift");
        Assert.Equal("", picker.SearchText);
        Assert.Equal("Recent", picker.Rows[0].Text);
    }

    [Fact]
    public void TheRealCatalogListsInstalledFonts()
    {
        var families = SystemFontCatalog.Shared.Families;
        Assert.NotEmpty(families);
        Assert.NotEmpty(SystemFontCatalog.Shared.Faces(families[0]));
        Assert.Empty(SystemFontCatalog.Shared.Faces("No Such Font Family"));
    }
}

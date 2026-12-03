using System.Text.Json.Nodes;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Core.Tests;

/// The .wheelhouse format must match the Mac version exactly, so documents move between platforms.
/// Fixtures/mac/everything.wheelhouse was written by the Mac app's own code (see Fixtures/README.md).
public class ModelJsonTests
{
    static Guid Id(int n) => Guid.Parse($"00000000-0000-4000-8000-{n:D12}");

    [Fact]
    public void ReadsMacDocument()
    {
        var design = Design.Decode(Fixtures.Bytes("mac/everything.wheelhouse"));

        Assert.Equal(new SizeD(800, 600), design.Size);
        Assert.Equal(MeasurementUnit.Mm, design.Unit);
        Assert.Equal("#fdf8f0", design.Background?.HexString);
        Assert.Equal([RGBAColor.BrandBlue, RGBAColor.BrandOrange], design.Palette);
        Assert.Equal(16, design.Elements.Count);
        Assert.Equal(2, design.Assets.Count); // the unreferenced asset was pruned when saving

        var rect = design.FindElement(Id(1))!;
        var shape = Assert.IsType<ShapeContent>(rect.Content);
        Assert.Equal(ShapeKind.Rectangle, shape.ShapeKind);
        Assert.Equal(new RectD(20, 20, 220, 140), rect.Frame);
        Assert.Equal(20, shape.CornerRadius);
        Assert.Equal(StrokeDash.Dashed, shape.Stroke!.Dash);
        Assert.Equal(StrokeJoin.Round, shape.Stroke.Join);

        var arrow = Assert.IsType<ShapeContent>(design.FindElement(Id(4))!.Content);
        Assert.Null(arrow.Fill); // absent key means no fill
        Assert.Equal(StrokeCap.Round, arrow.Stroke!.Cap);

        var ellipse = design.FindElement(Id(2))!;
        Assert.Equal(0.8, ellipse.Opacity);
        Assert.Equal(10, ellipse.Shadow!.Blur);

        var image = design.FindElement(Id(10))!;
        var img = Assert.IsType<ImageContent>(image.Content);
        Assert.True(image.FlipX);
        Assert.Equal(8, image.Rotation);
        Assert.Equal(Id(100), img.AssetId);
        Assert.Equal(Id(101), img.MaskAssetId);
        Assert.Equal(new RectD(0.1, 0.05, 0.8, 0.9), img.Crop);

        var title = Assert.IsType<TextContent>(design.FindElement(Id(11))!.Content);
        Assert.Equal("Wheelie Mods\nDesign Studio", title.Text);
        Assert.Equal("Arial-BoldMT", title.PostScriptName);
        Assert.Equal(TextAlignment.Center, title.Alignment);
        Assert.True(title.Underline);
        Assert.Equal(1.5, title.Outline!.Width);

        var vector = design.Elements.Select(e => e.Content).OfType<VectorContent>().Single();
        Assert.Equal("test-logo.svg", vector.Source!.FileName);
        Assert.Equal(new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(786_000_000.5), vector.Source.Modified);
        Assert.Contains(vector.Paths, p => p.FillRule == FillRule.EvenOdd);
        Assert.Contains(vector.Paths, p => p.Fill is null && p.Stroke is not null);

        Assert.True(design.FindElement(Id(14))!.IsHidden);
        Assert.True(design.FindElement(Id(15))!.IsLocked);
    }

    [Fact]
    public void WritesTheSameJsonAsTheMac()
    {
        var macBytes = Fixtures.Bytes("mac/everything.wheelhouse");
        var design = Design.Decode(macBytes);
        var ours = JsonNode.Parse(design.Encode());
        var theirs = JsonNode.Parse(macBytes);
        // The file is from before curved text: the Mac now writes "curve": 0 on every text, as we do.
        foreach (var text in ours!["elements"]!.AsArray().Select(e => e!["content"]!["text"]).OfType<JsonObject>())
        {
            Assert.Equal(0, text["curve"]!.GetValue<double>());
            text.Remove("curve");
        }
        Assert.True(JsonNode.DeepEquals(ours, theirs), "Re-encoded document differs from the Mac's");
        // Keys are sorted like Swift's JSONEncoder(.sortedKeys).
        var keys = ours!.AsObject().Select(p => p.Key).ToList();
        Assert.Equal(keys.Order(StringComparer.Ordinal), keys);
    }

    [Fact]
    public void RoundTripsAndPrunesAssets()
    {
        var design = Design.Decode(Fixtures.Bytes("mac/everything.wheelhouse"));
        design.Assets[Guid.NewGuid()] = [9, 9, 9];
        var again = Design.Decode(design.Encode());
        Assert.Equal(2, again.Assets.Count);
        design.PruneUnusedAssets();
        Assert.Equal(design, again);
    }

    [Fact]
    public void CopyIsDeepAndEqual()
    {
        var design = Design.Decode(Fixtures.Bytes("mac/everything.wheelhouse"));
        var copy = design.Copy();
        Assert.Equal(design, copy);

        var vector = copy.Elements.Select(e => e.Content).OfType<VectorContent>().Single();
        vector.ReplaceColor(RGBAColor.BrandBlue, RGBAColor.Black);
        copy.Elements[0].Frame = new RectD(1, 2, 3, 4);
        Assert.NotEqual(design, copy);
        Assert.Equal(new RectD(20, 20, 220, 140), design.Elements[0].Frame);
        Assert.Contains(design.Elements.Select(e => e.Content).OfType<VectorContent>().Single().Colors, c => c == RGBAColor.BrandBlue);
    }

    [Fact]
    public void MissingKeysTakeMacDefaults()
    {
        var json = """
            {"size":[100,50],"elements":[{"id":"8B1F0C2E-3C55-4C8D-9E3B-2A3B4C5D6E7F","frame":[[1,2],[3,4]],
              "content":{"type":"text","text":{"text":"Hi"}}}]}
            """u8.ToArray();
        var design = Design.Decode(json);
        Assert.Null(design.Background); // absent = transparent
        Assert.Equal(MeasurementUnit.Px, design.Unit);
        var e = design.Elements.Single();
        Assert.Equal("Hi", e.Name);
        Assert.Equal(1, e.Opacity);
        var t = Assert.IsType<TextContent>(e.Content);
        Assert.Equal("Helvetica Neue", t.FontFamily);
        Assert.Equal(48, t.FontSize);
        Assert.Equal(1.15, t.LineHeight);
    }

    [Fact]
    public void RejectsNewerFormatsAndJunk()
    {
        var newer = """{"formatVersion":2,"size":[1,1]}"""u8.ToArray();
        var ex = Assert.Throws<DesignFormatException>(() => Design.Decode(newer));
        Assert.Contains("newer version", ex.Message);
        Assert.Throws<DesignFormatException>(() => Design.Decode("not json"u8.ToArray()));
        Assert.Throws<DesignFormatException>(() => Design.Decode("""{"elements":[]}"""u8.ToArray()));
    }

    [Fact]
    public void TransformsMatchCoreGraphics()
    {
        var e = new Element(new RectD(100, 100, 200, 100), new ShapeContent(ShapeKind.Rectangle)) { Rotation = 90 };
        // Rotating 90° clockwise about the centre (200, 150): local top-left (0,0) lands at (250, 50).
        var tl = new PointD(0, 0).Applying(e.Transform);
        Assert.Equal(250, tl.X, 9);
        Assert.Equal(50, tl.Y, 9);
        Assert.Equal(new RectD(150, 50, 100, 200), Round(e.BoundingBox));
        Assert.True(e.Contains(new PointD(200, 60)));
        Assert.False(e.Contains(new PointD(110, 110)));

        var t = AffineD.Translation(10, 0).Scaled(2, 3);
        Assert.Equal(new PointD(12, 3), t.Transform(new PointD(1, 1)));
        var inv = t.Inverted();
        Assert.Equal(new PointD(1, 1), inv.Transform(new PointD(12, 3)));
    }

    static RectD Round(RectD r) => new(Math.Round(r.X, 6), Math.Round(r.Y, 6), Math.Round(r.Width, 6), Math.Round(r.Height, 6));

    [Fact]
    public void PathDataParsesAndPrints()
    {
        var path = PathData.Parse("m10 10h20v20h-20z M0,0 Q5 5 10 0 T 20 0 a5 5 0 0 1 10 0");
        Assert.Equal("M10,10L30,10L30,30L10,30ZM0,0Q5,5 10,0Q15,-5 20,0C20,-2.761 22.239,-5 25,-5C27.761,-5 30,-2.761 30,0", path.SvgString());
        Assert.Equal(path, PathData.Parse(path.SvgString(precision: null)));
        Assert.Throws<SvgPathException>(() => PathData.Parse("L 10"));
        Assert.Equal("1.5", NumberFormat.Format(1.50001));
        Assert.Equal("0", NumberFormat.Format(-0.0001));
        Assert.Equal("0.1", NumberFormat.Exact(0.1));
    }
}

static class Fixtures
{
    public static string PathOf(string relative) =>
        Path.Combine(AppContext.BaseDirectory, "Fixtures", relative.Replace('/', Path.DirectorySeparatorChar));

    public static byte[] Bytes(string relative) => File.ReadAllBytes(PathOf(relative));
}

public class LinkedSourceTimeTests
{
    [Fact]
    public void FileTimesSurviveSavingExactly()
    {
        // Windows file times have 100 ns resolution; the document stores seconds in a double.
        var random = new Random(42);
        var start = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero).UtcTicks;
        for (int i = 0; i < 2000; i++)
        {
            var ticks = start + (long)(random.NextDouble() * TimeSpan.FromDays(3650).Ticks);
            var design = new Design();
            design.Elements.Add(new Element(new RectD(0, 0, 10, 10),
                new VectorContent([], new RectD(0, 0, 1, 1), new LinkedSource("C:\\Logo\\a.svg", new DateTimeOffset(ticks, TimeSpan.Zero)))));
            var again = Design.Decode(design.Encode());
            Assert.Equal(design.Elements, again.Elements);
        }
    }
}

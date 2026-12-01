using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using SkiaSharp;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Core.Tests;

/// Text layout must reproduce Core Text: same line breaks, same baselines, same widths.
/// Expected values come from the Mac (Fixtures/mac/text-metrics.txt, and Core Text probes recorded
/// below) using Arial, Georgia and Times New Roman, which are installed on macOS and Windows alike.
public partial class TextLayoutTests
{
    static Guid Id(int n) => Guid.Parse($"00000000-0000-4000-8000-{n:D12}");

    sealed record MacLine(PointD Origin, double Width);
    sealed record MacMetrics(Guid Id, SizeD Size, string[] Lines, MacLine[] LineMetrics, SizeD Natural, double LineHeight);

    [GeneratedRegex(@"^(?<id>\S+) size=(?<w>[\d.]+)x(?<h>[\d.]+) lines=(?<lines>\[.*\])$")]
    private static partial Regex HeaderRegex();
    [GeneratedRegex(@"^\s+line \d+ origin=\((?<x>[-\d.e]+), (?<y>[-\d.e]+)\) width=(?<w>[-\d.e]+)$")]
    private static partial Regex LineRegex();
    [GeneratedRegex(@"^\s+natural=(?<w>[\d.]+)x(?<h>[\d.]+) lineHeight=(?<lh>[\d.]+)$")]
    private static partial Regex NaturalRegex();

    static double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);

    static List<MacMetrics> ReadMacMetrics()
    {
        var result = new List<MacMetrics>();
        Guid id = default; SizeD size = default; string[] lines = []; var lineMetrics = new List<MacLine>();
        foreach (var raw in File.ReadAllLines(Fixtures.PathOf("mac/text-metrics.txt")))
        {
            if (HeaderRegex().Match(raw) is { Success: true } h)
            {
                id = Guid.Parse(h.Groups["id"].Value);
                size = new SizeD(D(h.Groups["w"].Value), D(h.Groups["h"].Value));
                lines = JsonSerializer.Deserialize<string[]>(h.Groups["lines"].Value)!;
                lineMetrics = [];
            }
            else if (LineRegex().Match(raw) is { Success: true } l)
            {
                lineMetrics.Add(new MacLine(new PointD(D(l.Groups["x"].Value), D(l.Groups["y"].Value)), D(l.Groups["w"].Value)));
            }
            else if (NaturalRegex().Match(raw) is { Success: true } n)
            {
                result.Add(new MacMetrics(id, size, lines, [.. lineMetrics], new SizeD(D(n.Groups["w"].Value), D(n.Groups["h"].Value)),
                                          D(n.Groups["lh"].Value)));
            }
        }
        return result;
    }

    [Fact]
    public void MatchesCoreTextOnTheFixture()
    {
        var design = Design.Decode(Fixtures.Bytes("mac/everything.wheelhouse"));
        var expected = ReadMacMetrics();
        Assert.Equal(3, expected.Count);
        foreach (var mac in expected)
        {
            var element = design.FindElement(mac.Id)!;
            var text = Assert.IsType<TextContent>(element.Content);
            var layout = new TextLayout(text, element.Frame.Width);
            Assert.Equal(mac.Lines.Select(s => s.TrimEnd('\n')), layout.LineStrings);
            Assert.Equal(mac.Size, layout.Size);
            for (int i = 0; i < mac.LineMetrics.Length; i++)
            {
                Assert.Equal(mac.LineMetrics[i].Origin.X, layout.LineOrigins[i].X, 0.01);
                Assert.Equal(mac.LineMetrics[i].Origin.Y, layout.LineOrigins[i].Y, 0.01);
                Assert.Equal(mac.LineMetrics[i].Width, layout.LineWidth(i), 0.01);
            }
            var natural = TextLayout.NaturalSize(text);
            Assert.Equal(mac.Natural.Width, natural.Width, 0.01);
            Assert.Equal(mac.Natural.Height, natural.Height, 0.01);
            Assert.Equal(mac.LineHeight, FontResolver.NaturalLineHeight(text), 1e-6);
        }
    }

    // MARK: - Core Text battery

    /// Layouts computed by the Mac's own TextLayout (Core Text) for fonts installed on macOS and
    /// Windows: line breaks (hyphens, dashes, slashes, long words, explicit breaks of every kind),
    /// alignment with hanging spaces, justification (spaces, then letters), letter spacing (including
    /// negative), tabs, line-height multiples, kerning and decorations. "ink" is the tight bounds of
    /// outlinePath() — glyph outlines plus underline/strikethrough.
    const string CoreTextCases = """
[
{"text":"Wheelie Mods makes great stuff","family":"Arial","ps":"ArialMT","size":30.0,"width":120.0,"align":"left","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"ArialMT","lines":["Wheelie ","Mods ","makes ","great ","stuff"],"origins":[[0.0,31.95],[0.0,70.9],[0.0,109.85],[0.0,148.8],[0.0,187.75]],"widths":[108.3838,73.3594,88.3594,68.3789,56.1475],"layoutSize":[120.0,195.0],"natural":[427.9688,39.6716],"ink":[0.3662,10.4754,107.1387,188.1016],"lineHeightNatural":34.4971},
{"text":"Wheelie Mods makes great stuff","family":"Arial","ps":"ArialMT","size":30.0,"width":2000.0,"align":"left","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"ArialMT","lines":["Wheelie Mods makes great stuff"],"origins":[[0.0,31.95]],"widths":[427.9688],"layoutSize":[2000.0,39.6716],"natural":[427.9688,39.6716],"ink":[0.3662,10.1092,429.0088,38.2635],"lineHeightNatural":34.4971},
{"text":"well-known self-evident truth","family":"Arial","ps":"Arial-BoldMT","size":20.0,"width":60.0,"align":"left","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"Arial-BoldMT","lines":["well-","know","n self-","evide","nt ","truth"],"origins":[[0.0,21.3],[0.0,47.6],[0.0,73.9],[0.0,100.2],[0.0,126.5],[0.0,152.8]],"widths":[44.4531,51.1133,58.8965,51.1426,18.877,45.5371],"layoutSize":[60.0,158.0],"natural":[275.5762,26.4478],"ink":[0.0879,6.9836,58.75,153.0344],"lineHeightNatural":22.998},
{"text":"1-2-3-4-5-6 well-known","family":"Arial","ps":"Arial-BoldMT","size":20.0,"width":60.0,"align":"left","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"Arial-BoldMT","lines":["1-2-3-","4-5-6 ","well-","know","n"],"origins":[[0.0,21.3],[0.0,47.6],[0.0,73.9],[0.0,100.2],[0.0,126.5]],"widths":[53.3496,46.6895,44.4531,51.1133,12.2168],"layoutSize":[60.0,131.0],"natural":[213.3789,26.4478],"ink":[0.0879,6.925,53.2031,126.5],"lineHeightNatural":22.998},
{"text":"ab\u2014cd\u2013ef/gh","family":"Arial","ps":"Arial-BoldMT","size":20.0,"width":45.0,"align":"left","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"Arial-BoldMT","lines":["ab\u2014","cd\u2013","ef/","gh"],"origins":[[0.0,21.3],[0.0,47.6],[0.0,73.9],[0.0,100.2]],"widths":[43.3398,34.4629,23.3398,24.4336],"layoutSize":[45.0,105.0],"natural":[125.5762,26.4478],"ink":[0.6348,6.9836,43.3398,104.409],"lineHeightNatural":22.998},
{"text":"Supercalifragilisticexpialidocious","family":"Arial","ps":"Arial-BoldMT","size":20.0,"width":100.0,"align":"left","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"Arial-BoldMT","lines":["Supercalif","ragilistice","xpialidoci","ous"],"origins":[[0.0,21.3],[0.0,47.6],[0.0,73.9],[0.0,100.2]],"widths":[96.6992,93.3789,92.2461,35.5566],"layoutSize":[100.0,105.0],"natural":[317.8809,26.4478],"ink":[0.1172,6.7395,97.2852,100.4344],"lineHeightNatural":22.998},
{"text":"Supercalifragilisticexpialidocious","family":"Arial","ps":"Arial-BoldMT","size":20.0,"width":100.0,"align":"justified","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"Arial-BoldMT","lines":["Supercalif","ragilistice","xpialidoci","ous"],"origins":[[0.0,21.3],[0.0,47.6],[0.0,73.9],[0.0,100.2]],"widths":[100.0,100.0,100.0,35.5566],"layoutSize":[100.0,105.0],"natural":[317.8809,26.4478],"ink":[0.1172,6.7395,100.5859,100.4344],"lineHeightNatural":22.998},
{"text":"abc\n","family":"Arial","ps":"Arial-BoldMT","size":20.0,"width":400.0,"align":"left","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"Arial-BoldMT","lines":["abc"],"origins":[[0.0,21.3]],"widths":[34.4629],"layoutSize":[400.0,52.8955],"natural":[34.4629,52.8955],"ink":[0.7129,6.9836,33.9551,21.5344],"lineHeightNatural":22.998},
{"text":"abc\n\n","family":"Arial","ps":"Arial-BoldMT","size":20.0,"width":400.0,"align":"left","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"Arial-BoldMT","lines":["abc",""],"origins":[[0.0,21.3],[0.0,47.6]],"widths":[34.4629,0.0],"layoutSize":[400.0,78.4478],"natural":[34.4629,78.4478],"ink":[0.7129,6.9836,33.9551,21.5344],"lineHeightNatural":22.998},
{"text":"a\r\nb\u2028c\u2029d\re","family":"Arial","ps":"Arial-BoldMT","size":20.0,"width":400.0,"align":"left","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"Arial-BoldMT","lines":["a","b","c","d","e"],"origins":[[0.0,21.3],[0.0,47.6],[0.0,73.9],[0.0,100.2],[0.0,126.5]],"widths":[11.123,12.2168,11.123,12.2168,11.123],"layoutSize":[400.0,131.0],"natural":[12.2168,131.0],"ink":[0.6348,10.6945,11.4453,126.7344],"lineHeightNatural":22.998},
{"text":"","family":"Georgia","ps":"Georgia","size":24.0,"width":200.0,"align":"center","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"Georgia","lines":[""],"origins":[[100.0,26.05]],"widths":[0.0],"layoutSize":[200.0,32.0],"natural":[14.4,32.0],"ink":null,"lineHeightNatural":27.2695},
{"text":"\n","family":"Georgia","ps":"Georgia","size":24.0,"width":200.0,"align":"left","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"Georgia","lines":[""],"origins":[[0.0,26.05]],"widths":[0.0],"layoutSize":[200.0,63.36],"natural":[14.4,63.36],"ink":null,"lineHeightNatural":27.2695},
{"text":"a  b   c    d","family":"Arial","ps":"Arial-BoldMT","size":20.0,"width":30.0,"align":"center","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"Arial-BoldMT","lines":["a  ","b   ","c    ","d"],"origins":[[9.4385,21.3],[8.8916,47.6],[9.4385,73.9],[8.8916,100.2]],"widths":[11.123,12.2168,11.123,12.2168],"layoutSize":[30.0,105.0],"natural":[96.6895,26.4478],"ink":[9.7119,10.6945,20.3369,100.4344],"lineHeightNatural":22.998},
{"text":" lead","family":"Arial","ps":"Arial-BoldMT","size":20.0,"width":400.0,"align":"right","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"Arial-BoldMT","lines":[" lead"],"origins":[[354.4238,21.3]],"widths":[45.5762],"layoutSize":[400.0,26.4478],"natural":[45.5762,26.4478],"ink":[361.416,6.9836,398.7305,21.5344],"lineHeightNatural":22.998},
{"text":"   ","family":"Arial","ps":"Arial-BoldMT","size":20.0,"width":400.0,"align":"center","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"Arial-BoldMT","lines":["   "],"origins":[[200.0,21.3]],"widths":[0.0],"layoutSize":[400.0,26.4478],"natural":[12.0,26.4478],"ink":null,"lineHeightNatural":22.998},
{"text":"Strong, light accessories for everyday wheelchair users. Designed in Australia.","family":"Georgia","ps":"Georgia-Italic","size":22.0,"width":300.0,"align":"justified","kern":0.0,"lineHeight":1.4,"uppercase":false,"underline":false,"strike":false,"font":"Georgia-Italic","lines":["Strong, light accessories for ","everyday wheelchair users. ","Designed in Australia."],"origins":[[0.0,30.0],[0.0,65.0],[0.0,100.0]],"widths":[300.0,300.0,220.2578],"layoutSize":[300.0,105.0],"natural":[775.6074,35.0],"ink":[-0.3115,13.3604,300.0967,104.7695],"lineHeightNatural":24.9971},
{"text":"Strong, light accessories for everyday wheelchair users. Designed in Australia.","family":"Georgia","ps":"Georgia-Italic","size":22.0,"width":200.0,"align":"justified","kern":0.0,"lineHeight":1.4,"uppercase":false,"underline":false,"strike":false,"font":"Georgia-Italic","lines":["Strong, light ","accessories for ","everyday ","wheelchair users. ","Designed in ","Australia."],"origins":[[0.0,30.0],[0.0,65.0],[0.0,100.0],[0.0,135.0],[0.0,170.0],[0.0,205.0]],"widths":[200.0,200.0,200.0,200.0,200.0,98.6348],"layoutSize":[200.0,210.0],"natural":[775.6074,35.0],"ink":[-1.7188,13.3711,200.6553,205.3115],"lineHeightNatural":24.9971},
{"text":"aa bb cccccccccccccccccccccccccccccccccc","family":"Arial","ps":"Arial-BoldMT","size":20.0,"width":80.0,"align":"justified","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"Arial-BoldMT","lines":["aa bb ","ccccccc","ccccccc","ccccccc","ccccccc","cccccc"],"origins":[[0.0,21.3],[0.0,47.6],[0.0,73.9],[0.0,100.2],[0.0,126.5],[0.0,152.8]],"widths":[80.0,80.0,80.0,80.0,80.0,66.7383],"layoutSize":[80.0,158.0],"natural":[435.9766,26.4478],"ink":[0.7129,6.9836,79.4922,153.0344],"lineHeightNatural":22.998},
{"text":"aa bb cc cccccccccccccccccccccccccccccccccc","family":"Arial","ps":"Arial-BoldMT","size":40.0,"width":200.0,"align":"justified","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"Arial-BoldMT","lines":["aa bb cc ","cccccccc","cccccccc","cccccccc","cccccccc","cc"],"origins":[[0.0,42.6],[0.0,94.2],[0.0,145.8],[0.0,197.4],[0.0,249.0],[0.0,300.6]],"widths":[200.0,200.0,200.0,200.0,200.0,44.4922],"layoutSize":[200.0,310.0],"natural":[927.5586,52.8955],"ink":[1.4258,13.9672,198.9844,301.0688],"lineHeightNatural":45.9961},
{"text":"The quick brown fox jumps over the lazy dog again and again","family":"Times New Roman","ps":"TimesNewRomanPSMT","size":20.0,"width":150.0,"align":"justified","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"TimesNewRomanPSMT","lines":["The quick brown ","fox jumps over ","the lazy dog again ","and again"],"origins":[[0.0,21.3],[0.0,47.6],[0.0,73.9],[0.0,100.2]],"widths":[150.0,150.0,150.0,77.1875],"layoutSize":[150.0,105.0],"natural":[495.9668,26.4478],"ink":[0.1953,7.4133,150.127,104.5164],"lineHeightNatural":22.998},
{"text":"aa bb\u2028cc dd\ncc","family":"Arial","ps":"Arial-BoldMT","size":20.0,"width":400.0,"align":"justified","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"Arial-BoldMT","lines":["aa bb","cc dd","cc"],"origins":[[0.0,21.3],[0.0,47.6],[0.0,73.9]],"widths":[400.0,52.2363,22.2461],"layoutSize":[400.0,79.0],"natural":[100000.0,79.0],"ink":[0.7129,6.9836,399.2285,74.1344],"lineHeightNatural":22.998},
{"text":"limited grip friendly","family":"Times New Roman","ps":"TimesNewRomanPSMT","size":28.0,"width":320.0,"align":"right","kern":4.0,"lineHeight":1.15,"uppercase":true,"underline":false,"strike":true,"font":"TimesNewRomanPSMT","lines":["LIMITED GRIP ","FRIENDLY"],"origins":[[87.1699,29.65],[152.3613,66.3]],"widths":[232.8301,167.6387],"layoutSize":[320.0,73.0],"natural":[411.4688,37.0269],"ink":[87.1699,10.6871,320.0,66.6008],"lineHeightNatural":32.1973},
{"text":"Tight letters here","family":"Verdana","ps":"Verdana","size":18.0,"width":120.0,"align":"left","kern":-1.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"Verdana","lines":["Tight letters ","here"],"origins":[[0.0,21.3],[0.0,46.6]],"widths":[96.6875,36.5176],"layoutSize":[120.0,51.0],"natural":[138.5332,26.0],"ink":[0.0,7.6242,96.9492,46.8285],"lineHeightNatural":21.876},
{"text":"A\tB\tC","family":"Arial","ps":"Arial-BoldMT","size":20.0,"width":400.0,"align":"left","kern":3.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"Arial-BoldMT","lines":["A\tB\tC"],"origins":[[0.0,21.3]],"widths":[73.4434],"layoutSize":[400.0,26.4478],"natural":[73.4434,26.4478],"ink":[0.0,6.7395,69.418,21.5441],"lineHeightNatural":22.998},
{"text":"Tab\there and\tthere","family":"Arial","ps":"ArialMT","size":20.0,"width":400.0,"align":"left","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"ArialMT","lines":["Tab\there and\tthere"],"origins":[[0.0,21.3]],"widths":[185.5859],"layoutSize":[400.0,26.4478],"natural":[185.5859,26.4478],"ink":[0.4688,6.9836,184.7559,21.5344],"lineHeightNatural":22.998},
{"text":"Line one\nline two","family":"Arial","ps":"Arial-BoldMT","size":20.0,"width":400.0,"align":"left","kern":0.0,"lineHeight":0.8,"uppercase":false,"underline":false,"strike":false,"font":"Arial-BoldMT","lines":["Line one","line two"],"origins":[[0.0,13.6],[0.0,32.2]],"widths":[82.2266,74.4434],"layoutSize":[400.0,37.0],"natural":[82.2266,37.0],"ink":[1.4355,-0.7164,81.4282,32.4344],"lineHeightNatural":22.998},
{"text":"Line one\nline two","family":"Georgia","ps":"Georgia","size":30.0,"width":400.0,"align":"left","kern":0.0,"lineHeight":2.0,"uppercase":false,"underline":true,"strike":false,"font":"Georgia","lines":["Line one","line two"],"origins":[[0.0,63.0],[0.0,133.0]],"widths":[114.7559,105.4834],"layoutSize":[400.0,140.0],"natural":[114.7559,140.0],"ink":[0.0,40.8076,114.7559,137.1309],"lineHeightNatural":34.0869},
{"text":"AV To Wa LYAW","family":"Arial","ps":"Arial-BoldMT","size":40.0,"width":1000.0,"align":"left","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"Arial-BoldMT","lines":["AV To Wa LYAW"],"origins":[[0.0,42.6]],"widths":[298.5547],"layoutSize":[1000.0,52.8955],"natural":[298.5547,52.8955],"ink":[0.0,13.9672,298.5156,43.0687],"lineHeightNatural":45.9961},
{"text":"Type LYAW Tea","family":"Times New Roman","ps":"TimesNewRomanPSMT","size":40.0,"width":1000.0,"align":"center","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"TimesNewRomanPSMT","lines":["Type LYAW Tea"],"origins":[[368.291,42.75]],"widths":[263.418],"layoutSize":[1000.0,52.8955],"natural":[263.418,52.8955],"ink":[369.502,15.6602,631.6309,51.3828],"lineHeightNatural":45.9961},
{"text":"Courier says hello to the world","family":"Courier New","ps":"CourierNewPSMT","size":16.0,"width":150.0,"align":"right","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":true,"strike":true,"font":"CourierNewPSMT","lines":["Courier says ","hello to the ","world"],"origins":[[34.7812,15.7],[34.7812,36.4],[101.9922,57.1]],"widths":[115.2188,115.2188,48.0078],"layoutSize":[150.0,62.0],"natural":[297.6484,21.0],"ink":[34.7812,5.5672,150.0,61.8266],"lineHeightNatural":18.125},
{"text":"Trebuchet wraps here nicely","family":"Trebuchet MS","ps":"TrebuchetMS-Bold","size":26.0,"width":180.0,"align":"center","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"TrebuchetMS-Bold","lines":["Trebuchet ","wraps here ","nicely"],"origins":[[28.1294,28.5],[22.4482,63.0],[53.5518,97.5]],"widths":[123.7412,135.1035,72.8965],"layoutSize":[180.0,104.0],"natural":[347.4072,35.0],"ink":[22.6133,9.0762,156.7266,102.832],"lineHeightNatural":30.1895},
{"text":"Bold italic face","family":"Georgia","ps":"Georgia-BoldItalic","size":32.0,"width":500.0,"align":"left","kern":0.0,"lineHeight":1.15,"uppercase":false,"underline":false,"strike":false,"font":"Georgia-BoldItalic","lines":["Bold italic face"],"origins":[[0.0,34.4]],"widths":[248.0781],"layoutSize":[500.0,42.0],"natural":[248.0781,42.0],"ink":[-0.8594,10.15,247.3906,41.3375],"lineHeightNatural":36.3594}
]
""";

    public static TheoryData<int> CoreTextCaseIndices()
    {
        var data = new TheoryData<int>();
        int count = JsonDocument.Parse(CoreTextCases).RootElement.GetArrayLength();
        for (int i = 0; i < count; i++) data.Add(i);
        return data;
    }

    static TextContent Content(JsonElement c) => new(c.GetProperty("text").GetString()!)
    {
        FontFamily = c.GetProperty("family").GetString()!,
        PostScriptName = c.GetProperty("ps").GetString()!,
        FontSize = c.GetProperty("size").GetDouble(),
        Alignment = Enum.Parse<TextAlignment>(c.GetProperty("align").GetString()!, ignoreCase: true),
        LetterSpacing = c.GetProperty("kern").GetDouble(),
        LineHeight = c.GetProperty("lineHeight").GetDouble(),
        Uppercase = c.GetProperty("uppercase").GetBoolean(),
        Underline = c.GetProperty("underline").GetBoolean(),
        Strikethrough = c.GetProperty("strike").GetBoolean(),
    };

    [Theory]
    [MemberData(nameof(CoreTextCaseIndices))]
    public void MatchesCoreText(int index)
    {
        var c = JsonDocument.Parse(CoreTextCases).RootElement[index];
        var content = Content(c);
        Assert.Equal(c.GetProperty("font").GetString(), FontResolver.Typeface(content).PostScriptName);
        var layout = new TextLayout(content, c.GetProperty("width").GetDouble());

        Assert.Equal(c.GetProperty("lines").EnumerateArray().Select(l => l.GetString()), layout.LineStrings);
        var origins = c.GetProperty("origins").EnumerateArray().ToArray();
        var widths = c.GetProperty("widths").EnumerateArray().ToArray();
        for (int i = 0; i < layout.LineCount; i++)
        {
            Assert.Equal(origins[i][0].GetDouble(), layout.LineOrigins[i].X, 0.01);
            Assert.Equal(origins[i][1].GetDouble(), layout.LineOrigins[i].Y, 0.01);
            Assert.Equal(widths[i].GetDouble(), layout.LineWidth(i), 0.01);
        }
        var size = c.GetProperty("layoutSize");
        Assert.Equal(size[0].GetDouble(), layout.Size.Width, 0.01);
        Assert.Equal(size[1].GetDouble(), layout.Size.Height, 0.01);
        var natural = TextLayout.NaturalSize(content);
        Assert.Equal(c.GetProperty("natural")[0].GetDouble(), natural.Width, 0.01);
        Assert.Equal(c.GetProperty("natural")[1].GetDouble(), natural.Height, 0.01);
        Assert.Equal(c.GetProperty("lineHeightNatural").GetDouble(), FontResolver.NaturalLineHeight(content), 0.001);

        using var outline = layout.OutlinePath();
        if (c.GetProperty("ink").ValueKind == JsonValueKind.Null)
        {
            Assert.True(outline.IsEmpty);
        }
        else
        {
            var ink = c.GetProperty("ink");
            var bounds = outline.TightBounds;
            Assert.Equal(ink[0].GetDouble(), bounds.Left, 0.05);
            Assert.Equal(ink[1].GetDouble(), bounds.Top, 0.05);
            Assert.Equal(ink[2].GetDouble(), bounds.Right, 0.05);
            Assert.Equal(ink[3].GetDouble(), bounds.Bottom, 0.05);
        }
    }

    // MARK: - Ported from the Swift tests

    [Fact]
    public void MeasuresAndOutlines()
    {
        var text = new TextContent("Wheelie Mods makes great stuff") { FontSize = 30 };
        var narrow = new TextLayout(text, 120);
        var wide = new TextLayout(text, 2000);
        Assert.True(narrow.LineCount > wide.LineCount);
        Assert.True(narrow.Size.Height > wide.Size.Height);
        using var outline = wide.OutlinePath();
        Assert.False(outline.IsEmpty);
        Assert.True(TextLayout.NaturalSize(text).Width > 200);
    }

    // MARK: - Behaviour

    static TextContent Arial(string text, double size = 20) =>
        new(text) { FontFamily = "Arial", PostScriptName = "ArialMT", FontSize = size };

    [Fact]
    public void WidthIsAtLeastOneAndSizeUsesIt()
    {
        var layout = new TextLayout(Arial("Hi"), -5);
        Assert.Equal(1, layout.Width);
        Assert.Equal(1, layout.Size.Width);
        Assert.Equal(2, layout.LineCount); // "H", "i": a word alone too wide is cut
    }

    [Fact]
    public void ToleratesDegenerateInput()
    {
        Assert.Equal(1, new TextLayout(Arial("Hi"), double.NaN).Width);
        Assert.Equal(100_000, new TextLayout(Arial("Hi"), double.PositiveInfinity).Width);
        var zero = new TextLayout(Arial("Nothing to see", 0), 100);
        Assert.Equal(1, zero.LineCount);
        Assert.Equal(0, zero.Size.Height);
        using var path = zero.OutlinePath();
        Assert.True(path.IsEmpty);
        var controls = new TextLayout(Arial("a\u0001b\u200Dc"), 100);
        Assert.All(controls.Data.Lines[0].Runs, r => Assert.DoesNotContain((ushort)0, r.Glyphs));
    }

    [Fact]
    public void LayoutsAreSnapshotsAndShared()
    {
        var content = Arial("Shared layout");
        var a = new TextLayout(content, 300);
        var b = new TextLayout(content.Copy() as TextContent ?? content, 300);
        Assert.Same(a.Data, b.Data);
        content.Text = "Changed afterwards";
        Assert.Equal("Shared layout", a.Content.Text);
        Assert.Equal(["Shared layout"], a.LineStrings);
    }

    [Fact]
    public void KerningAndLetterSpacing()
    {
        // "AV" kerns tighter than the two letters measured apart.
        var av = new TextLayout(Arial("AV", 40), 1000).LineWidth(0);
        var a = new TextLayout(Arial("A", 40), 1000).LineWidth(0);
        var v = new TextLayout(Arial("V", 40), 1000).LineWidth(0);
        Assert.True(av < a + v - 1);
        // Letter spacing is added after every character, the last one included (Core Text kern).
        var spaced = Arial("AV", 40);
        spaced.LetterSpacing = 5;
        Assert.Equal(av + 10, new TextLayout(spaced, 1000).LineWidth(0), 0.001);
    }

    [Fact]
    public void LetterSpacingTurnsOffLigatures()
    {
        var plain = new TextContent("office") { FontFamily = "Times New Roman", PostScriptName = "TimesNewRomanPSMT", FontSize = 40 };
        var spaced = (TextContent)plain.Copy();
        spaced.LetterSpacing = 3;
        int Glyphs(TextLayout l) => l.Data.Lines.Sum(line => line.Runs.Sum(r => r.Glyphs.Length));
        Assert.Equal(6, Glyphs(new TextLayout(spaced, 1000)));
        Assert.True(Glyphs(new TextLayout(plain, 1000)) <= 6);
    }

    [Fact]
    public void FallsBackForMissingGlyphs()
    {
        var content = Arial("Hello \U0001F600 world \u65E5\u672C\u8A9E");
        var layout = new TextLayout(content, 2000);
        Assert.Equal(1, layout.LineCount);
        var faces = layout.Data.Lines[0].Runs.Select(r => r.Face.Typeface.FamilyName).Distinct().ToList();
        Assert.Contains("Arial", faces);
        Assert.True(faces.Count >= 3, string.Join(", ", faces)); // Arial + an emoji font + a CJK font
        Assert.All(layout.Data.Lines[0].Runs, r => Assert.DoesNotContain((ushort)0, r.Glyphs));
        using var surface = SKSurface.Create(new SKImageInfo(600, 60));
        layout.Draw(surface.Canvas);
        layout.Draw(surface.Canvas, selectableText: true);
    }

    [Fact]
    public void BreaksBetweenIdeographs()
    {
        var content = Arial("\u65E5\u672C\u8A9E\u306E\u30C6\u30AD\u30B9\u30C8\u3067\u3059");
        var layout = new TextLayout(content, 70);
        Assert.True(layout.LineCount >= 3);
        Assert.Equal(content.Text, string.Concat(layout.LineStrings));
        for (int i = 0; i < layout.LineCount; i++) Assert.True(layout.LineWidth(i) <= 70 + 1e-6);
    }

    [Fact]
    public void OrdersRightToLeftText()
    {
        var content = Arial("mixed \u05E9\u05DC\u05D5\u05DD world");
        var layout = new TextLayout(content, 2000);
        var runs = layout.Data.Lines[0].Runs;
        Assert.Equal(3, runs.Length);
        // The Hebrew run sits between the Latin ones and its first letter (shin) is drawn rightmost.
        var hebrew = runs[1];
        var text = System.Text.Encoding.UTF8.GetString(hebrew.Utf8);
        Assert.StartsWith("\u05E9", text);
        int shin = Array.IndexOf(hebrew.Clusters, 0u);
        Assert.Equal(hebrew.Positions.Max(p => p.X), hebrew.Positions[shin].X);
        Assert.True(runs[0].Positions[0].X < hebrew.Positions.Min(p => p.X));
        Assert.True(runs[2].Positions[0].X > hebrew.Positions.Max(p => p.X));
    }

    [Fact]
    public void DrawFillsTheOutlinePath()
    {
        var content = new TextContent("Outline me") { FontFamily = "Georgia", PostScriptName = "Georgia-Italic", FontSize = 40 };
        var layout = new TextLayout(content, 400);
        var info = new SKImageInfo(420, 60, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var drawn = SKSurface.Create(info);
        drawn.Canvas.Clear(SKColors.White);
        layout.Draw(drawn.Canvas);
        using var filled = SKSurface.Create(info);
        filled.Canvas.Clear(SKColors.White);
        using (var path = layout.OutlinePath())
        using (var paint = new SKPaint { IsAntialias = true, Color = SKColors.Black })
            filled.Canvas.DrawPath(path, paint);
        using var a = drawn.Snapshot();
        using var b = filled.Snapshot();
        using var pa = RenderVisualTests.Rgba(a);
        using var pb = RenderVisualTests.Rgba(b);
        Assert.True(pa.GetPixelSpan().SequenceEqual(pb.GetPixelSpan()));
        // Selectable text (PDF) uses the same glyphs at the same places.
        using var text = SKSurface.Create(info);
        text.Canvas.Clear(SKColors.White);
        layout.Draw(text.Canvas, selectableText: true);
        using var c = text.Snapshot();
        using var pc = RenderVisualTests.Rgba(c);
        var stats = RenderVisualTests.Compare(pa, pc, null, null);
        Assert.True(stats.MeanAbs < 3, stats.ToString());
    }

    [Fact]
    public void DecorationsFollowTheFontMetrics()
    {
        var content = new TextContent("Line") { FontFamily = "Arial", PostScriptName = "Arial-BoldMT", FontSize = 56, Underline = true };
        var layout = new TextLayout(content, 400);
        using var path = layout.OutlinePath();
        // Arial Bold: underline position -217/2048 em, thickness 215/2048 em (from its 'post' table).
        double baseline = layout.LineOrigins[0].Y;
        Assert.Equal(baseline + 217.0 / 2048 * 56 + 215.0 / 2048 * 56, path.TightBounds.Bottom, 0.01);
    }

    [Fact]
    public void LaysOutFromManyThreads()
    {
        var contents = Enumerable.Range(0, 64).Select(i => Arial($"Thread {i % 8} text that wraps around", 18 + i % 5)).ToArray();
        var expected = contents.Select(c => new TextLayout(c, 150).Size).ToArray();
        TextLayout.ClearCache();
        var results = new SizeD[contents.Length];
        Parallel.For(0, contents.Length, i =>
        {
            var layout = new TextLayout(contents[i], 150);
            using var surface = SKSurface.Create(new SKImageInfo(200, 200));
            layout.Draw(surface.Canvas);
            results[i] = layout.Size;
        });
        Assert.Equal(expected, results);
    }
}

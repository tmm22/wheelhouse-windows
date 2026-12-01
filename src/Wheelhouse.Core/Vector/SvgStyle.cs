using System.Globalization;

namespace Wheelhouse.Core;

/// A paint value after resolving keywords.
internal abstract record SvgPaint
{
    public sealed record NoPaint : SvgPaint;
    public sealed record Color(RGBAColor Value) : SvgPaint;
    public sealed record CurrentColor : SvgPaint;
    public sealed record Reference(string Id, RGBAColor? Fallback) : SvgPaint;

    public static readonly SvgPaint None = new NoPaint();
    public static readonly SvgPaint Current = new CurrentColor();
}

/// Very small CSS engine: simple selectors (<c>tag</c>, <c>.class</c>, <c>#id</c>, <c>tag.class</c>, <c>*</c>)
/// and declarations.
internal sealed class SvgStyleSheet
{
    internal sealed record Rule(string? Tag, List<string> Classes, string? Id, Dictionary<string, string> Declarations,
                                int Specificity, int Order);

    readonly List<Rule> rules = [];

    public SvgStyleSheet(string css)
    {
        var text = css;
        // Strip comments.
        int start;
        while ((start = text.IndexOf("/*", StringComparison.Ordinal)) >= 0)
        {
            int end = text.IndexOf("*/", start + 2, StringComparison.Ordinal);
            text = end >= 0 ? text.Remove(start, end + 2 - start) : text[..start];
        }
        int order = 0;
        foreach (var block in text.Split('}'))
        {
            var parts = block.Split('{');
            if (parts.Length != 2) continue;
            var declarations = Declarations(parts[1]);
            foreach (var rawSelector in parts[0].Split(','))
            {
                var selector = rawSelector.Trim();
                if (selector.Length == 0 || selector.AsSpan().IndexOfAny(" >+~:[") >= 0) continue;
                string? tag = null;
                var classes = new List<string>();
                string? id = null;
                var current = "";
                char mode = 't';
                void Flush()
                {
                    if (current.Length == 0) return;
                    switch (mode)
                    {
                        case '.': classes.Add(current); break;
                        case '#': id = current; break;
                        default: tag = current == "*" ? null : current; break;
                    }
                    current = "";
                }
                foreach (char ch in selector)
                {
                    if (ch is '.' or '#') { Flush(); mode = ch; }
                    else current += ch;
                }
                Flush();
                int specificity = (id is not null ? 100 : 0) + classes.Count * 10 + (tag is not null ? 1 : 0);
                rules.Add(new Rule(tag, classes, id, declarations, specificity, order));
                order++;
            }
        }
        rules.Sort((a, b) => a.Specificity != b.Specificity ? a.Specificity.CompareTo(b.Specificity) : a.Order.CompareTo(b.Order));
    }

    /// Declarations of every matching rule, later and more specific rules winning.
    public Dictionary<string, string> DeclarationsFor(XmlTreeNode node)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (rules.Count == 0) return result;
        var nodeClasses = new HashSet<string>(SvgText.SplitOnWhitespace(node["class"] ?? ""), StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            if (rule.Tag is { } tag && tag != node.Name) continue;
            if (rule.Id is { } id && id != node["id"]) continue;
            if (!rule.Classes.All(nodeClasses.Contains)) continue;
            foreach (var (key, value) in rule.Declarations) result[key] = value;
        }
        return result;
    }

    /// Parses <c>name: value; …</c> (a rule body or a <c>style</c> attribute). Names are lower-cased
    /// and <c>!important</c> is dropped.
    public static Dictionary<string, string> Declarations(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var declaration in text.Split(';'))
        {
            int colon = declaration.IndexOf(':');
            if (colon < 0) continue;
            var key = declaration[..colon].Trim().ToLowerInvariant();
            var value = declaration[(colon + 1)..].Trim();
            if (value.EndsWith("!important", StringComparison.Ordinal))
            {
                value = value[..^"!important".Length].TrimSpaces();
            }
            if (key.Length > 0) result[key] = value;
        }
        return result;
    }
}

/// Parsers for SVG attribute values: lengths, numbers, transforms, paints and colours.
internal static class SvgValues
{
    static readonly (string Suffix, Func<double, double, double> Factor)[] Units =
    [
        ("px", (_, _) => 1), ("mm", (_, _) => 96 / 25.4), ("cm", (_, _) => 96 / 2.54), ("in", (_, _) => 96),
        ("pt", (_, _) => 96.0 / 72.0), ("pc", (_, _) => 16), ("em", (_, fontSize) => fontSize),
        ("ex", (_, fontSize) => fontSize / 2), ("%", (reference, _) => reference / 100),
    ];

    /// Parses a length with optional unit into CSS pixels. Percentages resolve against <paramref name="reference"/>.
    public static double? Length(string? text, double reference = 0, double fontSize = 16)
    {
        var s = text?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        s = s.ToLowerInvariant();
        foreach (var (suffix, factor) in Units)
        {
            if (!s.EndsWith(suffix, StringComparison.Ordinal)) continue;
            if (ParseDouble(s[..^suffix.Length].TrimSpaces()) is not { } v) return null;
            return v * factor(reference, fontSize);
        }
        return ParseDouble(s);
    }

    /// A plain number, or a percentage as a fraction ("50%" → 0.5).
    public static double? Number(string? text)
    {
        if (text?.Trim() is not { } s) return null;
        if (s.EndsWith('%') && ParseDouble(s[..^1]) is { } v) return v / 100;
        return ParseDouble(s);
    }

    /// A <c>transform</c> attribute. Unknown or malformed functions are ignored.
    public static AffineD Transform(string? text)
    {
        if (string.IsNullOrEmpty(text)) return AffineD.Identity;
        var result = AffineD.Identity;
        var rest = text;
        while (true)
        {
            int open = rest.IndexOf('(');
            if (open < 0) break;
            int close = rest.IndexOf(')', open);
            if (close < 0) break;
            var name = rest[..open].Trim(' ', ',', '\t', '\n', '\r');
            var args = NumberScanner.Numbers(rest[(open + 1)..close]);
            var t = AffineD.Identity;
            switch (name)
            {
                case "matrix" when args.Count == 6:
                    t = new AffineD(args[0], args[1], args[2], args[3], args[4], args[5]);
                    break;
                case "translate" when args.Count > 0:
                    t = AffineD.Translation(args[0], args.Count > 1 ? args[1] : 0);
                    break;
                case "scale" when args.Count > 0:
                    t = AffineD.Scale(args[0], args.Count > 1 ? args[1] : args[0]);
                    break;
                case "rotate" when args.Count > 0:
                    {
                        double a = args[0] * Math.PI / 180;
                        t = args.Count >= 3
                            ? AffineD.Translation(args[1], args[2]).Rotated(a).Translated(-args[1], -args[2])
                            : AffineD.Rotation(a);
                        break;
                    }
                case "skewX" when args.Count > 0:
                    t = new AffineD(1, 0, Math.Tan(args[0] * Math.PI / 180), 1, 0, 0);
                    break;
                case "skewY" when args.Count > 0:
                    t = new AffineD(1, Math.Tan(args[0] * Math.PI / 180), 0, 1, 0, 0);
                    break;
            }
            // "A B" applies B first, so each new transform is prepended.
            result = t.Concat(result);
            rest = rest[(close + 1)..];
        }
        return result;
    }

    /// A <c>fill</c> or <c>stroke</c> value; null when it isn't understood (the property is then inherited).
    public static SvgPaint? Paint(string? value)
    {
        var s = value?.Trim();
        if (string.IsNullOrEmpty(s)) return null;
        if (s is "none" or "transparent") return SvgPaint.None;
        if (s == "currentColor") return SvgPaint.Current;
        if (s.StartsWith("url(", StringComparison.Ordinal))
        {
            int close = s.IndexOf(')');
            if (close < 0) return SvgPaint.None;
            var id = s[4..close].Trim('\'', '"', ' ');
            if (id.StartsWith('#')) id = id[1..];
            var fallbackText = s[(close + 1)..].TrimSpaces();
            return new SvgPaint.Reference(id, Color(fallbackText));
        }
        return Color(s.ToLowerInvariant()) is { } color ? new SvgPaint.Color(color) : null;
    }

    /// Hex, <c>rgb()</c>/<c>rgba()</c>, <c>hsl()</c>/<c>hsla()</c> and common named colours.
    public static RGBAColor? Color(string? value)
    {
        var s = value?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(s)) return null;
        if (s.StartsWith('#')) return RGBAColor.FromHex(s);
        if (s.StartsWith("rgb", StringComparison.Ordinal) || s.StartsWith("hsl", StringComparison.Ordinal))
        {
            int open = s.IndexOf('('), close = s.LastIndexOf(')');
            if (open >= 0 && close >= 0 && open < close)
            {
                var parts = s[(open + 1)..close].Split([',', ' ', '/'], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3) return null;
                static double Component(string p, double scale) =>
                    p.EndsWith('%') ? (ParseDouble(p[..^1]) ?? 0) / 100 : (ParseDouble(p) ?? 0) / scale;
                double alpha = parts.Length >= 4 ? Component(parts[3], 1) : 1;
                if (s.StartsWith("rgb", StringComparison.Ordinal))
                {
                    return new RGBAColor(Component(parts[0], 255), Component(parts[1], 255), Component(parts[2], 255), alpha);
                }
                double h = (ParseDouble(parts[0].Replace("deg", "", StringComparison.Ordinal)) ?? 0) / 360;
                return Hsl(h, Component(parts[1], 100), Component(parts[2], 100), alpha);
            }
        }
        return NamedColors.TryGetValue(s, out var hex) ? RGBAColor.FromHex(hex) : null;
    }

    static RGBAColor Hsl(double h, double s, double l, double a)
    {
        static double Hue(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + (q - p) * 6 * t;
            if (t < 1.0 / 2) return q;
            if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
            return p;
        }
        if (s == 0) return RGBAColor.FromWhite(l, a);
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        double p = 2 * l - q;
        return new RGBAColor(Hue(p, q, h + 1.0 / 3), Hue(p, q, h), Hue(p, q, h - 1.0 / 3), a);
    }

    /// A decimal number written in full (<c>12</c>, <c>-0.5</c>, <c>.5</c>, <c>5.</c>, <c>1e-3</c>), with no
    /// surrounding whitespace. Infinities, NaN and hexadecimal forms are rejected so odd files can't
    /// produce non-finite geometry.
    public static double? ParseDouble(string s)
    {
        int i = 0, n = s.Length;
        if (i < n && s[i] is '+' or '-') i++;
        int digits = 0;
        while (i < n && char.IsAsciiDigit(s[i])) { i++; digits++; }
        if (i < n && s[i] == '.')
        {
            i++;
            while (i < n && char.IsAsciiDigit(s[i])) { i++; digits++; }
        }
        if (digits == 0) return null;
        if (i < n && s[i] is 'e' or 'E')
        {
            i++;
            if (i < n && s[i] is '+' or '-') i++;
            int exponentDigits = 0;
            while (i < n && char.IsAsciiDigit(s[i])) { i++; exponentDigits++; }
            if (exponentDigits == 0) return null;
        }
        if (i != n) return null;
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;
    }

    public static readonly IReadOnlyDictionary<string, string> NamedColors = new Dictionary<string, string>
    {
        ["black"] = "000000", ["white"] = "ffffff", ["red"] = "ff0000", ["green"] = "008000", ["blue"] = "0000ff",
        ["yellow"] = "ffff00", ["cyan"] = "00ffff", ["aqua"] = "00ffff", ["magenta"] = "ff00ff", ["fuchsia"] = "ff00ff",
        ["gray"] = "808080", ["grey"] = "808080", ["silver"] = "c0c0c0", ["maroon"] = "800000", ["olive"] = "808000",
        ["lime"] = "00ff00", ["teal"] = "008080", ["navy"] = "000080", ["purple"] = "800080", ["orange"] = "ffa500",
        ["pink"] = "ffc0cb", ["brown"] = "a52a2a", ["gold"] = "ffd700", ["indigo"] = "4b0082", ["violet"] = "ee82ee",
        ["coral"] = "ff7f50", ["salmon"] = "fa8072", ["tomato"] = "ff6347", ["crimson"] = "dc143c", ["khaki"] = "f0e68c",
        ["beige"] = "f5f5dc", ["ivory"] = "fffff0", ["lavender"] = "e6e6fa", ["turquoise"] = "40e0d0", ["tan"] = "d2b48c",
        ["chocolate"] = "d2691e", ["darkgray"] = "a9a9a9", ["darkgrey"] = "a9a9a9", ["lightgray"] = "d3d3d3",
        ["lightgrey"] = "d3d3d3", ["dimgray"] = "696969", ["dimgrey"] = "696969", ["darkblue"] = "00008b",
        ["darkred"] = "8b0000", ["darkgreen"] = "006400", ["lightblue"] = "add8e6", ["skyblue"] = "87ceeb",
        ["steelblue"] = "4682b4", ["royalblue"] = "4169e1", ["dodgerblue"] = "1e90ff", ["deepskyblue"] = "00bfff",
        ["orangered"] = "ff4500", ["darkorange"] = "ff8c00", ["firebrick"] = "b22222", ["forestgreen"] = "228b22",
        ["seagreen"] = "2e8b57", ["limegreen"] = "32cd32", ["yellowgreen"] = "9acd32", ["slategray"] = "708090",
        ["slategrey"] = "708090", ["whitesmoke"] = "f5f5f5", ["gainsboro"] = "dcdcdc", ["hotpink"] = "ff69b4",
        ["deeppink"] = "ff1493", ["plum"] = "dda0dd", ["orchid"] = "da70d6", ["sienna"] = "a0522d", ["peru"] = "cd853f",
        ["wheat"] = "f5deb3", ["linen"] = "faf0e6", ["snow"] = "fffafa", ["mintcream"] = "f5fffa", ["azure"] = "f0ffff",
        ["aliceblue"] = "f0f8ff", ["ghostwhite"] = "f8f8ff", ["honeydew"] = "f0fff0", ["midnightblue"] = "191970",
        ["cornflowerblue"] = "6495ed", ["cadetblue"] = "5f9ea0", ["darkslategray"] = "2f4f4f", ["goldenrod"] = "daa520",
    };
}

/// String helpers matching the Foundation calls the Mac version uses.
internal static class SvgText
{
    /// Trims spaces and tabs but not line breaks (Foundation's <c>.whitespaces</c>);
    /// <see cref="string.Trim()"/> is <c>.whitespacesAndNewlines</c>.
    public static string TrimSpaces(this string s)
    {
        int start = 0, end = s.Length;
        while (start < end && IsSpace(s[start])) start++;
        while (end > start && IsSpace(s[end - 1])) end--;
        return start == 0 && end == s.Length ? s : s[start..end];
    }

    static bool IsSpace(char c) => c == '\t' || char.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;

    /// Splits on any whitespace, dropping empty pieces.
    public static string[] SplitOnWhitespace(string s) =>
        s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
}

using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using SkiaSharp;
using HB = HarfBuzzSharp;

namespace Wheelhouse.Core;

/// Everything the text engine needs to know about one typeface, computed once per process:
/// Core Text–compatible metrics (read straight from the font's tables, so a font gives the same
/// numbers on Windows as on the Mac), and a HarfBuzz font for shaping.
///
/// Instances are cached per native typeface and never disposed, so the typeface they hold stays
/// valid for the life of the process. Everything here is safe to use from any thread.
internal sealed class FaceData
{
    static readonly ConcurrentDictionary<IntPtr, FaceData> cache = new();

    public SKTypeface Typeface { get; }
    public int UnitsPerEm { get; }

    // Metrics in ems (multiply by the point size). Ascent/descent/leading come from 'hhea', underline
    // from 'post' and x-height from 'OS/2' — exactly what CTFontGetAscent & co. return on the Mac.
    public double Ascent { get; }
    public double Descent { get; }
    public double Leading { get; }
    public double UnderlinePosition { get; }
    public double UnderlineThickness { get; }
    public double XHeight { get; }
    public double CapHeight { get; }

    /// Bitmap or layered colour glyphs (emoji fonts): these are filled but never stroked.
    public bool HasColorGlyphs { get; }

    readonly Lazy<HB.Font> harfBuzzFont;
    /// Used only for character → glyph lookups (const and thread-safe in Skia).
    readonly SKFont glyphLookup;

    /// HarfBuzz font scaled to font units (advances come back as exact design units).
    public HB.Font HarfBuzzFont => harfBuzzFont.Value;

    FaceData(SKTypeface typeface)
    {
        Typeface = typeface;
        glyphLookup = new SKFont(typeface, 12);
        int upem = typeface.UnitsPerEm;
        UnitsPerEm = upem > 0 ? upem : 1000;

        // Fallback values from Skia, used when a table is missing or empty.
        using var probe = new SKFont(typeface, 1000) { Hinting = SKFontHinting.None, LinearMetrics = true, Subpixel = true };
        var m = probe.Metrics;
        double skAscent = -m.Ascent / 1000, skDescent = m.Descent / 1000, skLeading = m.Leading / 1000;
        double skUnderlinePos = -(m.UnderlinePosition ?? 0.1f * 1000) / 1000;
        double skUnderlineThick = (m.UnderlineThickness ?? 0.05f * 1000) / 1000;
        double skXHeight = m.XHeight / 1000, skCapHeight = m.CapHeight / 1000;

        double em = UnitsPerEm;
        var hhea = Table(typeface, "hhea");
        if (hhea is { Length: >= 10 } && (BinaryPrimitives.ReadInt16BigEndian(hhea.AsSpan(4)) != 0 ||
                                           BinaryPrimitives.ReadInt16BigEndian(hhea.AsSpan(6)) != 0))
        {
            Ascent = BinaryPrimitives.ReadInt16BigEndian(hhea.AsSpan(4)) / em;
            Descent = -BinaryPrimitives.ReadInt16BigEndian(hhea.AsSpan(6)) / em;
            Leading = Math.Max(0, BinaryPrimitives.ReadInt16BigEndian(hhea.AsSpan(8)) / em);
        }
        else
        {
            Ascent = skAscent; Descent = skDescent; Leading = Math.Max(0, skLeading);
        }

        var post = Table(typeface, "post");
        if (post is { Length: >= 12 } && BinaryPrimitives.ReadInt16BigEndian(post.AsSpan(10)) > 0)
        {
            UnderlinePosition = BinaryPrimitives.ReadInt16BigEndian(post.AsSpan(8)) / em;
            UnderlineThickness = BinaryPrimitives.ReadInt16BigEndian(post.AsSpan(10)) / em;
        }
        else
        {
            UnderlinePosition = skUnderlinePos; UnderlineThickness = skUnderlineThick;
        }

        var os2 = Table(typeface, "OS/2");
        double xHeight = 0, capHeight = 0;
        if (os2 is { Length: >= 90 } && BinaryPrimitives.ReadUInt16BigEndian(os2) >= 2)
        {
            xHeight = BinaryPrimitives.ReadInt16BigEndian(os2.AsSpan(86)) / em;
            capHeight = BinaryPrimitives.ReadInt16BigEndian(os2.AsSpan(88)) / em;
        }
        XHeight = xHeight > 0 ? xHeight : skXHeight;
        CapHeight = capHeight > 0 ? capHeight : skCapHeight;

        HasColorGlyphs = HasTable(typeface, "sbix") || HasTable(typeface, "CBDT") || HasTable(typeface, "COLR") ||
                         HasTable(typeface, "SVG ");

        harfBuzzFont = new Lazy<HB.Font>(() => CreateHarfBuzzFont(typeface, UnitsPerEm), LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// The shared data for a typeface (created on first use).
    public static FaceData For(SKTypeface typeface) => cache.GetOrAdd(typeface.Handle, _ => new FaceData(typeface));

    /// Glyph for a code point, or 0 when the font doesn't cover it.
    public ushort Glyph(int codepoint) => glyphLookup.GetGlyph(codepoint);

    public bool Covers(int codepoint) => glyphLookup.GetGlyph(codepoint) != 0;

    /// Ascent, descent and leading rounded to whole points at a size, as Core Text's framesetter
    /// uses them to space lines.
    public (double Ascent, double Descent, double Leading) RoundedLineMetrics(double size) =>
        (Math.Round(Ascent * size, MidpointRounding.AwayFromZero),
         Math.Round(Descent * size, MidpointRounding.AwayFromZero),
         Math.Round(Leading * size, MidpointRounding.AwayFromZero));

    // MARK: - OpenType tables

    static uint Tag(string tag) =>
        (uint)tag[0] << 24 | (uint)tag[1] << 16 | (uint)tag[2] << 8 | tag[3];

    internal static byte[]? Table(SKTypeface typeface, string tag) =>
        typeface.TryGetTableData(Tag(tag), out var data) && data is { Length: > 0 } ? data : null;

    static bool HasTable(SKTypeface typeface, string tag) => typeface.GetTableSize(Tag(tag)) > 0;

    /// The PostScript name stored in the font's 'name' table (ID 6), for typefaces where the
    /// platform doesn't report one.
    internal static string? PostScriptNameFromTable(SKTypeface typeface)
    {
        var name = Table(typeface, "name");
        if (name is not { Length: >= 6 }) return null;
        var span = name.AsSpan();
        int count = BinaryPrimitives.ReadUInt16BigEndian(span[2..]);
        int storage = BinaryPrimitives.ReadUInt16BigEndian(span[4..]);
        string? macRoman = null;
        for (int i = 0; i < count; i++)
        {
            int rec = 6 + i * 12;
            if (rec + 12 > span.Length) break;
            int platform = BinaryPrimitives.ReadUInt16BigEndian(span[rec..]);
            int nameId = BinaryPrimitives.ReadUInt16BigEndian(span[(rec + 6)..]);
            int length = BinaryPrimitives.ReadUInt16BigEndian(span[(rec + 8)..]);
            int offset = BinaryPrimitives.ReadUInt16BigEndian(span[(rec + 10)..]);
            if (nameId != 6 || storage + offset + length > span.Length) continue;
            var bytes = span.Slice(storage + offset, length);
            if (platform is 0 or 3) return Encoding.BigEndianUnicode.GetString(bytes).Trim();
            if (platform == 1) macRoman ??= Encoding.Latin1.GetString(bytes).Trim();
        }
        return string.IsNullOrEmpty(macRoman) ? null : macRoman;
    }

    // MARK: - HarfBuzz

    /// A HarfBuzz font that reads tables on demand through Skia (no need to load whole font files,
    /// which matters for 100 MB+ emoji and CJK fonts), scaled so positions are in font units.
    static HB.Font CreateHarfBuzzFont(SKTypeface typeface, int unitsPerEm)
    {
        var face = new HB.Face((_, tag) =>
        {
            if (!typeface.TryGetTableData(tag, out var data) || data is not { Length: > 0 }) return null!;
            unsafe
            {
                var ptr = (IntPtr)NativeMemory.Alloc((nuint)data.Length);
                Marshal.Copy(data, 0, ptr, data.Length);
                return new HB.Blob(ptr, data.Length, HB.MemoryMode.ReadOnly, () => NativeMemory.Free((void*)ptr));
            }
        })
        {
            UnitsPerEm = unitsPerEm,
            GlyphCount = typeface.GlyphCount,
        };
        face.MakeImmutable();
        var font = new HB.Font(face);
        font.SetFunctionsOpenType();
        font.SetScale(unitsPerEm, unitsPerEm);
        if (typeface.VariationDesignPositionCount > 0)
        {
            var coords = typeface.VariationDesignPosition;
            var variations = new HB.Variation[coords.Length];
            for (int i = 0; i < coords.Length; i++)
                variations[i] = new HB.Variation { Tag = coords[i].Axis, Value = coords[i].Value };
            font.SetVariations(variations);
        }
        return font;
    }
}

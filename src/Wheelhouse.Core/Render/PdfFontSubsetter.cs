using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Wheelhouse.Core;

/// Shrinks the TrueType fonts embedded in a PDF written by SkiaSharp to the glyphs it uses.
///
/// SkiaSharp's PDF backend is built without a font subsetter, so it embeds whole font files
/// (hundreds of KB for Arial, tens of MB for CJK fonts) although it already names them as subsets
/// ("AAAAAA+Arial-BoldMT") and lists the glyphs it uses in each font's /W array. This pass runs
/// HarfBuzz's subsetter (part of the native HarfBuzz library SkiaSharp ships) on each FontFile2,
/// keeping glyph IDs unchanged (the fonts are CIDFontType2 with an identity CID→GID map), and
/// rewrites the file's cross-reference table. Anything unexpected leaves the PDF untouched.
internal static partial class PdfFontSubsetter
{
    public static byte[] Subset(byte[] pdf)
    {
        try
        {
            return SubsetCore(pdf) ?? pdf;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or InvalidDataException or FormatException
                                       or ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            return pdf;
        }
    }

    sealed class PdfObject
    {
        public required int Number { get; init; }
        public required int Start { get; init; }
        public required int End { get; init; }
        /// Text of the dictionary (or the whole body for objects without a stream).
        public required string Dictionary { get; init; }
        public int StreamStart { get; init; } = -1;
        public int StreamLength { get; init; }
        public byte[]? Replacement { get; set; }
    }

    [GeneratedRegex(@"\G\s*(\d+) 0 obj\s")]
    private static partial Regex ObjectHeader();
    [GeneratedRegex(@"/Length (\d+)")]
    private static partial Regex LengthEntry();
    [GeneratedRegex(@"/FontFile2 (\d+) 0 R")]
    private static partial Regex FontFile2();
    [GeneratedRegex(@"/FontDescriptor (\d+) 0 R")]
    private static partial Regex FontDescriptor();
    [GeneratedRegex(@"/W \[")]
    private static partial Regex WidthsStart();
    [GeneratedRegex(@"/Size (\d+)")]
    private static partial Regex TrailerSize();

    static byte[]? SubsetCore(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        var objects = new List<PdfObject>();
        int firstObject = text.IndexOf(" 0 obj", StringComparison.Ordinal);
        if (firstObject < 0) return null;
        int pos = text.LastIndexOf('\n', firstObject) + 1;
        int headerEnd = pos;
        while (true)
        {
            var header = ObjectHeader().Match(text, pos);
            if (!header.Success) break;
            int number = int.Parse(header.Groups[1].Value, CultureInfo.InvariantCulture);
            int bodyStart = header.Index + header.Length;
            int endObj = text.IndexOf("endobj", bodyStart, StringComparison.Ordinal);
            int stream = text.IndexOf("stream", bodyStart, StringComparison.Ordinal);
            if (endObj < 0) return null;
            if (stream >= 0 && stream < endObj && text.AsSpan(bodyStart, stream - bodyStart).TrimEnd().EndsWith(">>"))
            {
                var dictionary = text[bodyStart..stream];
                var length = LengthEntry().Match(dictionary);
                if (!length.Success) return null;
                int dataStart = stream + "stream".Length;
                if (text[dataStart] == '\r') dataStart++;
                if (text[dataStart] != '\n') return null;
                dataStart++;
                int dataLength = int.Parse(length.Groups[1].Value, CultureInfo.InvariantCulture);
                int afterData = dataStart + dataLength;
                int end = text.IndexOf("endobj", afterData, StringComparison.Ordinal);
                if (end < 0 || text.IndexOf("endstream", afterData, StringComparison.Ordinal) is var es && (es < 0 || es > end)) return null;
                end += "endobj".Length;
                if (end < text.Length && text[end] == '\n') end++;
                objects.Add(new PdfObject { Number = number, Start = header.Index, End = end, Dictionary = dictionary, StreamStart = dataStart, StreamLength = dataLength });
                pos = end;
            }
            else
            {
                int end = endObj + "endobj".Length;
                if (end < text.Length && text[end] == '\n') end++;
                objects.Add(new PdfObject { Number = number, Start = header.Index, End = end, Dictionary = text[bodyStart..endObj] });
                pos = end;
            }
        }
        int trailerStart = text.IndexOf("trailer", pos, StringComparison.Ordinal);
        int trailerDictStart = trailerStart < 0 ? -1 : text.IndexOf("<<", trailerStart, StringComparison.Ordinal);
        int startXref = text.IndexOf("startxref", Math.Max(trailerStart, 0), StringComparison.Ordinal);
        if (trailerStart < 0 || trailerDictStart < 0 || startXref < 0) return null;
        var trailer = text[trailerDictStart..startXref].TrimEnd();
        var sizeMatch = TrailerSize().Match(trailer);
        if (!sizeMatch.Success) return null;
        int size = int.Parse(sizeMatch.Groups[1].Value, CultureInfo.InvariantCulture);

        var byNumber = objects.ToDictionary(o => o.Number);
        bool changed = false;
        foreach (var cidFont in objects.Where(o => o.Dictionary.Contains("/CIDFontType2", StringComparison.Ordinal) &&
                                                   o.Dictionary.Contains("/CIDToGIDMap /Identity", StringComparison.Ordinal)))
        {
            var descriptorRef = FontDescriptor().Match(cidFont.Dictionary);
            if (!descriptorRef.Success || !byNumber.TryGetValue(int.Parse(descriptorRef.Groups[1].Value, CultureInfo.InvariantCulture), out var descriptor))
                continue;
            var fileRef = FontFile2().Match(descriptor.Dictionary);
            if (!fileRef.Success || !byNumber.TryGetValue(int.Parse(fileRef.Groups[1].Value, CultureInfo.InvariantCulture), out var file) ||
                file.StreamStart < 0 || file.Replacement is not null)
                continue;
            var glyphs = UsedGlyphs(cidFont.Dictionary);
            if (glyphs is null) continue;
            var fontData = Inflate(pdf, file);
            if (fontData is null) continue;
            var subset = SubsetFont(fontData, glyphs);
            if (subset is null || subset.Length >= fontData.Length) continue;
            file.Replacement = FontStream(file.Number, subset);
            changed = true;
        }
        if (!changed) return null;

        // Write the objects back in their original order with a fresh cross-reference table.
        using var output = new MemoryStream(pdf.Length);
        output.Write(pdf, 0, headerEnd);
        var offsets = new long[size];
        foreach (var obj in objects)
        {
            if (obj.Number < size) offsets[obj.Number] = output.Position;
            if (obj.Replacement is { } replacement) output.Write(replacement);
            else output.Write(pdf, obj.Start, obj.End - obj.Start);
        }
        long xref = output.Position;
        var tail = new StringBuilder();
        tail.Append("xref\n0 ").Append(size.ToString(CultureInfo.InvariantCulture)).Append('\n');
        tail.Append("0000000000 65535 f \n");
        for (int i = 1; i < size; i++)
        {
            tail.Append(offsets[i] > 0 ? offsets[i].ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n" : "0000000000 65535 f \n");
        }
        tail.Append("trailer\n").Append(trailer).Append("\nstartxref\n").Append(xref.ToString(CultureInfo.InvariantCulture)).Append("\n%%EOF");
        output.Write(Encoding.Latin1.GetBytes(tail.ToString()));
        return output.ToArray();
    }

    /// Glyph IDs listed in a CID font's /W array (c [w1 w2 …] and c1 c2 w entries).
    static SortedSet<uint>? UsedGlyphs(string dictionary)
    {
        var start = WidthsStart().Match(dictionary);
        if (!start.Success) return null;
        var glyphs = new SortedSet<uint> { 0 };
        var tokens = new List<string>();
        int depth = 1, i = start.Index + start.Length;
        var token = new StringBuilder();
        void Flush() { if (token.Length > 0) { tokens.Add(token.ToString()); token.Clear(); } }
        for (; i < dictionary.Length && depth > 0; i++)
        {
            char c = dictionary[i];
            if (c == '[') { Flush(); tokens.Add("["); depth++; }
            else if (c == ']') { Flush(); depth--; if (depth > 0) tokens.Add("]"); }
            else if (char.IsWhiteSpace(c)) Flush();
            else token.Append(c);
        }
        if (depth != 0) return null;
        for (int t = 0; t < tokens.Count;)
        {
            uint first = (uint)double.Parse(tokens[t], CultureInfo.InvariantCulture);
            if (t + 1 < tokens.Count && tokens[t + 1] == "[")
            {
                int k = t + 2;
                uint gid = first;
                while (k < tokens.Count && tokens[k] != "]") { glyphs.Add(gid++); k++; }
                t = k + 1;
            }
            else
            {
                uint last = (uint)double.Parse(tokens[t + 1], CultureInfo.InvariantCulture);
                if (last < first || last - first > 65535) return null;
                for (uint gid = first; gid <= last; gid++) glyphs.Add(gid);
                t += 3;
            }
        }
        return glyphs;
    }

    static byte[]? Inflate(byte[] pdf, PdfObject stream)
    {
        if (!stream.Dictionary.Contains("/FlateDecode", StringComparison.Ordinal)) return null;
        using var input = new MemoryStream(pdf, stream.StreamStart, stream.StreamLength);
        using var z = new ZLibStream(input, CompressionMode.Decompress);
        using var result = new MemoryStream();
        z.CopyTo(result);
        return result.ToArray();
    }

    static byte[] FontStream(int number, byte[] font)
    {
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true)) z.Write(font);
        var head = Encoding.Latin1.GetBytes(string.Create(CultureInfo.InvariantCulture,
            $"{number} 0 obj\n<</Length1 {font.Length}\n/Filter /FlateDecode\n/Length {compressed.Length}>> stream\n"));
        var tail = Encoding.Latin1.GetBytes("\nendstream\nendobj\n");
        return [.. head, .. compressed.ToArray(), .. tail];
    }

    // MARK: - HarfBuzz subsetter

    const string HarfBuzz = "libHarfBuzzSharp";
    const uint RetainGlyphIds = 0x2;   // HB_SUBSET_FLAGS_RETAIN_GIDS
    const int MemoryModeReadOnly = 1;  // HB_MEMORY_MODE_READONLY

    [LibraryImport(HarfBuzz)] private static partial IntPtr hb_blob_create(IntPtr data, uint length, int mode, IntPtr userData, IntPtr destroy);
    [LibraryImport(HarfBuzz)] private static partial void hb_blob_destroy(IntPtr blob);
    [LibraryImport(HarfBuzz)] private static partial IntPtr hb_blob_get_data(IntPtr blob, out uint length);
    [LibraryImport(HarfBuzz)] private static partial IntPtr hb_face_create(IntPtr blob, uint index);
    [LibraryImport(HarfBuzz)] private static partial void hb_face_destroy(IntPtr face);
    [LibraryImport(HarfBuzz)] private static partial IntPtr hb_face_reference_blob(IntPtr face);
    [LibraryImport(HarfBuzz)] private static partial IntPtr hb_subset_input_create_or_fail();
    [LibraryImport(HarfBuzz)] private static partial void hb_subset_input_destroy(IntPtr input);
    [LibraryImport(HarfBuzz)] private static partial IntPtr hb_subset_input_glyph_set(IntPtr input);
    [LibraryImport(HarfBuzz)] private static partial void hb_subset_input_set_flags(IntPtr input, uint flags);
    [LibraryImport(HarfBuzz)] private static partial void hb_set_add(IntPtr set, uint codepoint);
    [LibraryImport(HarfBuzz)] private static partial IntPtr hb_subset_or_fail(IntPtr face, IntPtr input);

    /// The font reduced to <paramref name="glyphs"/> (plus the glyphs they are composed of), glyph
    /// IDs unchanged. Null if HarfBuzz can't subset it.
    static unsafe byte[]? SubsetFont(byte[] font, IEnumerable<uint> glyphs)
    {
        fixed (byte* data = font)
        {
            IntPtr blob = hb_blob_create((IntPtr)data, (uint)font.Length, MemoryModeReadOnly, IntPtr.Zero, IntPtr.Zero);
            IntPtr face = hb_face_create(blob, 0);
            IntPtr input = hb_subset_input_create_or_fail();
            IntPtr subset = IntPtr.Zero, result = IntPtr.Zero;
            try
            {
                if (input == IntPtr.Zero) return null;
                hb_subset_input_set_flags(input, RetainGlyphIds);
                var set = hb_subset_input_glyph_set(input);
                foreach (var gid in glyphs) hb_set_add(set, gid);
                subset = hb_subset_or_fail(face, input);
                if (subset == IntPtr.Zero) return null;
                result = hb_face_reference_blob(subset);
                var bytes = hb_blob_get_data(result, out uint length);
                if (bytes == IntPtr.Zero || length == 0) return null;
                var copy = new byte[length];
                Marshal.Copy(bytes, copy, 0, (int)length);
                return copy;
            }
            finally
            {
                if (result != IntPtr.Zero) hb_blob_destroy(result);
                if (subset != IntPtr.Zero) hb_face_destroy(subset);
                if (input != IntPtr.Zero) hb_subset_input_destroy(input);
                hb_face_destroy(face);
                hb_blob_destroy(blob);
            }
        }
    }
}

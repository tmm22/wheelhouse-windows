using System.Globalization;

namespace Wheelhouse.Core;

/// Character classes the text engine needs: paragraph separators, breaking whitespace, line-break
/// opportunities (a compact subset of UAX #14 matching what Core Text does for everyday text) and a
/// simplified Unicode bidirectional algorithm (UAX #9 without explicit embeddings or bracket pairs).
internal static class TextUnicode
{
    // MARK: - Separators and whitespace

    /// Characters that end a paragraph or line: \n, \r (and \r\n), NEL, LINE SEPARATOR, PARAGRAPH SEPARATOR.
    public static bool IsLineSeparator(char c) => c is '\n' or '\r' or '\u0085' or '\u2028' or '\u2029';

    /// Whitespace that can end a line and hangs past the right margin (not no-break spaces).
    public static bool IsBreakingSpace(int c) =>
        c is ' ' or '\t' or 0x1680 or (>= 0x2000 and <= 0x2006) or (>= 0x2008 and <= 0x200A) or 0x205F or 0x3000;

    public static int CodePointAt(string s, int i) =>
        char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])
            ? char.ConvertToUtf32(s[i], s[i + 1])
            : s[i];

    /// Default-ignorable code points that don't need a glyph of their own (joiners, variation selectors, tags).
    public static bool IsIgnorableForCoverage(int c) =>
        c is 0x200C or 0x200D or (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0020 and <= 0xE007F) or (>= 0xE0100 and <= 0xE01EF);

    /// Code points normally shown as colour emoji.
    public static bool IsEmoji(int c) => c is (>= 0x1F000 and <= 0x1FAFF) or (>= 0x1FC00 and <= 0x1FFFD);

    // MARK: - Line breaking

    /// Break opportunities in s[start..end): result[k] is true when a line may start at start + k.
    /// Breaks are allowed after spaces, after hyphens, dashes and slashes, after zero-width spaces,
    /// and between ideographs (CJK) or emoji — but never before closing punctuation or small kana,
    /// nor after opening punctuation.
    public static bool[] BreakOpportunities(string s, int start, int end)
    {
        int n = end - start;
        var result = new bool[n + 1];
        result[n] = true;
        int prevPrev = -1, prev = -1;
        for (int k = 0; k < n; k++)
        {
            int i = start + k;
            if (char.IsLowSurrogate(s[i]) && k > 0 && char.IsHighSurrogate(s[i - 1])) continue;
            int cur = CodePointAt(s, i);
            if (prev >= 0) result[k] = CanBreakBetween(prevPrev, prev, cur);
            prevPrev = prev;
            prev = cur;
        }
        return result;
    }

    static bool CanBreakBetween(int before, int prev, int cur)
    {
        if (IsBreakingSpace(cur)) return false;           // spaces stay with the preceding text
        if (IsBreakingSpace(prev)) return true;
        if (prev == 0x200B) return true;                  // zero-width space
        if (NoBreakBefore(cur) || NoBreakAfter(prev)) return false;
        if (prev is '-' or 0x2010 or 0x2012 or 0x2013 or 0x2014 or 0x2015 or '/' or 0x00AD)
            return before >= 0 && !IsBreakingSpace(before) && prev != cur;
        if (cur is 0x2014 or 0x2015) return true;         // em dash: break before as well
        return IsIdeographic(prev) || IsIdeographic(cur);
    }

    /// Ideographs, kana, hangul and emoji: lines may break between any two of them.
    static bool IsIdeographic(int c) =>
        c is (>= 0x2E80 and <= 0x2FFF) or (>= 0x3040 and <= 0x31FF) or (>= 0x3400 and <= 0x4DBF) or
             (>= 0x4E00 and <= 0x9FFF) or (>= 0xA000 and <= 0xA4CF) or (>= 0xAC00 and <= 0xD7AF) or
             (>= 0xF900 and <= 0xFAFF) or (>= 0xFF01 and <= 0xFF60) or (>= 0x20000 and <= 0x3FFFF) || IsEmoji(c);

    /// Closing punctuation, separators and small kana (UAX #14 CL, CP, IS, EX, NS).
    static bool NoBreakBefore(int c) => c switch
    {
        ')' or ']' or '}' or ',' or '.' or ':' or ';' or '!' or '?' => true,
        0x2019 or 0x201D or 0x00BB or 0x203A or 0x2026 => true,
        0x3001 or 0x3002 or 0x3005 or 0x303B or 0x30FB or 0x30FC or 0x309B or 0x309C or 0x309D or 0x309E or 0x30FD or 0x30FE => true,
        0x3009 or 0x300B or 0x300D or 0x300F or 0x3011 or 0x3015 or 0x3017 or 0x3019 or 0x301B or 0x301E or 0x301F => true,
        0xFF09 or 0xFF0C or 0xFF0E or 0xFF1A or 0xFF1B or 0xFF1F or 0xFF01 or 0xFF3D or 0xFF5D or 0xFF60 or 0xFF61 or 0xFF63 or 0xFF64 => true,
        0x3041 or 0x3043 or 0x3045 or 0x3047 or 0x3049 or 0x3063 or 0x3083 or 0x3085 or 0x3087 or 0x308E or 0x3095 or 0x3096 => true,
        0x30A1 or 0x30A3 or 0x30A5 or 0x30A7 or 0x30A9 or 0x30C3 or 0x30E3 or 0x30E5 or 0x30E7 or 0x30EE or 0x30F5 or 0x30F6 => true,
        >= 0x31F0 and <= 0x31FF => true,
        _ => false,
    };

    /// Opening punctuation (UAX #14 OP).
    static bool NoBreakAfter(int c) => c switch
    {
        '(' or '[' or '{' or 0x2018 or 0x201C or 0x00AB or 0x2039 => true,
        0x3008 or 0x300A or 0x300C or 0x300E or 0x3010 or 0x3014 or 0x3016 or 0x3018 or 0x301A or 0x301D => true,
        0xFF08 or 0xFF3B or 0xFF5B or 0xFF5F or 0xFF62 => true,
        _ => false,
    };

    // MARK: - Bidi

    enum BidiClass : byte { L, R, EN, AN, ES, ET, CS, NSM, WS, ON }

    static BidiClass Classify(int cp)
    {
        switch (cp)
        {
            case 0x200E: return BidiClass.L;
            case 0x200F or 0x061C: return BidiClass.R;
            case >= '0' and <= '9': return BidiClass.EN;
            case '+' or '-' or 0x2212: return BidiClass.ES;
            case ',' or '.' or ':' or '/' or 0x00A0 or 0x060C: return BidiClass.CS;
            case '#' or '$' or '%' or 0x00B0 or 0x00B1 or 0x2030 or 0x2031 or (>= 0x00A2 and <= 0x00A5) or (>= 0x20A0 and <= 0x20CF):
                return BidiClass.ET;
            case (>= 0x0660 and <= 0x0669) or 0x066B or 0x066C: return BidiClass.AN;
            case >= 0x06F0 and <= 0x06F9: return BidiClass.EN;
            case '\t': return BidiClass.WS;
        }
        var category = CharUnicodeInfo.GetUnicodeCategory(cp);
        switch (category)
        {
            case UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format:
                return BidiClass.NSM;
            case UnicodeCategory.SpaceSeparator:
                return BidiClass.WS;
        }
        if (IsRightToLeftBlock(cp)) return BidiClass.R;
        return category switch
        {
            UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter or
            UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.SpacingCombiningMark or
            UnicodeCategory.LetterNumber => BidiClass.L,
            UnicodeCategory.DecimalDigitNumber => BidiClass.EN,
            _ => BidiClass.ON,
        };
    }

    static bool IsRightToLeftBlock(int cp) =>
        cp is (>= 0x0590 and <= 0x08FF) or (>= 0xFB1D and <= 0xFDFF) or (>= 0xFE70 and <= 0xFEFF) or
              (>= 0x10800 and <= 0x10FFF) or (>= 0x1E800 and <= 0x1EFFF);

    /// Embedding levels for one paragraph s[start..end) (one per UTF-16 unit) and the paragraph level
    /// (0 = left-to-right, 1 = right-to-left, from the first strong character, like Core Text's
    /// natural writing direction). Returns null when everything is left-to-right (the common case).
    public static byte[]? BidiLevels(string s, int start, int end, out byte paragraphLevel)
    {
        int n = end - start;
        var types = new BidiClass[n];
        bool anyRtl = false;
        paragraphLevel = 0;
        bool foundStrong = false;
        for (int k = 0; k < n; k++)
        {
            int i = start + k;
            if (char.IsLowSurrogate(s[i]) && k > 0 && char.IsHighSurrogate(s[i - 1])) { types[k] = types[k - 1]; continue; }
            var t = Classify(CodePointAt(s, i));
            types[k] = t;
            if (t is BidiClass.R or BidiClass.AN) anyRtl = true;
            if (!foundStrong && t is BidiClass.L or BidiClass.R)
            {
                foundStrong = true;
                paragraphLevel = (byte)(t == BidiClass.R ? 1 : 0);
            }
        }
        if (!anyRtl) return null;

        var sos = paragraphLevel == 1 ? BidiClass.R : BidiClass.L;
        // W1: non-spacing marks take the type of the preceding character.
        for (int k = 0; k < n; k++)
            if (types[k] == BidiClass.NSM) types[k] = k == 0 ? sos : types[k - 1];
        // W4: a single separator between two numbers of the same kind joins them.
        for (int k = 1; k + 1 < n; k++)
        {
            var (a, t, b) = (types[k - 1], types[k], types[k + 1]);
            if (t == BidiClass.ES && a == BidiClass.EN && b == BidiClass.EN) types[k] = BidiClass.EN;
            else if (t == BidiClass.CS && a == b && a is BidiClass.EN or BidiClass.AN) types[k] = a;
        }
        // W5: terminators (%, $, °…) next to European numbers become numbers.
        for (int k = 0; k < n; k++)
        {
            if (types[k] != BidiClass.ET) continue;
            int e = k;
            while (e < n && types[e] == BidiClass.ET) e++;
            bool adjacent = (k > 0 && types[k - 1] == BidiClass.EN) || (e < n && types[e] == BidiClass.EN);
            for (int j = k; j < e; j++) types[j] = adjacent ? BidiClass.EN : BidiClass.ON;
            k = e - 1;
        }
        // W6 + W7: other separators are neutral; numbers after left-to-right text are left-to-right.
        var lastStrong = sos;
        for (int k = 0; k < n; k++)
        {
            var t = types[k];
            if (t is BidiClass.ES or BidiClass.ET or BidiClass.CS) types[k] = BidiClass.ON;
            else if (t is BidiClass.L or BidiClass.R) lastStrong = t;
            else if (t == BidiClass.EN && lastStrong == BidiClass.L) types[k] = BidiClass.L;
        }
        // N1/N2: neutrals between text of the same direction take it; otherwise the paragraph's.
        for (int k = 0; k < n; k++)
        {
            if (types[k] is not (BidiClass.WS or BidiClass.ON)) continue;
            int e = k;
            while (e < n && types[e] is BidiClass.WS or BidiClass.ON) e++;
            var before = k == 0 ? sos : Strength(types[k - 1]);
            var after = e == n ? sos : Strength(types[e]);
            var resolved = before == after ? before : sos;
            for (int j = k; j < e; j++) types[j] = resolved;
            k = e - 1;
        }
        // I1/I2: implicit levels.
        var levels = new byte[n];
        for (int k = 0; k < n; k++)
        {
            var t = types[k];
            levels[k] = paragraphLevel == 0
                ? (byte)(t switch { BidiClass.R => 1, BidiClass.EN or BidiClass.AN => 2, _ => 0 })
                : (byte)(t == BidiClass.R ? 1 : 2);
        }
        return levels;
    }

    /// Numbers count as right-to-left when resolving neutrals (rule N1).
    static BidiClass Strength(BidiClass t) => t == BidiClass.L ? BidiClass.L : BidiClass.R;

    /// Visual order of runs with the given levels (rule L2), as indices into the logical order.
    public static int[] VisualOrder(IReadOnlyList<byte> runLevels)
    {
        int count = runLevels.Count;
        var order = new int[count];
        for (int i = 0; i < count; i++) order[i] = i;
        if (count < 2) return order;
        byte max = 0, minOdd = byte.MaxValue;
        foreach (var level in runLevels)
        {
            max = Math.Max(max, level);
            if ((level & 1) == 1) minOdd = Math.Min(minOdd, level);
        }
        if (minOdd == byte.MaxValue) return order;
        for (int level = max; level >= minOdd; level--)
        {
            for (int i = 0; i < count;)
            {
                if (runLevels[order[i]] < level) { i++; continue; }
                int j = i;
                while (j < count && runLevels[order[j]] >= level) j++;
                Array.Reverse(order, i, j - i);
                i = j;
            }
        }
        return order;
    }
}

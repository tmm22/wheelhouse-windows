using System.Collections.Concurrent;
using SkiaSharp;

namespace Wheelhouse.Core;

/// One installed face (e.g. "Arial Bold Italic"), as the font picker lists it.
/// <paramref name="Weight"/> is a CSS weight (100…900), <paramref name="Width"/> Skia's width class
/// (1 = ultra-condensed … 5 = normal … 9 = ultra-expanded).
public sealed record InstalledFontFace(string Family, string PostScriptName, string StyleName, int Weight, bool IsItalic, int Width);

/// An installed font family and its faces, lightest/upright first.
public sealed record InstalledFontFamily(string Name, IReadOnlyList<InstalledFontFace> Faces);

/// Finds installed fonts (Windows: DirectWrite through SkiaSharp's font manager; macOS: Core Text).
///
/// Resolution follows the Mac version: the exact face by PostScript name, else the closest face of the
/// element's family, else a substitute. Documents made on a Mac name Mac fonts, so families that
/// aren't installed are mapped to their nearest equivalents (Helvetica Neue → Arial, Menlo → Consolas,
/// New York → Georgia…), keeping the weight and slant the PostScript name asks for. CSS generic names
/// (sans-serif, serif, monospace, cursive, fantasy, system-ui…) map to installed families on
/// whichever OS is running.
///
/// Everything is cached per process and safe to call from any thread. Typefaces returned here are
/// shared: never dispose them. Call <see cref="Refresh"/> after fonts are installed or removed.
public static class FontResolver
{
    /// Last-resort family (the Mac default; mapped to Arial / Segoe UI where it isn't installed).
    const string DefaultFamily = TextContent.DefaultFontFamily;

    // MARK: - Element fonts

    /// The font for a text element: its exact face if installed, else the closest face of its family,
    /// else a sensible substitute (Mac families such as Helvetica Neue map to Windows equivalents).
    /// The caller owns (and disposes) the returned SKFont; its typeface is shared.
    public static SKFont Font(TextContent content, double? size = null) =>
        MakeFont(Typeface(content), size ?? content.FontSize);

    /// An SKFont configured the way the text engine lays out and draws text: unhinted outlines at
    /// fractional positions, like Core Text, with greyscale antialiasing.
    public static SKFont MakeFont(SKTypeface typeface, double size) =>
        new(typeface, (float)Math.Max(0, size))
        {
            Hinting = SKFontHinting.None,
            Subpixel = true,
            LinearMetrics = true,
            BaselineSnap = false,
            Edging = SKFontEdging.Antialias,
        };

    /// The typeface <see cref="Font"/> would use. Shared; do not dispose.
    public static SKTypeface Typeface(TextContent content)
    {
        var catalog = Catalog.Current;
        var key = content.PostScriptName + "\u0001" + content.FontFamily;
        return catalog.Resolved.GetOrAdd(key, _ => Resolve(catalog, content.PostScriptName, content.FontFamily));
    }

    static SKTypeface Resolve(Catalog catalog, string postScriptName, string family)
    {
        // 1. The exact face. Look in the element's own family first (cheap), then everywhere.
        if (!string.IsNullOrEmpty(postScriptName))
        {
            // The element's family, then the family the PostScript name spells ("TimesNewRomanPS-BoldMT"
            // → "Times New Roman"), then every installed face (built once per process).
            foreach (var candidate in new[] { catalog.CanonicalFamily(family), catalog.FamilyForPostScriptName(postScriptName) })
            {
                if (candidate is not null &&
                    catalog.FamilyInfo(candidate).Faces.FirstOrDefault(f => PostScriptEquals(f.Face.PostScriptName, postScriptName)) is { } hit)
                    return hit.Typeface;
            }
            if (catalog.TypefaceForPostScriptName(postScriptName) is { } exact) return exact;
        }

        // 2. The closest face of the family (or of its substitute), keeping the weight and slant
        //    the PostScript name asks for ("HelveticaNeue-BoldItalic" → Arial Bold Italic).
        var (weight, italic) = StyleFromPostScriptName(postScriptName);
        foreach (var candidate in SubstituteCandidates(family))
        {
            if (catalog.CanonicalFamily(candidate) is { } installed && BestFace(catalog, installed, weight, italic) is { } face)
                return face.Typeface;
        }
        // A PostScript name that is really a family name ("Arial").
        if (catalog.CanonicalFamily(postScriptName) is { } psFamily && BestFace(catalog, psFamily, weight, italic) is { } byName)
            return byName.Typeface;

        // 3. The default family (Helvetica Neue on the Mac, Arial/Segoe UI elsewhere).
        foreach (var candidate in SubstituteCandidates(DefaultFamily))
        {
            if (catalog.CanonicalFamily(candidate) is { } installed && BestFace(catalog, installed, weight, italic) is { } face)
                return face.Typeface;
        }
        return SKTypeface.Default;
    }

    // MARK: - Installed families

    public static bool IsInstalled(string family) => Catalog.Current.CanonicalFamily(family) is not null;

    /// Every installed font family name, sorted.
    public static IReadOnlyList<string> InstalledFamilies => Catalog.Current.Families;

    /// Faces of an installed family (null if it isn't installed), for the font picker.
    public static InstalledFontFamily? Family(string family)
    {
        var catalog = Catalog.Current;
        return catalog.CanonicalFamily(family) is { } name ? catalog.FamilyInfo(name).Public : null;
    }

    /// Every installed family with its faces, sorted by name. Enumerating every face is slow the first
    /// time (it opens every font), so call this off the UI thread; the result is cached.
    public static IReadOnlyList<InstalledFontFamily> AllFamilies() => Catalog.Current.AllFamilies.Value;

    /// The installed typeface with this PostScript name (e.g. "Arial-BoldMT"), or null.
    /// Shared; do not dispose.
    public static SKTypeface? TypefaceForPostScriptName(string postScriptName) =>
        Catalog.Current.TypefaceForPostScriptName(postScriptName);

    /// The installed family a requested family resolves to: itself (with its installed spelling) if
    /// installed, else its substitute (Mac fonts → Windows equivalents, CSS generic names → real
    /// families), else null.
    public static string? InstalledFamilyName(string family)
    {
        var catalog = Catalog.Current;
        foreach (var candidate in SubstituteCandidates(family))
        {
            if (catalog.CanonicalFamily(candidate) is { } installed) return installed;
        }
        return null;
    }

    /// First candidate that is installed (CSS generic names such as sans-serif are mapped). When none
    /// is installed as named, Mac families get their Windows equivalents (and vice versa).
    public static string? FirstInstalledFamily(IEnumerable<string> candidates)
    {
        var catalog = Catalog.Current;
        var list = candidates as IList<string> ?? candidates.ToList();
        foreach (var raw in list)
        {
            var candidate = raw.Trim().Trim('"', '\'');
            if (catalog.CanonicalFamily(candidate) is { } installed) return installed;
            if (GenericFamilies.TryGetValue(candidate, out var generic))
            {
                foreach (var g in generic)
                    if (catalog.CanonicalFamily(g) is { } mapped) return mapped;
            }
        }
        foreach (var raw in list)
        {
            var candidate = raw.Trim().Trim('"', '\'');
            if (Substitutes.TryGetValue(candidate, out var subs))
            {
                foreach (var s in subs)
                    if (catalog.CanonicalFamily(s) is { } mapped) return mapped;
            }
        }
        return null;
    }

    /// Best matching face in a family for a CSS weight (100…900) and italic flag, as a PostScript name.
    public static string? PostScriptName(string family, int weight, bool italic)
    {
        var catalog = Catalog.Current;
        return catalog.CanonicalFamily(family) is { } name ? BestFace(catalog, name, weight, italic)?.Face.PostScriptName : null;
    }

    /// The typeface of the best matching face in an installed family (null if not installed).
    /// Shared; do not dispose.
    public static SKTypeface? Typeface(string family, int weight, bool italic)
    {
        var catalog = Catalog.Current;
        return catalog.CanonicalFamily(family) is { } name ? BestFace(catalog, name, weight, italic)?.Typeface : null;
    }

    /// CSS weight (100…900) of a typeface, used for SVG export.
    public static int CssWeight(SKTypeface typeface) => Math.Clamp((int)Math.Round(typeface.FontWeight / 100.0) * 100, 100, 900);

    public static bool IsItalic(SKTypeface typeface) => typeface.FontSlant != SKFontStyleSlant.Upright;

    /// Ascent + descent + leading of the resolved font, in points.
    public static double NaturalLineHeight(TextContent content)
    {
        var face = FaceData.For(Typeface(content));
        return (face.Ascent + face.Descent + face.Leading) * content.FontSize;
    }

    /// Builds the font caches (every face's PostScript name, the font picker list) in the background,
    /// so the first document that names a font installed under another family, or the first look at
    /// the font picker, doesn't wait for it. Call once at startup; safe to call any time.
    public static Task WarmUpAsync() => Task.Run(() =>
    {
        var catalog = Catalog.Current;
        catalog.TypefaceForPostScriptName("-");
        _ = catalog.AllFamilies.Value;
    });

    /// Forgets everything cached about installed fonts (call after installing or removing fonts).
    public static void Refresh()
    {
        Catalog.Reset();
        TextLayout.ClearCache();
    }

    // MARK: - Fallback

    /// A typeface that can draw <paramref name="codepoint"/> when <paramref name="baseTypeface"/>
    /// can't (emoji, CJK, symbols…), chosen by the OS's own fallback lists. Null if none can.
    internal static SKTypeface? FallbackTypeface(SKTypeface baseTypeface, int codepoint, bool preferEmoji)
    {
        var catalog = Catalog.Current;
        return catalog.Fallbacks.GetOrAdd((baseTypeface.Handle, codepoint, preferEmoji), _ =>
        {
            string[] languages = preferEmoji ? ["und-Zsye"] : [];
            var found = SKFontManager.Default.MatchCharacter(baseTypeface.FamilyName, baseTypeface.FontStyle, languages, codepoint);
            if (found is not null && FaceData.For(catalog.Intern(found)).Covers(codepoint)) return catalog.Intern(found);
            if (preferEmoji)
            {
                foreach (var family in GenericFamilies["emoji"])
                {
                    if (catalog.CanonicalFamily(family) is { } name &&
                        catalog.FamilyInfo(name).Faces.FirstOrDefault() is { } face && FaceData.For(face.Typeface).Covers(codepoint))
                        return face.Typeface;
                }
            }
            return found is not null && FaceData.For(catalog.Intern(found)).Covers(codepoint) ? catalog.Intern(found) : null;
        });
    }

    // MARK: - Matching

    static bool PostScriptEquals(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static Catalog.FaceEntry? BestFace(Catalog catalog, string family, int weight, bool italic)
    {
        var faces = catalog.FamilyInfo(family).Faces;
        if (faces.Count == 0) return null;
        double target = CssWeightToCoreText(weight);
        Catalog.FaceEntry? best = null;
        double bestScore = double.MaxValue;
        foreach (var entry in faces)
        {
            var f = entry.Face;
            double score = Math.Abs(CssWeightToCoreText(f.Weight) - target) + (f.IsItalic == italic ? 0 : 1) +
                           (f.Width < (int)SKFontStyleWidth.Normal ? 0.3 : 0) + (f.Width > (int)SKFontStyleWidth.Normal ? 0.3 : 0);
            if (score < bestScore) { bestScore = score; best = entry; }
        }
        return best;
    }

    /// Core Text weight trait (-1…1) for a CSS weight: the Mac code scores faces on this scale.
    internal static double CssWeightToCoreText(int weight) => weight switch
    {
        < 150 => -0.8,
        < 250 => -0.6,
        < 350 => -0.4,
        < 450 => 0,
        < 550 => 0.23,
        < 650 => 0.3,
        < 750 => 0.4,
        < 850 => 0.56,
        _ => 0.62,
    };

    /// Weight and slant implied by a PostScript name's style suffix ("Avenir-HeavyOblique" → 800,
    /// italic), so a missing face is replaced by the matching face of a substitute family.
    internal static (int Weight, bool Italic) StyleFromPostScriptName(string postScriptName)
    {
        // Only the part after the last hyphen names the style ("TimesNewRomanPS-BoldItalicMT");
        // names without one ("ArialMT", "HelveticaNeue") are regular faces.
        int dash = postScriptName.LastIndexOf('-');
        if (dash < 0) return (400, false);
        var style = postScriptName[(dash + 1)..].ToLowerInvariant();
        if (style.EndsWith("mt", StringComparison.Ordinal) || style.EndsWith("ps", StringComparison.Ordinal)) style = style[..^2];
        bool italic = style.Contains("italic", StringComparison.Ordinal) || style.Contains("oblique", StringComparison.Ordinal) ||
                      style.Contains("inclined", StringComparison.Ordinal) || style.EndsWith("it", StringComparison.Ordinal);
        foreach (var (token, w) in WeightTokens)
        {
            if (style.Contains(token, StringComparison.Ordinal)) return (w, italic);
        }
        return (400, italic);
    }

    /// Longest tokens first so "semibold" wins over "bold" and "extralight" over "light".
    static readonly (string Token, int Weight)[] WeightTokens =
    [
        ("extralight", 200), ("ultralight", 200), ("hairline", 100), ("extrabold", 800), ("ultrabold", 800),
        ("semibold", 600), ("demibold", 600), ("semilight", 300), ("thin", 100), ("light", 300), ("medium", 500),
        ("heavy", 800), ("black", 900), ("bold", 700), ("book", 400), ("regular", 400), ("roman", 400),
    ];

    /// The family itself, then its substitutes (generic CSS names, Mac ↔ Windows equivalents).
    static IEnumerable<string> SubstituteCandidates(string family)
    {
        if (!string.IsNullOrWhiteSpace(family))
        {
            yield return family;
            if (GenericFamilies.TryGetValue(family, out var generic))
                foreach (var g in generic) yield return g;
            if (Substitutes.TryGetValue(family, out var subs))
                foreach (var s in subs) yield return s;
        }
    }

    /// CSS generic families → real families, in preference order. The Mac's choice comes first so a
    /// Mac renders exactly as the Mac version does; the rest cover Windows (and Linux test machines).
    internal static readonly Dictionary<string, string[]> GenericFamilies = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sans-serif"] = ["Helvetica Neue", "Arial", "Segoe UI", "Liberation Sans", "DejaVu Sans", "Noto Sans"],
        ["serif"] = ["Times New Roman", "Times", "Georgia", "Liberation Serif", "DejaVu Serif", "Noto Serif"],
        ["monospace"] = ["Menlo", "Consolas", "Cascadia Mono", "Courier New", "Liberation Mono", "DejaVu Sans Mono"],
        ["cursive"] = ["Snell Roundhand", "Comic Sans MS", "Segoe Script", "Segoe Print"],
        ["fantasy"] = ["Papyrus", "Impact", "Arial Black"],
        ["system-ui"] = ["Helvetica Neue", "Segoe UI", "Arial", "DejaVu Sans"],
        ["ui-sans-serif"] = ["Helvetica Neue", "Segoe UI", "Arial", "DejaVu Sans"],
        ["-apple-system"] = ["Helvetica Neue", "Segoe UI", "Arial", "DejaVu Sans"],
        ["BlinkMacSystemFont"] = ["Helvetica Neue", "Segoe UI", "Arial", "DejaVu Sans"],
        ["ui-serif"] = ["New York", "Georgia", "Times New Roman", "DejaVu Serif"],
        ["ui-monospace"] = ["Menlo", "Consolas", "Cascadia Mono", "Courier New", "DejaVu Sans Mono"],
        ["ui-rounded"] = ["SF Pro Rounded", "Arial Rounded MT Bold", "Segoe UI", "Arial"],
        ["emoji"] = ["Apple Color Emoji", "Segoe UI Emoji", "Noto Color Emoji"],
        ["math"] = ["STIX Two Math", "Cambria Math", "Times New Roman"],
    };

    /// Families that may be missing on the other platform → nearest installed equivalents.
    internal static readonly Dictionary<string, string[]> Substitutes = BuildSubstitutes();

    static Dictionary<string, string[]> BuildSubstitutes()
    {
        var map = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        void Add(string[] families, string[] targets) { foreach (var f in families) map[f] = targets; }

        string[] sans = ["Arial", "Liberation Sans", "Segoe UI", "Helvetica Neue", "DejaVu Sans"];
        string[] system = ["Segoe UI", "Helvetica Neue", "Arial", "DejaVu Sans"];
        string[] mono = ["Consolas", "Cascadia Mono", "Menlo", "Courier New", "DejaVu Sans Mono"];
        string[] serif = ["Georgia", "Cambria", "Times New Roman", "DejaVu Serif"];
        string[] script = ["Segoe Script", "Snell Roundhand", "Gabriola", "Comic Sans MS"];
        string[] casual = ["Comic Sans MS", "Segoe Print", "Marker Felt"];

        // Mac → Windows.
        Add(["Helvetica Neue", "Helvetica", "HelveticaNeue", "Helvetica Light", "Arimo"], sans);
        Add(["SF Pro", "SF Pro Text", "SF Pro Display", "SF UI Text", "SF UI Display", "San Francisco", ".AppleSystemUIFont",
             "System Font", "Lucida Grande", "Geneva", "Avenir", "Avenir Next", "Avenir Next Condensed", "Myriad Pro",
             "Optima", "Skia", "Muna", "Kohinoor Devanagari"], system);
        Add(["SF Pro Rounded", "Arial Rounded MT Bold"], ["Arial Rounded MT Bold", "Segoe UI", "Arial"]);
        Add(["SF Mono", "Menlo", "Monaco", "Andale Mono", "PT Mono", "Courier"], mono);
        Add(["New York", "Charter", "Hoefler Text", "Baskerville", "Big Caslon", "Cochin", "Didot", "Iowan Old Style",
             "Athelas", "Seravek", "Superclarendon", "Bodoni 72", "Bodoni 72 Oldstyle", "Mshtakan"], serif);
        Add(["Times"], ["Times New Roman", "Georgia", "DejaVu Serif"]);
        Add(["Palatino"], ["Palatino Linotype", "Book Antiqua", "Georgia"]);
        Add(["Futura"], ["Century Gothic", "Segoe UI", "Arial"]);
        Add(["Gill Sans"], ["Gill Sans MT", "Segoe UI", "Arial"]);
        Add(["American Typewriter"], ["Courier New", "Consolas"]);
        Add(["Marker Felt", "Chalkboard", "Chalkboard SE", "Noteworthy", "Chalkduster"], casual);
        Add(["Snell Roundhand", "Apple Chancery", "Zapfino", "Savoye LET", "Bradley Hand", "SignPainter"], script);
        Add(["Papyrus"], ["Papyrus", "Segoe Print", "Impact"]);
        Add(["Apple Color Emoji"], ["Segoe UI Emoji", "Noto Color Emoji"]);
        Add(["PingFang SC", "Heiti SC", "STHeiti", "Hiragino Sans GB", "Songti SC"], ["Microsoft YaHei", "SimSun", "Noto Sans CJK SC"]);
        Add(["PingFang TC", "PingFang HK", "Heiti TC", "Songti TC"], ["Microsoft JhengHei", "PMingLiU", "Noto Sans CJK TC"]);
        Add(["Hiragino Sans", "Hiragino Kaku Gothic ProN", "Hiragino Kaku Gothic Pro", "Hiragino Maru Gothic ProN",
             "Hiragino Mincho ProN", "Osaka"], ["Yu Gothic", "Meiryo", "MS Gothic", "Noto Sans CJK JP"]);
        Add(["Apple SD Gothic Neo", "AppleGothic", "AppleMyungjo", "Nanum Gothic"], ["Malgun Gothic", "Noto Sans CJK KR"]);
        Add(["Geeza Pro", "Al Nile", "Baghdad", "Damascus"], ["Segoe UI", "Arial", "Tahoma"]);

        // Windows → Mac (documents made on Windows, opened on a Mac).
        Add(["Segoe UI", "Segoe UI Variable", "Segoe UI Variable Text", "Segoe UI Variable Display", "Calibri", "Candara",
             "Corbel", "Aptos", "Selawik"], ["Helvetica Neue", "Arial", "DejaVu Sans"]);
        Add(["Consolas", "Cascadia Code", "Cascadia Mono", "Lucida Console", "Lucida Sans Typewriter"],
            ["Menlo", "Consolas", "Courier New", "DejaVu Sans Mono"]);
        Add(["Cambria", "Constantia", "Sitka", "Sitka Text"], ["Georgia", "Times New Roman", "DejaVu Serif"]);
        Add(["Segoe Script", "Segoe Print", "Gabriola", "Ink Free"], ["Snell Roundhand", "Comic Sans MS"]);
        Add(["Segoe UI Emoji", "Noto Color Emoji"], ["Apple Color Emoji", "Segoe UI Emoji", "Noto Color Emoji"]);
        Add(["Microsoft YaHei", "SimSun", "SimHei", "DengXian"], ["PingFang SC", "Microsoft YaHei"]);
        Add(["Microsoft JhengHei", "PMingLiU", "MingLiU"], ["PingFang TC", "Microsoft JhengHei"]);
        Add(["Yu Gothic", "Yu Mincho", "Meiryo", "MS Gothic", "MS Mincho"], ["Hiragino Sans", "Yu Gothic"]);
        Add(["Malgun Gothic", "Batang", "Gulim"], ["Apple SD Gothic Neo", "Malgun Gothic"]);
        Add(["Century Gothic"], ["Futura", "Avenir", "Arial"]);
        Add(["Palatino Linotype", "Book Antiqua"], ["Palatino", "Georgia"]);
        Add(["Gill Sans MT"], ["Gill Sans", "Arial"]);
        return map;
    }

    // MARK: - Catalog

    /// An immutable view of the installed fonts with lazily filled caches. Swapped wholesale by
    /// <see cref="Refresh"/>, so readers never see a half-updated state.
    sealed class Catalog
    {
        static volatile Catalog? current;
        static readonly object gate = new();

        public static Catalog Current
        {
            get
            {
                var c = current;
                if (c is not null) return c;
                lock (gate) { return current ??= new Catalog(); }
            }
        }

        public static void Reset() { lock (gate) { current = null; } }

        public sealed record FaceEntry(InstalledFontFace Face, SKTypeface Typeface);
        public sealed record FamilyEntry(InstalledFontFamily Public, IReadOnlyList<FaceEntry> Faces);

        public readonly IReadOnlyList<string> Families;
        readonly Dictionary<string, string> canonical;
        /// Lower-case family names without spaces, for matching PostScript names.
        readonly Dictionary<string, string> compact;
        readonly ConcurrentDictionary<string, FamilyEntry> familyInfo = new(StringComparer.OrdinalIgnoreCase);
        readonly Lazy<Dictionary<string, SKTypeface>> postScriptIndex;
        public readonly Lazy<IReadOnlyList<InstalledFontFamily>> AllFamilies;
        public readonly ConcurrentDictionary<string, SKTypeface> Resolved = new();
        public readonly ConcurrentDictionary<(IntPtr, int, bool), SKTypeface?> Fallbacks = new();
        readonly ConcurrentDictionary<IntPtr, SKTypeface> interned = new();

        Catalog()
        {
            var names = SKFontManager.Default.GetFontFamilies()
                .Where(n => !string.IsNullOrWhiteSpace(n) && !n.StartsWith('.'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            Families = names;
            canonical = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            compact = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var n in names)
            {
                canonical.TryAdd(n, n);
                compact.TryAdd(n.Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant(), n);
            }
            postScriptIndex = new(BuildPostScriptIndex, LazyThreadSafetyMode.ExecutionAndPublication);
            AllFamilies = new(() => Families.Select(f => FamilyInfo(f).Public).Where(f => f.Faces.Count > 0).ToArray(),
                              LazyThreadSafetyMode.ExecutionAndPublication);
        }

        public string? CanonicalFamily(string family) =>
            !string.IsNullOrWhiteSpace(family) && canonical.TryGetValue(family.Trim(), out var name) ? name : null;

        /// Keeps one managed typeface per native face so per-face caches (HarfBuzz, metrics) are shared.
        public SKTypeface Intern(SKTypeface typeface) => interned.GetOrAdd(typeface.Handle, typeface);

        public FamilyEntry FamilyInfo(string family) => familyInfo.GetOrAdd(family, LoadFamily);

        FamilyEntry LoadFamily(string family)
        {
            var faces = new List<FaceEntry>();
            using (var set = SKFontManager.Default.GetFontStyles(family))
            {
                for (int i = 0; i < set.Count; i++)
                {
                    var typeface = set.CreateTypeface(i);
                    if (typeface is null) continue;
                    typeface = Intern(typeface);
                    var style = set[i];
                    var ps = typeface.PostScriptName;
                    if (string.IsNullOrEmpty(ps)) ps = FaceData.PostScriptNameFromTable(typeface) ?? "";
                    var styleName = set.GetStyleName(i);
                    if (string.IsNullOrEmpty(styleName)) styleName = DescribeStyle(style.Weight, style.Slant != SKFontStyleSlant.Upright);
                    faces.Add(new FaceEntry(new InstalledFontFace(family, ps, styleName, style.Weight,
                                                                  style.Slant != SKFontStyleSlant.Upright, style.Width), typeface));
                }
            }
            // Lightest first, upright before italic, narrow before wide (stable for equal faces).
            faces = faces.OrderBy(f => f.Face.Weight).ThenBy(f => f.Face.IsItalic).ThenBy(f => f.Face.Width).ToList();
            return new FamilyEntry(new InstalledFontFamily(family, faces.Select(f => f.Face).ToArray()), faces);
        }

        /// The installed family whose name, without spaces, starts the PostScript name
        /// ("TimesNewRomanPS-BoldMT" → "Times New Roman", "Arial-BoldMT" → "Arial").
        public string? FamilyForPostScriptName(string postScriptName)
        {
            int dash = postScriptName.IndexOf('-');
            var stem = (dash > 0 ? postScriptName[..dash] : postScriptName).ToLowerInvariant();
            if (compact.TryGetValue(stem, out var name)) return name;
            foreach (var suffix in new[] { "psmt", "mt", "ps" })
            {
                if (stem.EndsWith(suffix, StringComparison.Ordinal) && compact.TryGetValue(stem[..^suffix.Length], out name)) return name;
            }
            return null;
        }

        public SKTypeface? TypefaceForPostScriptName(string postScriptName)
        {
            if (string.IsNullOrEmpty(postScriptName)) return null;
            return postScriptIndex.Value.TryGetValue(postScriptName, out var typeface) ? typeface : null;
        }

        Dictionary<string, SKTypeface> BuildPostScriptIndex()
        {
            var index = new Dictionary<string, SKTypeface>(StringComparer.OrdinalIgnoreCase);
            foreach (var family in Families)
            {
                foreach (var entry in FamilyInfo(family).Faces)
                {
                    if (entry.Face.PostScriptName.Length > 0) index.TryAdd(entry.Face.PostScriptName, entry.Typeface);
                }
            }
            return index;
        }

        static string DescribeStyle(int weight, bool italic)
        {
            var w = weight switch
            {
                <= 150 => "Thin",
                <= 250 => "Extra Light",
                <= 350 => "Light",
                <= 450 => "Regular",
                <= 550 => "Medium",
                <= 650 => "Semibold",
                <= 750 => "Bold",
                <= 850 => "Extra Bold",
                _ => "Black",
            };
            return italic ? (w == "Regular" ? "Italic" : w + " Italic") : w;
        }
    }
}

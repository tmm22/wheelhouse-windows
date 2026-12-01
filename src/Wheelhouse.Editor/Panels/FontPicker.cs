using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Wheelhouse.Core;

namespace Wheelhouse.Editor.Panels;

/// The installed fonts the font picker lists (the Mac's FontCatalog).
public interface IFontCatalog
{
    /// Every installed family, sorted by name.
    IReadOnlyList<string> Families { get; }

    /// The faces of a family, lightest and upright first; empty if it isn't installed.
    IReadOnlyList<InstalledFontFace> Faces(string family);
}

/// The fonts installed on this computer, through Core's <see cref="FontResolver"/>.
public sealed class SystemFontCatalog : IFontCatalog
{
    public static SystemFontCatalog Shared { get; } = new();

    public IReadOnlyList<string> Families => FontResolver.InstalledFamilies;

    public IReadOnlyList<InstalledFontFace> Faces(string family) => FontResolver.Family(family)?.Faces ?? [];
}

public enum FontListRowKind { Header, Family }

/// One row of the font list: a section header ("Recent", "All fonts", "Results") or a family,
/// which the list shows in its own typeface. <paramref name="Section"/> keeps a family listed both
/// under Recent and under All fonts as two distinct rows (for selection and scrolling).
public sealed record FontListRow(FontListRowKind Kind, string Text, bool IsCurrent = false, string Section = "")
{
    public bool IsHeader => Kind == FontListRowKind.Header;

    /// What Narrator reads: the family name, plus "current font" for the one in use.
    public string AccessibleName => IsCurrent ? $"{Text}, current font" : Text;
}

/// One entry of the Style menu (a face of the current family).
public sealed record FontFaceOption(string PostScriptName, string Name);

/// The rules behind the font picker, from the Mac's FontList and TextInspector.
public static class FontList
{
    /// Rows for the list: recent fonts first (only while not searching), then every family or the
    /// search results.
    public static IReadOnlyList<FontListRow> Rows(IReadOnlyList<string> families, IEnumerable<string> recentFonts,
                                                   string? search, string? current)
    {
        var query = search?.Trim() ?? "";
        var rows = new List<FontListRow>();
        var installed = new HashSet<string>(families, StringComparer.OrdinalIgnoreCase);
        var recent = recentFonts.Where(installed.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (query.Length == 0 && recent.Count > 0)
        {
            rows.Add(new FontListRow(FontListRowKind.Header, "Recent"));
            rows.AddRange(recent.Select(f => Family(f, current, "Recent")));
        }
        rows.Add(new FontListRow(FontListRowKind.Header, query.Length == 0 ? "All fonts" : "Results"));
        rows.AddRange(families.Where(f => Matches(f, query)).Select(f => Family(f, current, "All")));
        return rows;
    }

    static FontListRow Family(string family, string? current, string section) =>
        new(FontListRowKind.Family, family, string.Equals(family, current, StringComparison.OrdinalIgnoreCase), section);

    /// Case-insensitive "contains", like the Mac's search. Spaces are ignored as well, so
    /// "segoeui" and "segoe ui" both find "Segoe UI".
    public static bool Matches(string family, string query)
    {
        if (query.Length == 0) return true;
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        if (compare.IndexOf(family, query, CompareOptions.IgnoreCase) >= 0) return true;
        static string Compact(string s) => s.Replace(" ", "", StringComparison.Ordinal);
        return compare.IndexOf(Compact(family), Compact(query), CompareOptions.IgnoreCase) >= 0;
    }

    /// The Style menu: one entry per face, plus "Regular" for the current face when the family
    /// doesn't list it (as on the Mac).
    public static IReadOnlyList<FontFaceOption> FaceOptions(IReadOnlyList<InstalledFontFace> faces, string currentPostScriptName)
    {
        var options = faces.Select(f => new FontFaceOption(f.PostScriptName, f.StyleName)).ToList();
        if (!options.Any(o => string.Equals(o.PostScriptName, currentPostScriptName, StringComparison.OrdinalIgnoreCase)))
        {
            options.Add(new FontFaceOption(currentPostScriptName, "Regular"));
        }
        return options;
    }

    /// The face option matching a PostScript name (names differ in case between platforms).
    public static FontFaceOption? Find(IEnumerable<FontFaceOption> options, string postScriptName) =>
        options.FirstOrDefault(o => string.Equals(o.PostScriptName, postScriptName, StringComparison.OrdinalIgnoreCase));
}

/// The font picker's list: search text, rows and the family in use. Picking a family calls back
/// to the inspector, which applies it (and records it in Recent).
public sealed class FontPickerViewModel : ObservableObject
{
    readonly IFontCatalog _catalog;
    readonly Preferences _preferences;
    string _search = "";
    string _current = "";
    IReadOnlyList<FontListRow> _rows = [];

    public FontPickerViewModel(IFontCatalog catalog, Preferences preferences)
    {
        _catalog = catalog;
        _preferences = preferences;
    }

    /// Text typed into "Search fonts".
    public string SearchText
    {
        get => _search;
        set
        {
            if (SetProperty(ref _search, value ?? "")) Rebuild();
        }
    }

    /// The family of the text being edited (shown with a check mark).
    public string CurrentFamily
    {
        get => _current;
        set
        {
            if (SetProperty(ref _current, value ?? "")) Rebuild();
        }
    }

    public IReadOnlyList<FontListRow> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    /// Number of families shown (for "12 fonts found" announcements).
    public int FamilyCount => _rows.Count(r => r.Kind == FontListRowKind.Family);

    /// Called with the chosen family.
    public Action<string>? Picked { get; set; }

    /// Rebuilds the rows for a fresh opening (recent fonts may have changed since last time).
    public void Reset(string currentFamily)
    {
        _search = "";
        _current = currentFamily;
        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(CurrentFamily));
        Rebuild();
    }

    public void Pick(string family) => Picked?.Invoke(family);

    void Rebuild()
    {
        Rows = FontList.Rows(_catalog.Families, _preferences.RecentFonts, _search, _current);
        OnPropertyChanged(nameof(FamilyCount));
    }
}

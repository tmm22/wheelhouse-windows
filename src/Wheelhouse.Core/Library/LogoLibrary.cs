namespace Wheelhouse.Core;

/// The Wheelie Mods logo folder: scanning, linked files and brand colours.
public static partial class LogoLibrary
{
    /// "stacked-logo_coloured.svg" → "Stacked Logo Coloured". Accepts a file name or a path
    /// (Windows or Mac separators).
    public static string DisplayName(string fileNameOrPath)
    {
        int slash = fileNameOrPath.LastIndexOfAny(['/', '\\']);
        var name = slash >= 0 ? fileNameOrPath[(slash + 1)..] : fileNameOrPath;
        int dot = name.LastIndexOf('.');
        var baseName = dot > 0 ? name[..dot] : name;
        var words = baseName.Replace('_', ' ').Replace('-', ' ')
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..]);
        return string.Join(' ', words);
    }
}

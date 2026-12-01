namespace Wheelhouse.Editor;

/// Checks a design name typed for File ▸ Rename… against Windows' file-name rules, so the user is
/// told what to change instead of getting an error from the file system. The rules are Windows'
/// (the strictest of the platforms designs travel between), so a name that passes works everywhere.
public static class DesignFileName
{
    /// Characters Windows doesn't allow in file names (besides control characters).
    public const string ForbiddenCharacters = "<>:\"/\\|?*";

    /// Longest file name (with the extension) Windows' file systems accept.
    const int MaxLength = 255;

    static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// The file name (with <see cref="DesignDocument.FileExtension"/>) for a typed design name, or
    /// null with <paramref name="error"/> saying what is wrong. Surrounding spaces are ignored, and
    /// typing the extension as well is fine.
    public static string? Validate(string? name, out string error)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.EndsWith(DesignDocument.FileExtension, StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^DesignDocument.FileExtension.Length].TrimEnd();
        }
        error = "";
        if (trimmed.Length == 0)
        {
            error = "Type a name for the design.";
            return null;
        }
        if (trimmed.Any(c => c < ' ' || ForbiddenCharacters.Contains(c)))
        {
            error = "A name can't contain any of these characters: < > : \" / \\ | ? *";
            return null;
        }
        if (trimmed.EndsWith('.'))
        {
            error = "A name can't end with a full stop.";
            return null;
        }
        if (trimmed is "." or ".." || ReservedNames.Contains(trimmed.Split('.')[0].TrimEnd()))
        {
            error = $"“{trimmed}” is a name Windows keeps for itself. Choose another name.";
            return null;
        }
        var fileName = trimmed + DesignDocument.FileExtension;
        if (fileName.Length > MaxLength)
        {
            error = $"That name is too long. Use at most {MaxLength - DesignDocument.FileExtension.Length} characters.";
            return null;
        }
        return fileName;
    }
}

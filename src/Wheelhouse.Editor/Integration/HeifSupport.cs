using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// HEIC/HEIF photos (what iPhones take) on Windows. Windows reads them only once Microsoft's free
/// HEIF Image Extensions are installed from the Microsoft Store — and photos from iPhones, which are
/// HEVC-coded, also need HEVC Video Extensions. Without them the file can't be decoded at all, so
/// every place that opens images explains this and offers the Store page instead of a bare error.
public static class HeifSupport
{
    /// Microsoft Store page of the (free) HEIF Image Extensions.
    public const string HeifExtensionsStoreLink = "ms-windows-store://pdp/?ProductId=9PMMSR1CGPWG";

    /// Microsoft Store page of HEVC Video Extensions (needed for HEVC-coded photos, i.e. iPhone ones).
    public const string HevcExtensionsStoreLink = "ms-windows-store://pdp/?ProductId=9NMZLZ57R3T7";

    /// What to tell the user.
    public const string Explanation =
        "To open HEIC photos, Windows needs the free HEIF Image Extensions from the Microsoft Store. " +
        "Photos from iPhones also need HEVC Video Extensions from the Store.";

    /// The alert button that opens the HEIF Image Extensions in the Microsoft Store.
    public static AlertLink StoreLink { get; } = new("Get HEIF Image Extensions", HeifExtensionsStoreLink);

    /// The alert button that opens HEVC Video Extensions in the Microsoft Store.
    public static AlertLink HevcStoreLink { get; } = new("Get HEVC Video Extensions", HevcExtensionsStoreLink);

    static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase) { ".heic", ".heif", ".hif" };

    /// HEIF brands in the file's 'ftyp' box (images and image sequences, HEVC- or otherwise coded).
    static readonly HashSet<string> Brands = new(StringComparer.Ordinal) { "heic", "heix", "heim", "heis", "hevc", "hevx", "hevm", "hevs", "mif1", "msf1" };

    /// Whether the file name says HEIC/HEIF.
    public static bool IsHeifFile(string path) => Extensions.Contains(Path.GetExtension(path));

    /// Whether the data is a HEIF file (its 'ftyp' box names a HEIF brand), whatever it is called.
    public static bool IsHeifData(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12 || data[4] != 'f' || data[5] != 't' || data[6] != 'y' || data[7] != 'p') return false;
        return Brands.Contains(System.Text.Encoding.ASCII.GetString(data.Slice(8, 4)));
    }

    /// Whether an import failed because Windows couldn't decode a HEIC/HEIF image.
    public static bool IsMissingDecoder(Exception error, string? path = null, ReadOnlySpan<byte> data = default) =>
        error is ImageImportException && ((path is not null && IsHeifFile(path)) || IsHeifData(data));

    /// The alert for a file that couldn't be opened or added: the error, plus the Store link when
    /// it's a HEIC photo Windows can't read yet.
    public static EditorAlert ImportFailure(string message, string path, Exception error) =>
        IsMissingDecoder(error, path) ? new EditorAlert(message, $"{error.Message}\n\n{Explanation}", StoreLink, HevcStoreLink)
                                      : new EditorAlert(message, error.Message);
}

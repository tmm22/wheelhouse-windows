namespace Wheelhouse.Editor;

/// Keeps unsaved work safe when Windows signs out, restarts or shuts down, when there is no time to
/// ask about each design: every design with unsaved changes gets its recovery copy written at once
/// and kept, so the next launch offers it back (the Mac gets the same from autosave in place).
public static class SessionEnd
{
    /// Writes the recovery copy of every document with unsaved changes, straight away on this
    /// thread. Returns the documents with unsaved changes (also those whose copy couldn't be
    /// written; <paramref name="failed"/> hears about those).
    public static IReadOnlyList<DesignDocument> SecureUnsavedWork(IEnumerable<DesignDocument> documents,
                                                                  Action<DesignDocument, Exception>? failed = null)
    {
        var unsaved = new List<DesignDocument>();
        foreach (var document in documents)
        {
            if (!document.IsDirty) continue;
            unsaved.Add(document);
            try
            {
                document.WriteRecoveryCopy();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                failed?.Invoke(document, e);
            }
        }
        return unsaved;
    }
}

/// Reopening the designs that were open when Wheelhouse last closed, as the Mac restores its windows.
public static class SessionRestore
{
    /// The saved designs to reopen as Wheelhouse starts: the ones open when it last quit, provided
    /// the setting is on and the launch didn't ask for particular files, a new design or the
    /// automated walkthrough. Files that no longer exist and files already open (recovered after a
    /// crash) are skipped.
    public static IReadOnlyList<string> DocumentsToReopen(Preferences preferences, LaunchOptions options, IEnumerable<string?> alreadyOpen,
                                                          Func<string, bool>? fileExists = null)
    {
        if (!preferences.ReopenDocumentsAtLaunch || options.Files.Count > 0 || options.NewDesign || options.SnapshotDirectory is not null) return [];
        fileExists ??= File.Exists;
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<string>(alreadyOpen.OfType<string>().Select(Path.GetFullPath), comparer);
        var result = new List<string>();
        foreach (var path in preferences.OpenDocuments)
        {
            if (!Path.IsPathFullyQualified(path) ||
                !Path.GetExtension(path).Equals(DesignDocument.FileExtension, StringComparison.OrdinalIgnoreCase)) continue;
            if (!seen.Add(Path.GetFullPath(path)) || !fileExists(path)) continue;
            result.Add(path);
        }
        return result;
    }
}

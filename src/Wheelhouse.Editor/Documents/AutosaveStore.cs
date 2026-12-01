using System.Text.Json;
using System.Text.Json.Nodes;
using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// A design found in the autosave folder: unsaved work from a session that didn't close normally.
public sealed record AutosaveEntry(Guid Id, string DataPath, string? OriginalPath, string DisplayName, DateTimeOffset SavedAt)
{
    public Design Load() => Design.Decode(File.ReadAllBytes(DataPath));
}

/// Unsaved changes written every so often to <c>%LOCALAPPDATA%\Wheelhouse\Autosave</c>, so work
/// survives a crash or power cut. Each open document has one file, named by its autosave id, plus a
/// small JSON file saying which document it belongs to. Files are removed when the document is
/// saved or the user closes it without saving, so anything left at launch is recoverable work
/// (including work kept on purpose when Windows signed out or restarted).
public sealed class AutosaveStore(string directory)
{
    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Wheelhouse", "Autosave");

    public string Directory { get; } = directory;

    string DataPath(Guid id) => Path.Combine(Directory, $"{id:D}{DesignDocument.FileExtension}");
    string InfoPath(Guid id) => Path.Combine(Directory, $"{id:D}.json");

    /// Saves (or replaces) the autosave for document <paramref name="id"/>.
    public void Write(Guid id, byte[] data, string? originalPath, string displayName, DateTimeOffset? savedAt = null)
    {
        AtomicFile.Write(DataPath(id), data);
        var info = new JsonObject
        {
            ["originalPath"] = originalPath,
            ["displayName"] = displayName,
            ["savedAt"] = (savedAt ?? DateTimeOffset.UtcNow).ToString("O"),
        };
        AtomicFile.Write(InfoPath(id), JsonSerializer.SerializeToUtf8Bytes(info));
    }

    /// Whether document <paramref name="id"/> has an autosave.
    public bool Contains(Guid id) => File.Exists(DataPath(id));

    /// Points an existing autosave at the document's new file and name (after File ▸ Rename),
    /// so recovering it reopens the renamed file. Does nothing when there is no autosave.
    public void Relink(Guid id, string? originalPath, string displayName)
    {
        if (!Contains(id)) return;
        var info = new JsonObject
        {
            ["originalPath"] = originalPath,
            ["displayName"] = displayName,
            ["savedAt"] = new DateTimeOffset(File.GetLastWriteTimeUtc(DataPath(id)), TimeSpan.Zero).ToString("O"),
        };
        AtomicFile.Write(InfoPath(id), JsonSerializer.SerializeToUtf8Bytes(info));
    }

    public void Remove(Guid id)
    {
        File.Delete(DataPath(id));
        File.Delete(InfoPath(id));
    }

    /// Every recoverable design, newest first.
    public IReadOnlyList<AutosaveEntry> Entries()
    {
        if (!System.IO.Directory.Exists(Directory)) return [];
        var entries = new List<AutosaveEntry>();
        foreach (var path in System.IO.Directory.EnumerateFiles(Directory, "*" + DesignDocument.FileExtension))
        {
            if (!Guid.TryParse(Path.GetFileNameWithoutExtension(path), out var id)) continue;
            string? originalPath = null;
            string displayName = DesignDocument.UntitledName;
            DateTimeOffset savedAt = new(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
            try
            {
                if (File.Exists(InfoPath(id)) && JsonNode.Parse(File.ReadAllBytes(InfoPath(id))) is JsonObject info)
                {
                    originalPath = info["originalPath"]?.GetValue<string>();
                    displayName = info["displayName"]?.GetValue<string>() ?? displayName;
                    if (info["savedAt"]?.GetValue<string>() is { } text && DateTimeOffset.TryParse(text, out var parsed)) savedAt = parsed;
                }
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or FormatException)
            {
                // Missing or damaged details: the design itself can still be recovered.
            }
            entries.Add(new AutosaveEntry(id, path, originalPath, displayName, savedAt));
        }
        return entries.OrderByDescending(e => e.SavedAt).ToList();
    }
}

using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// A design file. Saved as JSON with images embedded, so a single <c>.wheelhouse</c> file holds
/// everything. This is the data side of the Mac version's NSDocument subclass: it tracks the file,
/// whether there are unsaved changes, saving (with a version snapshot per save), reverting and
/// autosave. The app adds windows, dialogs and printing.
public sealed partial class DesignDocument : ObservableObject
{
    public const string FileExtension = ".wheelhouse";
    /// Name used for new documents ("Untitled", "Untitled 2"…; numbered by the app).
    public const string UntitledName = "Untitled";

    string? _filePath;
    string? _explicitName;
    long _savedStateToken;
    bool _forcedDirty;
    long _autosavedRevision = -1;
    bool _isDirty;
    bool _hasBeenEdited;

    public DesignDocument(EditorModel? model = null, string? filePath = null, string? displayName = null, Guid? autosaveId = null)
    {
        Model = model ?? new EditorModel();
        _filePath = filePath is null ? null : Path.GetFullPath(filePath);
        _explicitName = displayName;
        AutosaveId = autosaveId ?? Guid.NewGuid();
        _savedStateToken = Model.UndoManager.StateToken;
        Model.UndoManager.Changed += (_, _) =>
        {
            _hasBeenEdited = true;
            UpdateDirty();
        };
    }

    public EditorModel Model { get; }

    /// The file on disk, or null for a new design that has never been saved.
    public string? FilePath
    {
        get => _filePath;
        private set
        {
            if (!SetProperty(ref _filePath, value)) return;
            OnPropertyChanged(nameof(DisplayName));
            OnPropertyChanged(nameof(IsUntitled));
        }
    }

    public bool IsUntitled => _filePath is null;

    /// The name shown in the title bar: the file name without extension, or the untitled name.
    public string DisplayName => _filePath is { } path ? Path.GetFileNameWithoutExtension(path) : _explicitName ?? UntitledName;

    /// Sets the name of an untitled document ("Untitled 2", or the name of the file a design was created from).
    public void SetUntitledName(string name)
    {
        _explicitName = name;
        OnPropertyChanged(nameof(DisplayName));
    }

    /// Identifies this document's autosave file (kept when a document is recovered after a crash).
    public Guid AutosaveId { get; }

    /// Whether there are changes since the document was opened or last saved.
    public bool IsDirty => _isDirty;

    /// An untitled, never edited, empty document, which opening a file may replace (like the Mac's
    /// transient documents).
    public bool IsReplaceable => IsUntitled && !_hasBeenEdited && !_forcedDirty && Model.Design.Elements.Count == 0;

    /// Marks the document as changed without an undo step (a design made from a file, or recovered after a crash).
    public void MarkDirty()
    {
        _forcedDirty = true;
        UpdateDirty();
    }

    void MarkClean()
    {
        _forcedDirty = false;
        _savedStateToken = Model.UndoManager.StateToken;
        UpdateDirty();
    }

    void UpdateDirty()
    {
        bool dirty = _forcedDirty || Model.UndoManager.StateToken != _savedStateToken;
        if (dirty == _isDirty) return;
        _isDirty = dirty;
        OnPropertyChanged(nameof(IsDirty));
    }

    // MARK: - Opening

    /// Opens a <c>.wheelhouse</c> file. Throws <see cref="DesignFormatException"/> for damaged
    /// files or files from a newer version, and the usual I/O exceptions.
    public static DesignDocument Open(string path, EditorServices? services = null)
    {
        var design = Design.Decode(File.ReadAllBytes(path));
        return new DesignDocument(new EditorModel(design, services), path);
    }

    /// A new untitled design sized to an SVG or image file, with the file placed in it.
    /// SVGs that declare millimetre sizes keep millimetres as the design's unit.
    public static DesignDocument NewFromFile(string path, EditorServices? services = null)
    {
        services ??= EditorServices.Default;
        var result = services.Importer.ElementsFromFile(path, linked: false);
        var bounds = result.ContentBounds;
        var size = result.Size.Width >= 1 && result.Size.Height >= 1 ? result.Size : bounds.Size;
        var design = new Design(size, transparent: true)
        {
            Elements = new ValueList<Element>(result.Elements),
            Assets = new AssetMap(result.Assets),
        };
        if (Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase) && DeclaresMillimetres(path))
        {
            design.Unit = MeasurementUnit.Mm;
        }
        var document = new DesignDocument(new EditorModel(design, services), displayName: Path.GetFileNameWithoutExtension(path));
        document.MarkDirty();
        return document;
    }

    static bool DeclaresMillimetres(string path)
    {
        try
        {
            return MillimetreWidth().IsMatch(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [GeneratedRegex("width=\"[0-9.]+mm\"")]
    private static partial Regex MillimetreWidth();

    // MARK: - Saving

    /// The document as it will be saved: finishes in-place text editing and starts a new undo step
    /// for the next change (so later edits mark the document as changed again).
    public byte[] DataForSaving()
    {
        Model.EndTextEditing(commit: true);
        Model.BreakCoalescing();
        return Model.Design.Encode();
    }

    /// Keeps a snapshot of every save (Browse Versions…). Null = no versions.
    public VersionStore? Versions { get; set; }

    /// Where unsaved changes are written every so often for crash recovery. Null = no autosave.
    public AutosaveStore? Autosaves { get; set; }

    /// Saves to <see cref="FilePath"/>. Throws when the document has no file yet (use <see cref="SaveAs"/>).
    public void Save()
    {
        if (_filePath is null) throw new InvalidOperationException("The document has no file yet.");
        SaveAs(_filePath);
    }

    /// Writes the document to <paramref name="path"/> (atomically) and makes it the document's file.
    /// Keeps a snapshot in <see cref="Versions"/> and removes the autosave, which is no longer needed.
    public void SaveAs(string path)
    {
        var full = Path.GetFullPath(path);
        var data = DataForSaving();
        AtomicFile.Write(full, data);
        FilePath = full;
        MarkClean();
        DiscardAutosave();
        try
        {
            Versions?.AddSnapshot(full, data);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The file itself is saved; a missing history entry isn't worth failing the save for.
        }
    }

    /// Discards changes and reloads the file (the undo history is cleared, as on the Mac).
    public void Revert()
    {
        if (_filePath is null) return;
        var design = Design.Decode(File.ReadAllBytes(_filePath));
        Model.LoadDesign(design);
        MarkClean();
    }

    // MARK: - Autosave

    /// Writes the document to <see cref="Autosaves"/> if it has unsaved changes the store doesn't
    /// have yet. Encoding and writing run in the background. Returns true when a file was written.
    public async Task<bool> AutosaveIfNeededAsync()
    {
        if (Autosaves is not { } store || !IsDirty || Model.IsInteracting || Model.Revision == _autosavedRevision) return false;
        var design = Model.Design; // committed designs are never changed, so this snapshot is safe to read anywhere
        long revision = Model.Revision;
        var originalPath = _filePath;
        var name = DisplayName;
        var id = AutosaveId;
        await Task.Run(() => store.Write(id, design.Encode(), originalPath, name));
        _autosavedRevision = revision;
        if (!IsDirty) DiscardAutosave(); // saved while the autosave was being written
        return true;
    }

    /// Removes this document's autosave (after saving, or when closing without saving).
    public void DiscardAutosave()
    {
        _autosavedRevision = -1;
        try
        {
            Autosaves?.Remove(AutosaveId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A stale autosave is offered for recovery at most once more; nothing to do here.
        }
    }

    /// Reopens a design recovered from the autosave store. It keeps its original file (if it had
    /// one) and is marked as changed, so the user can save or discard the recovered work.
    public static DesignDocument Recover(AutosaveEntry entry, EditorServices? services = null)
    {
        var design = entry.Load();
        string? path = entry.OriginalPath is { } original && File.Exists(original) ? original : null;
        var document = new DesignDocument(new EditorModel(design, services), path, path is null ? entry.DisplayName : null, entry.Id);
        document.MarkDirty();
        return document;
    }
}

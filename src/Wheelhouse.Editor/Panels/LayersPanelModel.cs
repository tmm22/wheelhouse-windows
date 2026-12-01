using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using SkiaSharp;
using Wheelhouse.Core;

namespace Wheelhouse.Editor.Panels;

/// One row of the layers list.
public sealed class LayerItem : ObservableObject
{
    string _name = "";
    ElementKind _kind;
    bool _isHidden;
    bool _isLocked;
    bool _isSelected;
    bool _isRenaming;
    string _renameText = "";
    object? _thumbnail;

    internal LayerItem(Guid id) { Id = id; }

    public Guid Id { get; }

    public string Name
    {
        get => _name;
        internal set
        {
            if (SetProperty(ref _name, value)) NotifyLabels();
        }
    }

    public ElementKind Kind
    {
        get => _kind;
        internal set => SetProperty(ref _kind, value);
    }

    public bool IsHidden
    {
        get => _isHidden;
        internal set
        {
            if (SetProperty(ref _isHidden, value)) NotifyLabels();
        }
    }

    public bool IsLocked
    {
        get => _isLocked;
        internal set
        {
            if (SetProperty(ref _isLocked, value)) NotifyLabels();
        }
    }

    /// Mirrors the editor's selection (the list keeps its own selection in step with it).
    public bool IsSelected
    {
        get => _isSelected;
        internal set => SetProperty(ref _isSelected, value);
    }

    /// The row shows a name field instead of the name (F2, double-click or Rename…).
    public bool IsRenaming
    {
        get => _isRenaming;
        internal set => SetProperty(ref _isRenaming, value);
    }

    /// What is typed into the name field while renaming.
    public string RenameText
    {
        get => _renameText;
        set => SetProperty(ref _renameText, value ?? "");
    }

    /// Picture of the element as a platform image (null until drawn, or if it can't be drawn).
    public object? Thumbnail
    {
        get => _thumbnail;
        internal set => SetProperty(ref _thumbnail, value);
    }

    /// "Lock" / "Unlock" (tooltip and context menu).
    public string LockTitle => IsLocked ? "Unlock" : "Lock";
    /// "Show" / "Hide".
    public string HideTitle => IsHidden ? "Show" : "Hide";
    /// "Lock Logo" / "Unlock Logo" (the Mac's VoiceOver labels).
    public string LockLabel => $"{LockTitle} {Name}";
    /// "Hide Logo" / "Show Logo".
    public string HideLabel => $"{HideTitle} {Name}";

    /// What Narrator reads for the row: "Heading, text, hidden, locked".
    public string AccessibleName
    {
        get
        {
            var parts = new List<string> { Name, KindName(Kind) };
            if (IsHidden) parts.Add("hidden");
            if (IsLocked) parts.Add("locked");
            return string.Join(", ", parts);
        }
    }

    /// The thumbnail-relevant state last drawn (or being drawn).
    internal Element? DrawnElement { get; set; }
    internal int Version { get; set; }

    void NotifyLabels()
    {
        OnPropertyChanged(nameof(LockTitle));
        OnPropertyChanged(nameof(HideTitle));
        OnPropertyChanged(nameof(LockLabel));
        OnPropertyChanged(nameof(HideLabel));
        OnPropertyChanged(nameof(AccessibleName));
    }

    static string KindName(ElementKind kind) => kind switch
    {
        ElementKind.Text => "text",
        ElementKind.Shape => "shape",
        ElementKind.Image => "image",
        _ => "vector artwork",
    };
}

/// The Layers panel: the design's elements top-most first, kept in step with the editor (stable
/// row objects, so the list keeps its scroll position and focus), with the panel's actions —
/// rename, show/hide, lock, duplicate, delete and reordering by dragging or from the keyboard.
/// Thumbnails are drawn on a background thread and only when a layer's picture changes.
public sealed class LayersPanelModel : ObservableObject, IDisposable
{
    readonly EditorModel _model;
    readonly Func<SKImage, object?> _convert;
    readonly bool _renderInBackground;
    readonly SynchronizationContext? _uiContext;
    readonly Dictionary<Guid, LayerItem> _byId = [];
    readonly object _queueGate = new();
    readonly Dictionary<Guid, (Element Element, int Version, Design Design)> _pending = [];
    bool _workerRunning;
    bool _attached;
    bool _disposed;

    /// <paramref name="convertThumbnail"/> turns a rendered SKImage into the platform's image type;
    /// it runs on the rendering thread. Without one, rows hold the SKImage itself.
    public LayersPanelModel(EditorModel model, Func<SKImage, object?>? convertThumbnail = null, bool renderInBackground = true)
    {
        _model = model;
        _convert = convertThumbnail ?? (image => image);
        _renderInBackground = renderInBackground;
        _uiContext = SynchronizationContext.Current;
        Attach();
    }

    /// Rows, top-most layer first.
    public ObservableCollection<LayerItem> Items { get; } = [];

    public bool IsEmpty => Items.Count == 0;

    /// Starts following the editor (done by the constructor; call again after <see cref="Detach"/>).
    public void Attach()
    {
        if (_attached || _disposed) return;
        _attached = true;
        _model.PropertyChanged += ModelChanged;
        Refresh();
    }

    /// Stops following the editor (when the panel is hidden or its window closes).
    public void Detach()
    {
        if (!_attached) return;
        _attached = false;
        _model.PropertyChanged -= ModelChanged;
    }

    void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(EditorModel.Design):
                Refresh();
                break;
            case nameof(EditorModel.Selection):
                SyncSelection();
                break;
        }
    }

    /// Brings the rows up to date with the design: adds, removes and reorders rows in place and
    /// redraws thumbnails whose pictures changed.
    public void Refresh()
    {
        var design = _model.Design;
        var elements = design.Elements;
        var wanted = new List<LayerItem>(elements.Count);
        var seen = new HashSet<Guid>();
        for (int i = elements.Count - 1; i >= 0; i--)
        {
            var element = elements[i];
            if (!seen.Add(element.Id)) continue;
            if (!_byId.TryGetValue(element.Id, out var item))
            {
                item = new LayerItem(element.Id);
                _byId[element.Id] = item;
            }
            item.Name = element.Name;
            item.Kind = element.Kind;
            item.IsHidden = element.IsHidden;
            item.IsLocked = element.IsLocked;
            ScheduleThumbnail(item, element, design);
            wanted.Add(item);
        }
        foreach (var gone in _byId.Keys.Where(id => !seen.Contains(id)).ToList()) _byId.Remove(gone);

        // Update the collection with as few moves as possible.
        for (int i = Items.Count - 1; i >= 0; i--)
        {
            if (!seen.Contains(Items[i].Id)) Items.RemoveAt(i);
        }
        for (int i = 0; i < wanted.Count; i++)
        {
            if (i < Items.Count && ReferenceEquals(Items[i], wanted[i])) continue;
            int existing = Items.IndexOf(wanted[i]);
            if (existing >= 0) Items.Move(existing, i);
            else Items.Insert(i, wanted[i]);
        }
        OnPropertyChanged(nameof(IsEmpty));
        SyncSelection();
    }

    void SyncSelection()
    {
        var selection = _model.Selection;
        foreach (var item in Items) item.IsSelected = selection.Contains(item.Id);
    }

    // MARK: - Selection

    /// Selects the given layers (the list's selection changed).
    public void Select(IEnumerable<Guid> ids)
    {
        var set = ids.ToHashSet();
        if (set.SetEquals(_model.Selection)) return;
        if (_model.EditingTextId is { } editing && !set.Contains(editing)) _model.EndTextEditing(commit: true);
        _model.Selection = set;
    }

    /// Row indices (top-first) of the given layers, in list order.
    public IReadOnlyList<int> RowsOf(IEnumerable<Guid> ids)
    {
        var set = ids.ToHashSet();
        return Items.Select((item, row) => (item, row)).Where(p => set.Contains(p.item.Id)).Select(p => p.row).ToList();
    }

    // MARK: - Row actions

    public void Rename(Guid id, string name) => _model.Rename(id, name);

    /// Shows the name field on one row (and closes it on any other).
    public void BeginRename(Guid id)
    {
        foreach (var item in Items)
        {
            if (item.Id == id)
            {
                item.RenameText = item.Name;
                item.IsRenaming = true;
            }
            else
            {
                item.IsRenaming = false;
            }
        }
    }

    /// Renames the layer to what was typed (empty names are ignored) and closes the field.
    public void CommitRename(Guid id)
    {
        if (!_byId.TryGetValue(id, out var item) || !item.IsRenaming) return;
        item.IsRenaming = false;
        if (item.RenameText != item.Name) Rename(id, item.RenameText);
    }

    /// Closes the name field without renaming.
    public void CancelRename(Guid id)
    {
        if (_byId.TryGetValue(id, out var item)) item.IsRenaming = false;
    }

    public void ToggleLocked(Guid id) => _model.ToggleLocked(id);

    public void ToggleHidden(Guid id) => _model.ToggleHidden(id);

    /// The layers a context-menu command on <paramref name="id"/> acts on: the whole selection when
    /// the row is part of it, otherwise just that row (which becomes the selection).
    public void Target(Guid id)
    {
        if (!_model.Selection.Contains(id)) _model.Select(id);
    }

    /// Duplicates the selection (or the row, if it isn't selected).
    public void Duplicate(Guid id)
    {
        Target(id);
        _model.DuplicateSelection();
    }

    /// Deletes the selection (or the row, if it isn't selected).
    public void Delete(Guid id)
    {
        Target(id);
        _model.DeleteSelection();
    }

    // MARK: - Reordering

    /// Moves the rows at <paramref name="rows"/> so they end up just above the row that is at
    /// <paramref name="destinationRow"/> now (<see cref="Items"/>.Count = the bottom of the list).
    public void Move(IEnumerable<int> rows, int destinationRow)
    {
        var list = rows.Distinct().Order().ToList();
        if (list.Count == 0) return;
        // Dropping a contiguous block onto itself changes nothing; don't record an undo step.
        bool contiguous = list[^1] - list[0] == list.Count - 1;
        if (contiguous && destinationRow >= list[0] && destinationRow <= list[^1] + 1) return;
        _model.MoveLayerInTopFirstList(list, destinationRow);
    }

    /// The insertion row for a drop on <paramref name="targetRow"/>: above it when the pointer is in
    /// its top half, below it otherwise. A drop past the last row goes to the bottom.
    public static int DropRow(int targetRow, bool lowerHalf, int rowCount) =>
        targetRow < 0 ? rowCount : Math.Clamp(lowerHalf ? targetRow + 1 : targetRow, 0, rowCount);

    /// Moves the selected layers up (Alt+Up: Bring Forward), down (Alt+Down: Send Backward), to
    /// the top (Alt+Home) or to the bottom (Alt+End) of the stack.
    public void MoveSelection(ArrangeOrder order) => _model.Arrange(order);

    // MARK: - Thumbnails

    void ScheduleThumbnail(LayerItem item, Element element, Design design)
    {
        var picture = PanelPreviews.ThumbnailElement(element);
        // Images also depend on their asset bytes, which never change for an id.
        if (item.DrawnElement is { } drawn && drawn == picture) return;
        item.DrawnElement = picture;
        int version = ++item.Version;
        if (!_renderInBackground)
        {
            item.Thumbnail = Render(picture, design);
            return;
        }
        lock (_queueGate)
        {
            _pending[item.Id] = (picture, version, design);
            if (_workerRunning) return;
            _workerRunning = true;
        }
        _ = Task.Run(DrainQueue);
    }

    object? Render(Element element, Design design)
    {
        try
        {
            var image = PanelPreviews.LayerThumbnail(element, design.Assets);
            if (image is null) return null;
            var converted = _convert(image);
            // Keep the image only when the row holds it itself.
            if (!ReferenceEquals(converted, image)) image.Dispose();
            return converted;
        }
        catch (Exception)
        {
            return null; // the row shows its kind's icon instead
        }
    }

    void DrainQueue()
    {
        while (true)
        {
            Guid id;
            (Element Element, int Version, Design Design) job;
            lock (_queueGate)
            {
                if (_disposed || _pending.Count == 0)
                {
                    _workerRunning = false;
                    return;
                }
                (id, job) = _pending.First();
                _pending.Remove(id);
            }
            var picture = Render(job.Element, job.Design);
            Post(() =>
            {
                if (_byId.TryGetValue(id, out var item) && item.Version == job.Version) item.Thumbnail = picture;
            });
        }
    }

    void Post(Action action)
    {
        if (_uiContext is { } context) context.Post(_ => action(), null);
        else action();
    }

    public void Dispose()
    {
        Detach();
        lock (_queueGate)
        {
            _disposed = true;
            _pending.Clear();
        }
    }
}

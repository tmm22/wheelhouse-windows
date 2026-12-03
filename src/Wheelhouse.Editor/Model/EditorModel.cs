using CommunityToolkit.Mvvm.ComponentModel;
using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// Live state of one open design window: the design itself, the selection and all editing operations.
/// Every change goes through <see cref="Perform"/> or an interaction, which keeps undo and the
/// document's edited state correct.
///
/// The model belongs to the UI thread (like the Mac version's main-actor model). Committed
/// <see cref="Design"/> instances are never changed afterwards — every edit works on a copy — so a
/// design read from <see cref="Design"/> can be handed to a background thread for saving or
/// rendering, and undo can keep it as a snapshot. Treat it as read-only.
public sealed partial class EditorModel : ObservableObject
{
    /// Changes with the same coalescing key made within this time merge into one undo step.
    public static readonly TimeSpan CoalescingWindow = TimeSpan.FromSeconds(1.5);
    /// How long a toast stays visible.
    public static readonly TimeSpan ToastDuration = TimeSpan.FromSeconds(2.6);

    static readonly IReadOnlySet<Guid> NoIds = new HashSet<Guid>();

    readonly SynchronizationContext? _uiContext;

    Design _design;
    IReadOnlySet<Guid> _selection = NoIds;
    Guid? _editingTextId;
    double _zoom = 1;
    bool _snappingEnabled;
    SidebarTab _sidebarTab = SidebarTab.Brand;
    Guid? _cutoutElementId;
    bool _isExportSheetPresented;
    string? _toast;
    IReadOnlySet<Guid> _busyElementIds = NoIds;
    long _revision;

    (Design Design, IReadOnlySet<Guid> Selection)? _interactionSnapshot;
    bool _interactionChanged;
    string? _coalesceKey;
    DateTimeOffset _coalesceTime = DateTimeOffset.MinValue;
    CancellationTokenSource? _toastCancellation;

    public EditorModel(Design? design = null, EditorServices? services = null)
    {
        _design = design ?? new Design();
        Services = services ?? EditorServices.Default;
        _snappingEnabled = Services.Preferences.SnappingEnabled;
        _uiContext = SynchronizationContext.Current;
    }

    public EditorServices Services { get; }
    public Preferences Preferences => Services.Preferences;
    public UndoManager UndoManager { get; } = new();
    public CanvasCommands CanvasCommands { get; } = new();

    /// Supplies the centre of the visible canvas area in design coordinates (set by the canvas).
    public Func<PointD>? VisibleCenterProvider { get; set; }

    /// Raised once for every change to <see cref="Design"/> (edits, undo, redo, loading).
    public event EventHandler? DesignChanged;

    /// Raised when something needs the user's attention (failed imports, errors).
    public event EventHandler<EditorAlertEventArgs>? AlertRequested;

    // MARK: - State

    /// The design being edited. Read-only: change it through <see cref="Perform"/>,
    /// <see cref="Update"/>, <see cref="UpdateSelected"/> or an interaction.
    public Design Design => _design;

    /// Increases with every change to <see cref="Design"/>, including changes folded into an
    /// existing undo step (used by autosave to tell whether anything changed since the last write).
    public long Revision => _revision;

    /// Ids of the selected elements.
    public IReadOnlySet<Guid> Selection
    {
        get => _selection;
        set
        {
            var next = new HashSet<Guid>(value);
            if (next.SetEquals(_selection)) return;
            _selection = next;
            // Crop mode belongs to one selected image, adjust mode to one selected frame.
            if (_croppingImageId is { } cropping && !(next.Count == 1 && next.Contains(cropping))) CroppingImageId = null;
            if (_adjustingFrameId is { } adjusting && !(next.Count == 1 && next.Contains(adjusting))) AdjustingFrameId = null;
            OnPropertyChanged();
            NotifySelectionDerived();
        }
    }

    /// Element currently being edited in place on the canvas.
    public Guid? EditingTextId
    {
        get => _editingTextId;
        private set => SetProperty(ref _editingTextId, value);
    }

    /// Mirrors the canvas magnification (1 = 100%).
    public double Zoom
    {
        get => _zoom;
        set
        {
            if (SetProperty(ref _zoom, value)) CanvasCommands.ZoomDidChange?.Invoke(value);
        }
    }

    /// Snap to edges and centres while dragging. Starts from the saved setting; changing it saves it.
    public bool SnappingEnabled
    {
        get => _snappingEnabled;
        set
        {
            if (!SetProperty(ref _snappingEnabled, value)) return;
            Preferences.SnappingEnabled = value;
        }
    }

    public SidebarTab SidebarTab
    {
        get => _sidebarTab;
        set => SetProperty(ref _sidebarTab, value);
    }

    /// Image element shown in the Cut-out Studio.
    public Guid? CutoutElementId
    {
        get => _cutoutElementId;
        set => SetProperty(ref _cutoutElementId, value);
    }

    public bool IsExportSheetPresented
    {
        get => _isExportSheetPresented;
        set => SetProperty(ref _isExportSheetPresented, value);
    }

    /// Short-lived status text shown over the canvas.
    public string? Toast
    {
        get => _toast;
        private set => SetProperty(ref _toast, value);
    }

    /// Images with one-click background removal in progress.
    public IReadOnlySet<Guid> BusyElementIds
    {
        get => _busyElementIds;
        private set => SetProperty(ref _busyElementIds, value);
    }

    public MeasurementUnit Unit => _design.Unit;

    // MARK: - Undoable changes

    /// Applies a change as one undo step. Changes with the same <paramref name="coalesce"/> key made
    /// in quick succession (slider drags, colour picker updates, typing in fields) merge into a single step.
    /// <paramref name="change"/> receives a copy of the design to modify.
    public void Perform(string actionName, Action<Design> change, string? coalesce = null)
    {
        var before = _design;
        var beforeSelection = _selection;
        var after = before.Copy();
        change(after);
        if (after == before) return;
        FitTextHeights(after, before);
        SetDesign(after);
        PruneSelection();

        // During a drag or in-place text edit, changes fold into that interaction's undo step.
        if (_interactionSnapshot is not null)
        {
            _interactionChanged = true;
            return;
        }

        var now = Services.Time.GetUtcNow();
        if (coalesce is not null && coalesce == _coalesceKey && now - _coalesceTime < CoalescingWindow)
        {
            _coalesceTime = now;
            return;
        }
        _coalesceKey = coalesce;
        _coalesceTime = now;
        RegisterUndo(before, beforeSelection, actionName);
    }

    /// Changes one element (nothing happens if it no longer exists).
    public void Update(Guid id, string actionName, Action<Element> change, string? coalesce = null) =>
        Perform(actionName, design =>
        {
            if (design.FindElement(id) is { } element) change(element);
        }, coalesce is null ? null : $"{coalesce}-{id}");

    /// Changes every selected element.
    public void UpdateSelected(string actionName, Action<Element> change, string? coalesce = null)
    {
        var ids = _selection;
        var key = coalesce is null ? null : $"{coalesce}-{string.Join("", ids.Select(DesignJson.GuidString).Order(StringComparer.Ordinal))}";
        Perform(actionName, design =>
        {
            foreach (var element in design.Elements)
            {
                if (ids.Contains(element.Id)) change(element);
            }
        }, key);
    }

    /// Replaces the whole design as one undoable step (restoring a saved version).
    public void ReplaceDesign(Design design, string actionName)
    {
        EndTextEditing(commit: true);
        Perform(actionName, d =>
        {
            var source = design.Copy();
            d.FormatVersion = source.FormatVersion;
            d.Size = source.Size;
            d.Background = source.Background;
            d.Elements = source.Elements;
            d.Assets = source.Assets;
            d.Unit = source.Unit;
            d.Palette = source.Palette;
        });
    }

    /// Replaces the design without an undo step and forgets the undo history (opening or
    /// reverting a document).
    public void LoadDesign(Design design)
    {
        _interactionSnapshot = null;
        _interactionChanged = false;
        EditingTextId = null;
        SetDesign(design);
        Selection = NoIds;
        _coalesceKey = null;
        UndoManager.RemoveAllActions();
    }

    void RegisterUndo(Design old, IReadOnlySet<Guid> oldSelection, string actionName)
    {
        UndoManager.RegisterUndo(actionName, () =>
        {
            var current = _design;
            var currentSelection = _selection;
            EndTextEditing(commit: false);
            SetDesign(old);
            Selection = oldSelection;
            PruneSelection();
            _coalesceKey = null;
            RegisterUndo(current, currentSelection, actionName);
        });
    }

    /// Breaks coalescing so the next change starts a new undo step (call after saving, etc).
    public void BreakCoalescing() => _coalesceKey = null;

    /// Reverts the last step (Edit ▸ Undo). Undoing while text is being edited in place cancels the edit.
    public void Undo() => UndoManager.Undo();

    public void Redo() => UndoManager.Redo();

    // MARK: Interactions (drags, live text editing)

    public void BeginInteraction()
    {
        if (_interactionSnapshot is null)
        {
            _interactionSnapshot = (_design, _selection);
            _interactionChanged = false;
        }
    }

    public bool IsInteracting => _interactionSnapshot is not null;

    /// Live change during an interaction; recorded as one undo step by <see cref="EndInteraction"/>.
    public void UpdateInteraction(Action<Design> change)
    {
        var before = _design;
        var after = before.Copy();
        change(after);
        if (after == before) return;
        FitTextHeights(after, before);
        SetDesign(after);
        _interactionChanged = true;
    }

    public void EndInteraction(string actionName)
    {
        if (_interactionSnapshot is not { } snapshot) return;
        _interactionSnapshot = null;
        _coalesceKey = null;
        if (_interactionChanged) RegisterUndo(snapshot.Design, snapshot.Selection, actionName);
        _interactionChanged = false;
    }

    public void CancelInteraction()
    {
        if (_interactionSnapshot is not { } snapshot) return;
        _interactionSnapshot = null;
        SetDesign(snapshot.Design);
        Selection = snapshot.Selection;
        _interactionChanged = false;
    }

    /// Text boxes grow and shrink with their content. Curved text's box is its arc's own size,
    /// kept centred where it was; text that has just been straightened goes back to one unwrapped
    /// line (at most nine tenths of the artboard wide), also about the same centre. The Mac's
    /// fitTextHeights.
    void FitTextHeights(Design design, Design old)
    {
        var oldById = new Dictionary<Guid, Element>();
        foreach (var element in old.Elements) oldById.TryAdd(element.Id, element);
        var metrics = Services.TextMetrics;
        foreach (var element in design.Elements)
        {
            if (element.Content is not TextContent text) continue;
            oldById.TryGetValue(element.Id, out var previous);
            if (previous is not null && previous.Content == element.Content && previous.Frame.Width == element.Frame.Width) continue;
            if (text.IsCurved)
            {
                var size = metrics.LayoutSize(text, element.Frame.Width);
                if (Math.Abs(size.Width - element.Frame.Width) > 0.01 || Math.Abs(size.Height - element.Frame.Height) > 0.01)
                {
                    var center = element.Center;
                    element.Frame = new RectD(element.Frame.Origin, size);
                    element.Center = center;
                }
                continue;
            }
            if (previous?.Content is TextContent { IsCurved: true })
            {
                var natural = metrics.NaturalSize(text);
                double width = Math.Min(natural.Width + text.FontSize * 0.5, Math.Max(design.Size.Width * 0.9, text.FontSize * 2));
                var center = element.Center;
                element.Frame = new RectD(element.Frame.Origin, new SizeD(width, metrics.LayoutSize(text, width).Height));
                element.Center = center;
                continue;
            }
            double height = metrics.LayoutSize(text, element.Frame.Width).Height;
            if (Math.Abs(height - element.Frame.Height) > 0.01)
            {
                // Keep the top edge in place (in the element's rotated space).
                var topCenterBefore = new PointD(element.Frame.Width / 2, 0).Applying(element.Transform);
                var frame = element.Frame;
                frame.Height = height;
                element.Frame = frame;
                var topCenterAfter = new PointD(element.Frame.Width / 2, 0).Applying(element.Transform);
                frame.X += topCenterBefore.X - topCenterAfter.X;
                frame.Y += topCenterBefore.Y - topCenterAfter.Y;
                element.Frame = frame;
            }
        }
    }

    void SetDesign(Design design)
    {
        if (ReferenceEquals(_design, design)) return;
        _design = design;
        _revision++;
        OnPropertyChanged(nameof(Design));
        OnPropertyChanged(nameof(Revision));
        OnPropertyChanged(nameof(Unit));
        OnPropertyChanged(nameof(ColorsInUse));
        NotifySelectionDerived();
        EndCroppingIfGone();
        EndAdjustingIfGone();
        DesignChanged?.Invoke(this, EventArgs.Empty);
    }

    // MARK: - Selection

    public IReadOnlyList<Element> SelectedElements => _design.Elements.Where(e => _selection.Contains(e.Id)).ToList();

    public bool HasSelection => _selection.Count > 0;

    /// The selected element when exactly one is selected.
    public Element? SingleSelection =>
        _selection.Count == 1 ? _design.FindElement(_selection.First()) : null;

    /// True when something is selected and all of it is locked ("Unlock" rather than "Lock").
    public bool IsSelectionLocked
    {
        get
        {
            var selected = SelectedElements;
            return selected.Count > 0 && selected.All(e => e.IsLocked);
        }
    }

    public void Select(Guid? id, bool extending = false)
    {
        if (_editingTextId is not null && _editingTextId != id) EndTextEditing(commit: true);
        if (id is not { } value)
        {
            if (!extending) Selection = NoIds;
            return;
        }
        if (extending)
        {
            var next = new HashSet<Guid>(_selection);
            if (!next.Remove(value)) next.Add(value);
            Selection = next;
        }
        else
        {
            Selection = new HashSet<Guid> { value };
        }
    }

    public void SelectAll()
    {
        EndTextEditing(commit: true);
        Selection = _design.Elements.Where(e => !e.IsHidden).Select(e => e.Id).ToHashSet();
    }

    public void DeselectAll()
    {
        EndTextEditing(commit: true);
        Selection = NoIds;
    }

    /// Drops ids of elements that no longer exist.
    public void PruneSelection()
    {
        var ids = _design.Elements.Select(e => e.Id).ToHashSet();
        if (!_selection.All(ids.Contains)) Selection = _selection.Where(ids.Contains).ToHashSet();
        if (_editingTextId is { } editing && !ids.Contains(editing)) EditingTextId = null;
    }

    /// Union of the selected elements' (rotated) bounding boxes, or null with nothing selected.
    public RectD? SelectionBounds
    {
        get
        {
            var boxes = SelectedElements.Select(e => e.BoundingBox).ToList();
            if (boxes.Count == 0) return null;
            return boxes.Skip(1).Aggregate(boxes[0], (a, b) => a.Union(b));
        }
    }

    /// Tab / Shift-Tab walks through the visible elements (keyboard-only selection). Returns the
    /// newly selected element so the canvas can scroll to it.
    public Element? SelectNext(bool backwards)
    {
        var visible = _design.Elements.Where(e => !e.IsHidden).ToList();
        if (visible.Count == 0) return null;
        int? current = SingleSelection is { } single ? visible.FindIndex(e => e.Id == single.Id) : null;
        int next = current is { } c && c >= 0
            ? (c + (backwards ? -1 : 1) + visible.Count) % visible.Count
            : backwards ? visible.Count - 1 : 0;
        Select(visible[next].Id);
        return visible[next];
    }

    void NotifySelectionDerived()
    {
        OnPropertyChanged(nameof(SelectedElements));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SingleSelection));
        OnPropertyChanged(nameof(IsSelectionLocked));
        OnPropertyChanged(nameof(SelectionBounds));
    }

    // MARK: - Text editing

    public void BeginTextEditing(Guid id)
    {
        if (_design.FindElement(id) is not { Kind: ElementKind.Text, IsLocked: false }) return;
        Selection = new HashSet<Guid> { id };
        EditingTextId = id;
        BeginInteraction();
    }

    /// Ends in-place text editing; the canvas commits the text before this returns.
    public void EndTextEditing(bool commit)
    {
        if (_editingTextId is not { } id) return;
        CanvasCommands.CommitTextEditing?.Invoke();
        EditingTextId = null;
        if (commit)
        {
            // Remove text boxes left empty.
            if (_design.FindElement(id) is { Content: TextContent text } && string.IsNullOrWhiteSpace(text.Text))
            {
                UpdateInteraction(d => d.Elements.RemoveAll(e => e.Id == id));
                Selection = _selection.Where(s => s != id).ToHashSet();
            }
            EndInteraction("Edit Text");
        }
        else
        {
            CancelInteraction();
        }
    }

    // MARK: - Feedback

    /// Shows a short status message over the canvas for a couple of seconds.
    public void ShowToast(string message)
    {
        Toast = message;
        _toastCancellation?.Cancel();
        var cancellation = _toastCancellation = new CancellationTokenSource();
        _ = HideToastLater(cancellation.Token);
    }

    async Task HideToastLater(CancellationToken token)
    {
        try
        {
            await Task.Delay(ToastDuration, Services.Time, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        RunOnUiContext(() =>
        {
            if (!token.IsCancellationRequested) Toast = null;
        });
    }

    /// Reports an error to the user.
    public void PresentError(Exception error) => PresentAlert(EditorAlert.From(error));

    public void PresentAlert(EditorAlert alert) => AlertRequested?.Invoke(this, new EditorAlertEventArgs(alert));

    /// Runs <paramref name="action"/> on the thread that created the model: queued after the
    /// current work when there is a UI synchronisation context, otherwise straight away.
    void PostToUi(Action action)
    {
        if (_uiContext is { } context) context.Post(_ => action(), null);
        else action();
    }

    void RunOnUiContext(Action action)
    {
        if (_uiContext is { } context && SynchronizationContext.Current != context) context.Post(_ => action(), null);
        else action();
    }
}

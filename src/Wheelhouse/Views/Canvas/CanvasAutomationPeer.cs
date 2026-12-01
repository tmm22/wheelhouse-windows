using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using Wheelhouse.Core;
using Wheelhouse.Editor;

namespace Wheelhouse.Views.Canvas;

/// What Narrator and other UI Automation clients see of the canvas (the Mac's VoiceOver layout
/// area): a "design canvas" whose children are the visible elements, top-most first, each with its
/// name, kind, lock state and position. Elements can be selected, added to the selection and
/// scrolled into view from the screen reader, and selection changes are reported.
sealed class CanvasAutomationPeer(CanvasView owner) : FrameworkElementAutomationPeer(owner), ISelectionProvider
{
    readonly Dictionary<Guid, CanvasElementAutomationPeer> _elements = [];
    List<Guid> _lastIds = [];

    internal CanvasView Canvas => (CanvasView)Owner;
    EditorModel Model => Canvas.Model;

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;
    protected override string GetLocalizedControlTypeCore() => "design canvas";
    protected override string GetClassNameCore() => nameof(CanvasView);
    protected override bool IsKeyboardFocusableCore() => true;

    protected override string GetNameCore()
    {
        var name = base.GetNameCore();
        return string.IsNullOrEmpty(name) ? "Design canvas" : name;
    }

    protected override string GetItemStatusCore()
    {
        var size = Model.Design.Size;
        var unit = Model.Unit;
        return $"{NumberFormat.Format(unit.FromPixels(size.Width), unit.Decimals())} by " +
               $"{NumberFormat.Format(unit.FromPixels(size.Height), unit.Decimals())} {unit.Symbol()}, " +
               $"{Model.Design.Elements.Count} elements. {CanvasDescriptions.Selection(Model)}";
    }

    protected override List<AutomationPeer> GetChildrenCore()
    {
        var children = new List<AutomationPeer>();
        var visible = new HashSet<Guid>();
        var elements = Model.Design.Elements;
        for (int i = elements.Count - 1; i >= 0; i--)
        {
            var element = elements[i];
            if (element.IsHidden) continue;
            visible.Add(element.Id);
            if (!_elements.TryGetValue(element.Id, out var peer))
            {
                peer = new CanvasElementAutomationPeer(this, element.Id);
                _elements[element.Id] = peer;
            }
            children.Add(peer);
        }
        foreach (var gone in _elements.Keys.Where(id => !visible.Contains(id)).ToList()) _elements.Remove(gone);
        // The text box, scroll bars and toast.
        if (base.GetChildrenCore() is { } own) children.AddRange(own);
        return children;
    }

    public override object GetPattern(PatternInterface patternInterface) =>
        patternInterface == PatternInterface.Selection ? this : base.GetPattern(patternInterface);

    /// Narrator's touch and mouse exploration: the element under the point.
    protected override AutomationPeer GetPeerFromPointCore(Point point)
    {
        if (PresentationSource.FromVisual(Canvas) is not null)
        {
            var local = Canvas.PointFromScreen(point);
            var design = Canvas.ViewToDesign(local);
            if (Canvas.Controller.ElementAt(design) is { } element && PeerFor(element.Id) is { } peer) return peer;
        }
        return base.GetPeerFromPointCore(point);
    }

    internal CanvasElementAutomationPeer? PeerFor(Guid id)
    {
        GetChildren();
        return _elements.GetValueOrDefault(id);
    }

    internal IRawElementProviderSimple ProviderFor(AutomationPeer peer) => ProviderFromPeer(peer);

    /// The design changed: if elements were added, removed, shown, hidden or reordered, the
    /// children are rebuilt (not on every frame of a drag, which only moves them).
    internal void DesignChanged()
    {
        var ids = Model.Design.Elements.Where(e => !e.IsHidden).Select(e => e.Id).ToList();
        if (ids.SequenceEqual(_lastIds)) return;
        _lastIds = ids;
        ResetChildrenCache();
    }

    /// Reports the new selection: the newly selected element, or that the selection changed.
    internal void SelectionChanged()
    {
        var selection = Model.Selection;
        if (selection.Count == 1 && ListenerExists(AutomationEvents.SelectionItemPatternOnElementSelected) &&
            PeerFor(selection.First()) is { } selected)
        {
            selected.RaiseAutomationEvent(AutomationEvents.SelectionItemPatternOnElementSelected);
        }
        else if (ListenerExists(AutomationEvents.SelectionPatternOnInvalidated))
        {
            RaiseAutomationEvent(AutomationEvents.SelectionPatternOnInvalidated);
        }
    }

    // MARK: ISelectionProvider

    public bool CanSelectMultiple => true;
    public bool IsSelectionRequired => false;

    public IRawElementProviderSimple[] GetSelection() =>
        Model.Selection.Select(PeerFor).OfType<CanvasElementAutomationPeer>().Select(ProviderFromPeer).ToArray();
}

/// One element on the canvas, for UI Automation. It has no WPF element of its own: its name,
/// kind and bounds come from the model, and selecting it selects the element.
sealed class CanvasElementAutomationPeer(CanvasAutomationPeer canvas, Guid id) : AutomationPeer, ISelectionItemProvider, IScrollItemProvider
{
    CanvasView View => canvas.Canvas;
    EditorModel Model => View.Model;
    Element? Element => Model.Design.FindElement(id);

    protected override string GetNameCore() =>
        Element is { } e ? (e.Name.Length > 0 ? e.Name : CanvasDescriptions.KindName(e.Kind)) : "";

    protected override string GetLocalizedControlTypeCore() =>
        Element is { } e ? CanvasDescriptions.KindName(e.Kind) : "element";

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;
    protected override string GetAutomationIdCore() => DesignJson.GuidString(id);
    protected override string GetClassNameCore() => "CanvasElement";
    protected override string GetItemTypeCore() => GetLocalizedControlTypeCore();

    /// "Selected, locked, x 100 px, y 40 px, 300 by 200 px".
    protected override string GetItemStatusCore()
    {
        if (Element is not { } e) return "";
        var parts = new List<string>();
        if (Model.Selection.Contains(id)) parts.Add("selected");
        if (e.IsLocked) parts.Add("locked");
        parts.Add(CanvasDescriptions.Geometry(e, Model.Unit));
        return string.Join(", ", parts);
    }

    protected override string GetHelpTextCore() => Element is { Kind: ElementKind.Text } ? "Press Enter to edit the text." : "";
    protected override string GetAcceleratorKeyCore() => "";
    protected override string GetAccessKeyCore() => "";
    protected override AutomationPeer? GetLabeledByCore() => null;
    protected override AutomationOrientation GetOrientationCore() => AutomationOrientation.None;
    protected override List<AutomationPeer>? GetChildrenCore() => null;
    protected override bool HasKeyboardFocusCore() => View.IsKeyboardFocused && Model.Selection.Count == 1 && Model.Selection.Contains(id);
    protected override bool IsContentElementCore() => true;
    protected override bool IsControlElementCore() => true;
    protected override bool IsEnabledCore() => true;
    protected override bool IsKeyboardFocusableCore() => true;
    protected override bool IsPasswordCore() => false;
    protected override bool IsRequiredForFormCore() => false;

    protected override bool IsOffscreenCore() =>
        Element is not { } e || !View.Controller.Viewport.VisibleRect.Intersects(e.BoundingBox);

    /// The element's on-screen bounds in physical screen pixels.
    protected override Rect GetBoundingRectangleCore()
    {
        if (Element is not { } e || PresentationSource.FromVisual(View) is null) return Rect.Empty;
        var box = e.BoundingBox;
        var topLeft = View.DesignToScreen(box.Origin);
        var bottomRight = View.DesignToScreen(new PointD(box.MaxX, box.MaxY));
        return new Rect(topLeft, bottomRight);
    }

    protected override Point GetClickablePointCore() =>
        Element is { } e && PresentationSource.FromVisual(View) is not null ? View.DesignToScreen(e.Center) : new Point(double.NaN, double.NaN);

    protected override void SetFocusCore()
    {
        Model.Select(id);
        View.FocusCanvas();
    }

    public override object? GetPattern(PatternInterface patternInterface) =>
        patternInterface is PatternInterface.SelectionItem or PatternInterface.ScrollItem ? this : null;

    // MARK: ISelectionItemProvider

    public bool IsSelected => Model.Selection.Contains(id);

    public IRawElementProviderSimple SelectionContainer => canvas.ProviderFor(canvas);

    public void Select()
    {
        Model.Select(id);
        View.Controller.ScrollToSelection();
    }

    public void AddToSelection()
    {
        if (!IsSelected) Model.Select(id, extending: true);
    }

    public void RemoveFromSelection()
    {
        if (IsSelected) Model.Select(id, extending: true);
    }

    // MARK: IScrollItemProvider

    public void ScrollIntoView()
    {
        if (Element is { } e) View.Controller.Viewport.ScrollToVisible(e.BoundingBox.InsetBy(-40, -40));
    }
}

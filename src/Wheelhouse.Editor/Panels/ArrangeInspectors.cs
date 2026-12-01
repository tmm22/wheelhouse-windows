using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Wheelhouse.Core;

namespace Wheelhouse.Editor.Panels;

/// A measurement unit as the Units menu lists it.
public sealed record UnitOption(MeasurementUnit Unit, string Label);

/// A group of the "Choose a size…" menu ("Print", "Social"…).
public sealed record CanvasPresetGroup(string Name, IReadOnlyList<CanvasPresetOption> Presets);

/// One size in the "Choose a size…" menu: "A4 portrait — 210 × 297 mm".
public sealed record CanvasPresetOption(CanvasPreset Preset)
{
    public string Title => $"{Preset.Name} — {Preset.SizeLabel}";
}

/// Canvas size, units, orientation and background: what the inspector shows with nothing selected.
public sealed class CanvasInspectorViewModel : InspectorSectionViewModel
{
    bool _keepProportions;

    public CanvasInspectorViewModel(EditorModel model) : base(model)
    {
        ApplyPresetCommand = new RelayCommand<CanvasPreset>(preset => { if (preset is not null) Model.ApplyPreset(preset); });
        SwapOrientationCommand = new RelayCommand(Model.SwapOrientation);
    }

    public static IReadOnlyList<UnitOption> UnitOptions { get; } =
        MeasurementUnitExtensions.All.Select(u => new UnitOption(u, u.Label())).ToList();

    /// Presets grouped as the Mac's size menu groups them (alphabetical groups).
    public static IReadOnlyList<CanvasPresetGroup> PresetGroups { get; } =
        CanvasPreset.Groups.Select(g => new CanvasPresetGroup(g, CanvasPreset.All.Where(p => p.Group == g)
                                                                                  .Select(p => new CanvasPresetOption(p)).ToList())).ToList();

    public ICommand ApplyPresetCommand { get; }
    public ICommand SwapOrientationCommand { get; }

    /// Width and height show the unit after the number ("210 mm"), as on the Mac.
    public NumberDisplay SizeDisplay => NumberDisplay.Length(Unit, showSuffix: true);
    public string UnitSymbol => Unit.Symbol();

    /// Width in the design's unit.
    public double Width
    {
        get => Unit.FromPixels(Model.Design.Size.Width);
        set => Model.SetCanvasWidth(Unit.ToPixels(value), _keepProportions);
    }

    /// Height in the design's unit.
    public double Height
    {
        get => Unit.FromPixels(Model.Design.Size.Height);
        set => Model.SetCanvasHeight(Unit.ToPixels(value), _keepProportions);
    }

    /// Changing one side changes the other to match (not saved; off for every window, as on the Mac).
    public bool KeepProportions
    {
        get => _keepProportions;
        set => SetProperty(ref _keepProportions, value);
    }

    public MeasurementUnit SelectedUnit
    {
        get => Model.Unit;
        set
        {
            if (value != Model.Unit) Model.SetUnit(value);
        }
    }

    /// No background colour (exports keep transparency in PNG and SVG).
    public bool IsTransparent
    {
        get => Model.Design.Background is null;
        set
        {
            if (value != IsTransparent) Model.SetBackground(value ? null : RGBAColor.White);
        }
    }

    public bool HasBackground => !IsTransparent;

    public RGBAColor BackgroundColor
    {
        get => Model.Design.Background ?? RGBAColor.White;
        set => Model.SetBackground(value.WithAlpha(1));
    }
}

/// The selected element's kind, name and lock state at the top of the inspector.
public sealed class ElementHeaderViewModel(EditorModel model) : ElementInspectorViewModel(model)
{
    public ElementKind Kind => Element?.Kind ?? ElementKind.Shape;
    public string Name => Element?.Name ?? "";
    public bool IsLocked => Element?.IsLocked == true;

    /// Renames the layer (when the name field is committed; empty names are ignored).
    public void Rename(string name) => WithId(id => Model.Rename(id, name));
}

/// Position, size, rotation, flipping, locking, alignment, nudging and layer order for one or
/// more elements (the Mac's ArrangeInspector).
public sealed class ArrangeViewModel : InspectorSectionViewModel
{
    IReadOnlyList<Element> _elements = [];
    double _nudgeStep = 1;

    public ArrangeViewModel(EditorModel model) : base(model)
    {
        RotateLeftCommand = new RelayCommand(() => Model.RotateSelection(-90));
        RotateRightCommand = new RelayCommand(() => Model.RotateSelection(90));
        FlipHorizontalCommand = new RelayCommand(() => Model.Flip(horizontal: true));
        FlipVerticalCommand = new RelayCommand(() => Model.Flip(horizontal: false));
        ToggleLockCommand = new RelayCommand(Model.ToggleLock);
        AlignCommand = new RelayCommand<AlignEdge>(Model.Align);
        DistributeHorizontallyCommand = new RelayCommand(() => Model.Distribute(horizontally: true));
        DistributeVerticallyCommand = new RelayCommand(() => Model.Distribute(horizontally: false));
        NudgeUpCommand = new RelayCommand(() => Nudge(0, -1));
        NudgeDownCommand = new RelayCommand(() => Nudge(0, 1));
        NudgeLeftCommand = new RelayCommand(() => Nudge(-1, 0));
        NudgeRightCommand = new RelayCommand(() => Nudge(1, 0));
        ArrangeCommand = new RelayCommand<ArrangeOrder>(Model.Arrange);
        DuplicateCommand = new RelayCommand(() => Model.DuplicateSelection());
        DeleteCommand = new RelayCommand(Model.DeleteSelection);
    }

    public ICommand RotateLeftCommand { get; }
    public ICommand RotateRightCommand { get; }
    public ICommand FlipHorizontalCommand { get; }
    public ICommand FlipVerticalCommand { get; }
    public ICommand ToggleLockCommand { get; }
    public ICommand AlignCommand { get; }
    public ICommand DistributeHorizontallyCommand { get; }
    public ICommand DistributeVerticallyCommand { get; }
    public ICommand NudgeUpCommand { get; }
    public ICommand NudgeDownCommand { get; }
    public ICommand NudgeLeftCommand { get; }
    public ICommand NudgeRightCommand { get; }
    public ICommand ArrangeCommand { get; }
    public ICommand DuplicateCommand { get; }
    public ICommand DeleteCommand { get; }

    internal void Show(IReadOnlyList<Element> elements)
    {
        _elements = elements;
        Refresh();
    }

    Element? Single => _elements.Count == 1 ? _elements[0] : null;
    Guid SingleId => Single?.Id ?? Guid.Empty;

    /// Position and size fields show only for a single element.
    public bool IsSingle => Single is not null;

    /// Everything selected is locked: position, alignment and nudging are unavailable.
    public bool IsLocked => _elements.Count > 0 && _elements.All(e => e.IsLocked);
    public bool IsUnlocked => !IsLocked;
    public bool CanEditPosition => IsSingle && !IsLocked;

    public NumberDisplay LengthDisplay => NumberDisplay.Length(Unit);

    /// X of the element's (unrotated) box, in the design's unit.
    public double X
    {
        get => Unit.FromPixels(Single?.Frame.MinX ?? 0);
        set { if (IsSingle) Model.SetX(SingleId, Unit.ToPixels(value)); }
    }

    public double Y
    {
        get => Unit.FromPixels(Single?.Frame.MinY ?? 0);
        set { if (IsSingle) Model.SetY(SingleId, Unit.ToPixels(value)); }
    }

    public double Width
    {
        get => Unit.FromPixels(Single?.Frame.Width ?? 0);
        set { if (IsSingle) Model.SetWidth(SingleId, Unit.ToPixels(value)); }
    }

    public double Height
    {
        get => Unit.FromPixels(Single?.Frame.Height ?? 0);
        set { if (IsSingle) Model.SetHeight(SingleId, Unit.ToPixels(value)); }
    }

    /// Text boxes get their height from their text.
    public bool IsHeightEditable => CanEditPosition && Single?.Kind != ElementKind.Text;

    /// Smallest width or height a field accepts, in the design's unit (the Mac's 0.01).
    public static double MinimumSize => 0.01;

    public double Rotation
    {
        get => Single?.Rotation ?? 0;
        set { if (IsSingle) Model.SetRotation(SingleId, value); }
    }

    /// "Proportions are kept (px). Shift-drag a corner to stretch." or "Values in millimetres."
    public string SizeCaption => Single is { } element && EditorModel.KeepsAspect(element)
        ? $"Proportions are kept ({Unit.Symbol()}). Shift-drag a corner to stretch."
        : $"Values in {Unit.Label().ToLowerInvariant()}.";

    /// "Lock" or "Unlock" for the lock button.
    public string LockTitle => IsLocked ? "Unlock" : "Lock";

    public string AlignCaption => _elements.Count == 1 ? "Aligns to the canvas." : "Aligns to the selection.";

    /// Space evenly needs three or more elements.
    public bool CanDistribute => _elements.Count >= 3;

    /// Distance per nudge, in the design's unit.
    public static IReadOnlyList<double> NudgeSteps { get; } = [1, 5, 10, 50];

    public double NudgeStep
    {
        get => _nudgeStep;
        set => SetProperty(ref _nudgeStep, value);
    }

    /// "Distance per click, in pixels".
    public string NudgeHelp => $"Distance per click, in {Unit.Label().ToLowerInvariant()}";

    /// Moves the selection by one nudge step in the given direction.
    public void Nudge(int dx, int dy)
    {
        double px = Unit.ToPixels(_nudgeStep);
        Model.Nudge(dx * px, dy * px);
    }
}

/// Opacity and drop shadow of one element (the Mac's EffectsInspector).
public sealed class EffectsViewModel(EditorModel model) : ElementInspectorViewModel(model)
{
    public double Opacity
    {
        get => Element?.Opacity ?? 1;
        set => WithId(id => Model.SetOpacity(id, value));
    }

    public bool HasShadow
    {
        get => Element?.Shadow is not null;
        set
        {
            if (value != HasShadow) WithId(id => Model.SetShadowEnabled(id, value));
        }
    }

    public RGBAColor ShadowColor
    {
        get => Element?.Shadow?.Color ?? RGBAColor.FromWhite(0, 0.35);
        set => WithId(id => Model.SetShadowColor(id, value));
    }

    public double ShadowBlur
    {
        get => Element?.Shadow?.Blur ?? 0;
        set => WithId(id => Model.SetShadowBlur(id, value));
    }

    public double ShadowOffsetX
    {
        get => Element?.Shadow?.OffsetX ?? 0;
        set => WithId(id => Model.SetShadowOffsetX(id, value));
    }

    public double ShadowOffsetY
    {
        get => Element?.Shadow?.OffsetY ?? 0;
        set => WithId(id => Model.SetShadowOffsetY(id, value));
    }
}

/// One opacity slider for a multiple selection; it shows the most opaque element's opacity.
public sealed class MultiOpacityViewModel(EditorModel model) : InspectorSectionViewModel(model)
{
    IReadOnlyList<Element> _elements = [];

    internal void Show(IReadOnlyList<Element> elements)
    {
        _elements = elements;
        Refresh();
    }

    public double Opacity
    {
        get => _elements.Count > 0 ? _elements.Max(e => e.Opacity) : 1;
        set => Model.SetSelectedOpacity(value);
    }
}

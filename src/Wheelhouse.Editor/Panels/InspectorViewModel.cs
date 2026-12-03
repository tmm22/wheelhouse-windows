using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Wheelhouse.Core;

namespace Wheelhouse.Editor.Panels;

/// The inspector's sections. Which ones show depends on the selection (see <see cref="InspectorLayout"/>).
[Flags]
public enum InspectorSections
{
    None = 0,
    /// Canvas size, background and tips (nothing selected).
    Canvas = 1 << 0,
    /// Kind icon, layer name and lock indicator (one element selected).
    Header = 1 << 1,
    Text = 1 << 2,
    Shape = 1 << 3,
    Image = 1 << 4,
    Vector = 1 << 5,
    /// Position, size, rotation, align, nudge and layer order.
    Arrange = 1 << 6,
    /// Opacity and drop shadow (one element).
    Effects = 1 << 7,
    /// "3 items selected".
    MultiHeader = 1 << 8,
    /// Font and colour for every selected text element.
    MultiText = 1 << 9,
    /// One opacity slider for the whole selection.
    MultiOpacity = 1 << 10,
    /// Photo, shape, border, mat and caption, finishing touches and cut lines of a frame.
    Frame = 1 << 11,
}

/// Which inspector sections a selection gets, exactly as the Mac's InspectorView decides.
public static class InspectorLayout
{
    public static InspectorSections For(IReadOnlyList<Element> selected)
    {
        if (selected.Count == 0) return InspectorSections.Canvas;
        if (selected.Count == 1)
        {
            var content = selected[0].Kind switch
            {
                ElementKind.Text => InspectorSections.Text,
                ElementKind.Shape => InspectorSections.Shape,
                ElementKind.Image => InspectorSections.Image,
                ElementKind.Frame => InspectorSections.Frame,
                _ => InspectorSections.Vector,
            };
            return InspectorSections.Header | content | InspectorSections.Arrange | InspectorSections.Effects;
        }
        var multi = InspectorSections.MultiHeader | InspectorSections.Arrange | InspectorSections.MultiOpacity;
        if (selected.Any(e => e.Kind == ElementKind.Text)) multi |= InspectorSections.MultiText;
        return multi;
    }
}

/// The colours colour controls offer: brand colours (Wheelie Mods defaults plus those in the logo
/// library), neutrals, the design's own palette, colours already in use and recently picked ones.
/// One per window, shared by the sidebar and the inspector.
public sealed class ColorSources : ObservableObject
{
    readonly LogoLibraryModel? _library;
    bool _attached;

    public ColorSources(EditorModel model, LogoLibraryModel? library = null)
    {
        Model = model;
        _library = library;
        Attach();
    }

    public EditorModel Model { get; }
    Preferences Preferences => Model.Preferences;

    /// Brand blue and orange, then the colours used in the logo library.
    public IReadOnlyList<RGBAColor> Brand => BrandPalette.Colors(_library?.BrandColors ?? []);

    /// Brand colours then neutrals: the swatches under every colour control.
    public IReadOnlyList<RGBAColor> SwatchStrip => BrandPalette.SwatchStrip(_library?.BrandColors ?? []);

    /// Colours pinned to this design.
    public IReadOnlyList<RGBAColor> DocumentPalette => Model.Design.Palette;

    /// Every colour the design uses.
    public IReadOnlyList<RGBAColor> InUse => Model.ColorsInUse;

    /// Colours picked recently in the colour picker (kept between sessions).
    public IReadOnlyList<RGBAColor> Recent => Preferences.RecentColors;

    public bool IsInPalette(RGBAColor color) => Model.Design.Palette.Any(c => c.SwatchKey == color.WithAlpha(1).SwatchKey);

    public void AddToPalette(RGBAColor color) => Model.AddToPalette(color);

    public void RemoveFromPalette(RGBAColor color) => Model.RemoveFromPalette(color);

    /// Remembers a colour the user picked, for the picker's Recent row.
    public void NoteUsed(RGBAColor color) => Preferences.NoteColorUsed(color);

    /// Follows the design, settings and library again; everything is refreshed, since any of them
    /// may have changed while this was detached.
    public void Attach()
    {
        if (_attached) return;
        _attached = true;
        Model.PropertyChanged += ModelChanged;
        Preferences.PropertyChanged += PreferencesChanged;
        if (_library is not null) _library.PropertyChanged += LibraryChanged;
        OnPropertyChanged(string.Empty);
    }

    public void Detach()
    {
        if (!_attached) return;
        _attached = false;
        Model.PropertyChanged -= ModelChanged;
        Preferences.PropertyChanged -= PreferencesChanged;
        if (_library is not null) _library.PropertyChanged -= LibraryChanged;
    }

    void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(EditorModel.Design)) return;
        OnPropertyChanged(nameof(DocumentPalette));
        OnPropertyChanged(nameof(InUse));
    }

    void PreferencesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Preferences.RecentColors)) OnPropertyChanged(nameof(Recent));
    }

    void LibraryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LogoLibraryModel.BrandColors)) return;
        OnPropertyChanged(nameof(Brand));
        OnPropertyChanged(nameof(SwatchStrip));
    }
}

/// Base for inspector sections: holds the model and refreshes every binding when the design or
/// selection changes (the Mac's SwiftUI views simply re-render).
public abstract class InspectorSectionViewModel(EditorModel model) : ObservableObject
{
    public EditorModel Model { get; } = model;

    /// The design's measurement unit, which length fields show their values in.
    public MeasurementUnit Unit => Model.Unit;

    /// Re-reads everything (all bindings update).
    internal virtual void Refresh() => OnPropertyChanged(string.Empty);
}

/// A section about one selected element.
public abstract class ElementInspectorViewModel(EditorModel model) : InspectorSectionViewModel(model)
{
    /// The element shown (null when the section is hidden).
    public Element? Element { get; private set; }

    protected Guid Id => Element?.Id ?? Guid.Empty;

    internal void Show(Element? element)
    {
        if (element is null && Element is null) return; // hidden, and staying hidden
        Element = element;
        Refresh();
    }

    /// Changes made with an element whose id is unknown do nothing.
    protected void WithId(Action<Guid> action)
    {
        if (Element is { } element) action(element.Id);
    }
}

/// Root of the inspector: decides which sections show and keeps each one up to date.
public sealed class InspectorViewModel : ObservableObject, IDisposable
{
    readonly EditorModel _model;
    InspectorSections _sections = InspectorSections.None;
    int _count;
    bool _attached;

    public InspectorViewModel(EditorModel model, LogoLibraryModel? library = null, IFontCatalog? fonts = null)
    {
        _model = model;
        Colors = new ColorSources(model, library);
        Palette = new BrandColorsViewModel(Colors);
        var catalog = fonts ?? SystemFontCatalog.Shared;
        Canvas = new CanvasInspectorViewModel(model);
        Header = new ElementHeaderViewModel(model);
        Text = new TextInspectorViewModel(model, catalog);
        Shape = new ShapeInspectorViewModel(model);
        Image = new ImageInspectorViewModel(model);
        Vector = new VectorInspectorViewModel(model);
        Frame = new FrameInspectorViewModel(model, catalog);
        Arrange = new ArrangeViewModel(model);
        Effects = new EffectsViewModel(model);
        MultiText = new MultiTextViewModel(model, catalog);
        MultiOpacity = new MultiOpacityViewModel(model);
        Attach();
    }

    public EditorModel Model => _model;
    public ColorSources Colors { get; }

    /// The design's palette, shown with the canvas settings when nothing is selected.
    public BrandColorsViewModel Palette { get; }

    public CanvasInspectorViewModel Canvas { get; }
    public ElementHeaderViewModel Header { get; }
    public TextInspectorViewModel Text { get; }
    public ShapeInspectorViewModel Shape { get; }
    public ImageInspectorViewModel Image { get; }
    public VectorInspectorViewModel Vector { get; }
    public FrameInspectorViewModel Frame { get; }
    public ArrangeViewModel Arrange { get; }
    public EffectsViewModel Effects { get; }
    public MultiTextViewModel MultiText { get; }
    public MultiOpacityViewModel MultiOpacity { get; }

    public InspectorSections Sections
    {
        get => _sections;
        private set
        {
            if (!SetProperty(ref _sections, value)) return;
            foreach (var name in new[]
            {
                nameof(ShowCanvas), nameof(ShowHeader), nameof(ShowText), nameof(ShowShape), nameof(ShowImage), nameof(ShowVector), nameof(ShowFrame),
                nameof(ShowArrange), nameof(ShowEffects), nameof(ShowMultiHeader), nameof(ShowMultiText), nameof(ShowMultiOpacity),
            })
            {
                OnPropertyChanged(name);
            }
        }
    }

    public bool ShowCanvas => _sections.HasFlag(InspectorSections.Canvas);
    public bool ShowHeader => _sections.HasFlag(InspectorSections.Header);
    public bool ShowText => _sections.HasFlag(InspectorSections.Text);
    public bool ShowShape => _sections.HasFlag(InspectorSections.Shape);
    public bool ShowImage => _sections.HasFlag(InspectorSections.Image);
    public bool ShowVector => _sections.HasFlag(InspectorSections.Vector);
    public bool ShowFrame => _sections.HasFlag(InspectorSections.Frame);
    public bool ShowArrange => _sections.HasFlag(InspectorSections.Arrange);
    public bool ShowEffects => _sections.HasFlag(InspectorSections.Effects);
    public bool ShowMultiHeader => _sections.HasFlag(InspectorSections.MultiHeader);
    public bool ShowMultiText => _sections.HasFlag(InspectorSections.MultiText);
    public bool ShowMultiOpacity => _sections.HasFlag(InspectorSections.MultiOpacity);

    /// "3 items selected".
    public string SelectionTitle => $"{_count} items selected";

    public void Attach()
    {
        if (_attached) return;
        _attached = true;
        _model.PropertyChanged += ModelChanged;
        Colors.Attach();
        Refresh();
    }

    public void Detach()
    {
        if (!_attached) return;
        _attached = false;
        _model.PropertyChanged -= ModelChanged;
        Colors.Detach();
    }

    void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(EditorModel.Design):
            case nameof(EditorModel.Selection):
            case nameof(EditorModel.EditingTextId):
            case nameof(EditorModel.BusyElementIds):
            case nameof(EditorModel.CroppingImageId):
            case nameof(EditorModel.CropAspect):
            case nameof(EditorModel.AdjustingFrameId):
                Refresh();
                break;
        }
    }

    /// Brings every visible section up to date.
    public void Refresh()
    {
        var selected = _model.SelectedElements;
        if (_count != selected.Count)
        {
            _count = selected.Count;
            OnPropertyChanged(nameof(SelectionTitle));
        }
        var sections = InspectorLayout.For(selected);
        var single = selected.Count == 1 ? selected[0] : null;

        // Update the sections first, so they are current when they become visible.
        if (sections.HasFlag(InspectorSections.Canvas)) Canvas.Refresh();
        Header.Show(sections.HasFlag(InspectorSections.Header) ? single : null);
        Text.Show(sections.HasFlag(InspectorSections.Text) ? single : null);
        Shape.Show(sections.HasFlag(InspectorSections.Shape) ? single : null);
        Image.Show(sections.HasFlag(InspectorSections.Image) ? single : null);
        Vector.Show(sections.HasFlag(InspectorSections.Vector) ? single : null);
        Frame.Show(sections.HasFlag(InspectorSections.Frame) ? single : null);
        Effects.Show(sections.HasFlag(InspectorSections.Effects) ? single : null);
        if (sections.HasFlag(InspectorSections.Arrange)) Arrange.Show(selected);
        if (sections.HasFlag(InspectorSections.MultiText)) MultiText.Show(selected);
        if (sections.HasFlag(InspectorSections.MultiOpacity)) MultiOpacity.Show(selected);
        Sections = sections;
    }

    public void Dispose() => Detach();
}

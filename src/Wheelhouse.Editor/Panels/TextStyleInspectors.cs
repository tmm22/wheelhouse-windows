using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Wheelhouse.Core;

namespace Wheelhouse.Editor.Panels;

// The text inspector's styling sections, ported from the Mac's TextEffectsInspector.swift and the
// gradient editor in TextInspector.swift.

/// One tile of the text effects gallery: None or a style, previewed on "Ag" (the Mac's
/// EffectGallery tile).
public sealed class TextEffectTile : ObservableObject
{
    bool _isSelected;

    internal TextEffectTile(TextEffectStyle? style, Action<TextEffectStyle?> pick)
    {
        Style = style;
        PickCommand = new RelayCommand(() => pick(style));
    }

    /// The style, or null for None.
    public TextEffectStyle? Style { get; }

    /// "Shadow", or "None".
    public string Name => Style?.DisplayName() ?? "None";

    /// The tooltip: what the effect does.
    public string Summary => Style?.Summary() ?? "No effect";

    /// The Narrator name ("Shadow effect", "No effect").
    public string AccessibleName => Style is { } style ? $"{style.DisplayName()} effect" : "No effect";

    /// The text has this effect (with several texts: they all have it).
    public bool IsSelected
    {
        get => _isSelected;
        internal set => SetProperty(ref _isSelected, value);
    }

    public ICommand PickCommand { get; }
}

/// One setting of the chosen effect, as the inspector shows it: a 0…100 slider, the Direction
/// slider (−180…180°), the effect's colour, or Glitch's pair of colours.
public sealed class TextEffectControlItem : ObservableObject
{
    readonly TextEffectsViewModel _owner;

    internal TextEffectControlItem(TextEffectsViewModel owner, TextEffectControl control)
    {
        _owner = owner;
        Control = control;
        UseTextColorCommand = new RelayCommand(() => _owner.SetColor(null, second: false));
    }

    public TextEffectControl Control { get; }

    public bool IsSlider => Control.IsSlider();
    public bool IsColor => Control == TextEffectControl.Color;
    public bool IsColorPair => Control == TextEffectControl.ColorPair;

    /// "Offset", "Direction"…
    public string Label => Control.DisplayName();

    public double Minimum => Control.Range().Minimum;
    public double Maximum => Control.Range().Maximum;

    /// Whole numbers, and degrees for Direction.
    public NumberDisplay Display => Control == TextEffectControl.Direction ? NumberDisplay.WholeDegrees : new NumberDisplay(0);

    public double Value
    {
        get => _owner.Effect?.Value(Control) ?? 0;
        set => _owner.SetValue(value, Control);
    }

    /// "Colour (text colour)" until a colour of its own is chosen.
    public string ColorLabel => _owner.Effect?.Color is null ? "Colour (text colour)" : "Colour";

    /// The effect's colour, or the text colour it uses when it has none.
    public RGBAColor Color
    {
        get => _owner.Effect?.Color ?? _owner.TextColor;
        set => _owner.SetColor(value, second: false);
    }

    /// Echo starts in the text colour; once changed, it can go back to it.
    public bool CanUseTextColor => _owner.Effect is { Style: TextEffectStyle.Echo, Color: not null };

    public ICommand UseTextColorCommand { get; }

    /// Glitch's colour pairs, plus "Custom" when the colours are neither.
    public IReadOnlyList<Choice<int>> PairChoices
    {
        get
        {
            var choices = TextEffect.GlitchPairs.Select((pair, index) => new Choice<int>(index, pair.Name)).ToList();
            if (PairIndex < 0) choices.Add(new Choice<int>(-1, "Custom"));
            return choices;
        }
    }

    /// The chosen pair; picking one sets both colours.
    public Choice<int>? SelectedPair
    {
        get => PairChoices.FirstOrDefault(c => c.Value == PairIndex);
        set
        {
            if (value is { Value: >= 0 } choice && choice.Value != PairIndex) _owner.SetGlitchPair(choice.Value);
        }
    }

    public RGBAColor FirstColor
    {
        get => _owner.Effect?.Color ?? TextEffect.GlitchPairs[0].First;
        set => _owner.SetColor(value, second: false);
    }

    public RGBAColor SecondColor
    {
        get => _owner.Effect?.SecondColor ?? TextEffect.GlitchPairs[0].Second;
        set => _owner.SetColor(value, second: true);
    }

    /// Which of <see cref="TextEffect.GlitchPairs"/> the colours are, or −1.
    int PairIndex
    {
        get
        {
            var (first, second) = (FirstColor.SwatchKey, SecondColor.SwatchKey);
            for (int i = 0; i < TextEffect.GlitchPairs.Count; i++)
            {
                if (TextEffect.GlitchPairs[i].First.SwatchKey == first && TextEffect.GlitchPairs[i].Second.SwatchKey == second) return i;
            }
            return -1;
        }
    }

    internal void Refresh() => OnPropertyChanged(string.Empty);
}

/// The Text effects section (the Mac's TextEffectsSection): tiles for None and every style, then
/// the chosen style's settings in the order the style lists them. For several selected texts it
/// is the gallery alone, applied to each text with its own colours (the Mac's MultiTextInspector).
public sealed class TextEffectsViewModel : ObservableObject
{
    readonly EditorModel _model;
    /// The element changed, or null for the model's text targets (several texts).
    IReadOnlyCollection<Guid>? _ids;
    TextContent? _text;
    int _count;
    TextEffectStyle? _controlsStyle;

    public TextEffectsViewModel(EditorModel model)
    {
        _model = model;
        Tiles = new TextEffectStyle?[] { null }.Concat(TextEffectStyleExtensions.AllCases.Select(s => (TextEffectStyle?)s))
            .Select(style => new TextEffectTile(style, Pick))
            .ToList();
    }

    /// None, then every style in the Mac's order.
    public IReadOnlyList<TextEffectTile> Tiles { get; }

    /// The chosen style's settings (empty without an effect, or for several texts).
    public IReadOnlyList<TextEffectControlItem> Controls { get; private set; } = [];

    /// "Text effects", or "Text effects (3)" for several texts.
    public string Title => _count > 1 ? $"Text effects ({_count})" : "Text effects";

    /// The single text's effect.
    public TextEffect? Effect => _text?.Effect;

    public bool HasEffect => Effect is not null;

    /// One line about the chosen effect.
    public string Summary => Effect?.Style.Summary() ?? "";

    /// The colour an effect without one of its own uses.
    internal RGBAColor TextColor => _text?.Color ?? RGBAColor.Black;

    /// Shows one text element's effect; changes go to that element.
    internal void Show(Element? element)
    {
        _text = element?.Content as TextContent;
        _ids = element is null ? [] : [element.Id];
        _count = _text is null ? 0 : 1;
        Update(_text is null ? [] : [_text]);
    }

    /// Shows the gallery for several texts; changes go to the selected texts that aren't locked.
    internal void ShowMany(IReadOnlyList<TextContent> texts)
    {
        _text = null;
        _ids = null;
        _count = texts.Count;
        Update(texts);
    }

    void Update(IReadOnlyList<TextContent> texts)
    {
        // A tile is highlighted only when every text has that effect (or none).
        var styles = texts.Select(t => t.Effect?.Style).Distinct().ToList();
        foreach (var tile in Tiles) tile.IsSelected = styles.Count == 1 && tile.Style == styles[0];
        var style = Effect?.Style;
        if (style != _controlsStyle || (style is not null && Controls.Count == 0))
        {
            _controlsStyle = style;
            Controls = style is { } s ? s.Controls().Select(c => new TextEffectControlItem(this, c)).ToList() : [];
        }
        else
        {
            foreach (var control in Controls) control.Refresh();
        }
        OnPropertyChanged(string.Empty);
    }

    /// Chooses an effect (null removes it).
    public void Pick(TextEffectStyle? style) => _model.SetTextEffect(style, _ids);

    internal void SetValue(double value, TextEffectControl control) => _model.SetTextEffectValue(value, control, _ids);

    internal void SetColor(RGBAColor? color, bool second) => _model.SetTextEffectColor(color, second, _ids);

    internal void SetGlitchPair(int index)
    {
        var pair = TextEffect.GlitchPairs[index];
        _model.SetGlitchColors(pair.First, pair.Second, _ids);
    }
}

/// One colour of a text gradient (the Mac's GradientEditor row).
public sealed class GradientStopItem : ObservableObject
{
    readonly TextInspectorViewModel _owner;

    internal GradientStopItem(TextInspectorViewModel owner, int index)
    {
        _owner = owner;
        Index = index;
        RemoveCommand = new RelayCommand(() => _owner.RemoveGradientColor(Index));
    }

    public int Index { get; }

    /// "Colour 1".
    public string Label => $"Colour {Index + 1}";

    /// "Remove colour 1".
    public string RemoveHelp => $"Remove colour {Index + 1}";

    public RGBAColor Color
    {
        get => _owner.GradientColor(Index);
        set => _owner.SetGradientColor(value, Index);
    }

    /// A gradient keeps at least two colours.
    public bool CanRemove => _owner.GradientStops.Count > 2;

    public ICommand RemoveCommand { get; }

    internal void Refresh() => OnPropertyChanged(string.Empty);
}

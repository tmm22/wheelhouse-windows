using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Wheelhouse.Core;

namespace Wheelhouse.Editor.Panels;

/// A choice in a picker ("Solid", "Round"…), for segmented buttons and menus.
public sealed record Choice<T>(T Value, string Title);

// MARK: - Text

/// Text, font, style, colour and spacing, gradient, text effects and curve of one text element
/// (the Mac's TextInspector).
public sealed class TextInspectorViewModel : ElementInspectorViewModel
{
    readonly IFontCatalog _fonts;
    IReadOnlyList<FontFaceOption> _faces = [];
    (string Family, string Face)? _facesFor;
    IReadOnlyList<GradientStopItem> _gradientStops = [];

    public TextInspectorViewModel(EditorModel model, IFontCatalog fonts) : base(model)
    {
        _fonts = fonts;
        FontPicker = new FontPickerViewModel(fonts, model.Preferences)
        {
            Picked = family => WithId(id => Model.SetFontFamily(id, family)),
        };
        EditOnCanvasCommand = new RelayCommand(EditOnCanvas);
        ToggleBoldCommand = new RelayCommand(() => WithId(Model.ToggleBold));
        ToggleItalicCommand = new RelayCommand(() => WithId(Model.ToggleItalic));
        ToggleUnderlineCommand = new RelayCommand(() => WithId(Model.ToggleUnderline));
        ToggleStrikethroughCommand = new RelayCommand(() => WithId(Model.ToggleStrikethrough));
        ToggleUppercaseCommand = new RelayCommand(() => WithId(Model.ToggleUppercase));
        AlignCommand = new RelayCommand<TextAlignment>(a => WithId(id => Model.SetTextAlignment(id, a)));
        CommonSizeCommand = new RelayCommand<double>(size => WithId(id => Model.SetFontSize(id, size, coalesce: false)));
        RemoveOutlineCommand = new RelayCommand(() => WithId(id => Model.SetTextOutlineEnabled(id, false)));
        AddGradientColorCommand = new RelayCommand(() => Model.AddGradientColor(Ids));
        ReverseGradientCommand = new RelayCommand(() => Model.ReverseGradient(Ids));
        Effects = new TextEffectsViewModel(model);
    }

    /// The element, for the styling commands (which otherwise act on the model's text targets).
    IReadOnlyCollection<Guid> Ids => Element is { } element ? [element.Id] : [];

    TextContent? Text => Element?.Content as TextContent;

    public FontPickerViewModel FontPicker { get; }
    public ICommand EditOnCanvasCommand { get; }
    public ICommand ToggleBoldCommand { get; }
    public ICommand ToggleItalicCommand { get; }
    public ICommand ToggleUnderlineCommand { get; }
    public ICommand ToggleStrikethroughCommand { get; }
    public ICommand ToggleUppercaseCommand { get; }
    public ICommand AlignCommand { get; }
    public ICommand CommonSizeCommand { get; }
    public ICommand RemoveOutlineCommand { get; }
    public ICommand AddGradientColorCommand { get; }
    public ICommand ReverseGradientCommand { get; }

    /// The Text effects section.
    public TextEffectsViewModel Effects { get; }

    internal override void Refresh()
    {
        // The Style menu keeps the same list while the font doesn't change, so it doesn't flicker.
        var key = Text is { } text ? (text.FontFamily, text.PostScriptName) : default((string, string)?);
        if (key != _facesFor)
        {
            _faces = Text is { } current ? FontList.FaceOptions(_fonts.Faces(current.FontFamily), current.PostScriptName) : [];
            _facesFor = key;
        }
        FontPicker.CurrentFamily = Text?.FontFamily ?? "";
        // One row per gradient colour: made again only when the number of colours changes.
        int stops = Text?.Gradient?.Colors.Count ?? 0;
        if (stops != _gradientStops.Count) _gradientStops = Enumerable.Range(0, stops).Select(i => new GradientStopItem(this, i)).ToList();
        else foreach (var stop in _gradientStops) stop.Refresh();
        Effects.Show(Element);
        base.Refresh();
    }

    /// The text is being edited in place on the canvas (the text field is replaced by a hint).
    public bool IsEditingOnCanvas => Element is { } element && Model.EditingTextId == element.Id;
    public bool IsNotEditingOnCanvas => !IsEditingOnCanvas;

    /// Starts editing the text on the canvas and moves the keyboard there.
    public void EditOnCanvas() => WithId(id =>
    {
        Model.BeginTextEditing(id);
        Model.CanvasCommands.FocusCanvas?.Invoke();
    });

    /// The text itself; typing renames the layer after its first line.
    public string Content
    {
        get => Text?.Text ?? "";
        set
        {
            if (value != Content) WithId(id => Model.SetText(id, value));
        }
    }

    public string FontFamily => Text?.FontFamily ?? "";

    /// CSS weight and slant of the face in use, for showing the font button in its own typeface.
    public int FontWeight => Text is { } text ? Model.FaceTraits(text).Weight : 400;
    public bool IsItalicFace => Text is { } text && Model.FaceTraits(text).Italic;

    /// "Font: Segoe UI" (the Mac's VoiceOver label for the font button).
    public string FontLabel => $"Font: {FontFamily}";

    /// The family's faces for the Style menu (shown when there is more than one).
    public IReadOnlyList<FontFaceOption> Faces => _faces;
    public bool HasFaceChoice => _faces.Count > 1;

    public FontFaceOption? SelectedFace
    {
        get => Text is { } text ? FontList.Find(_faces, text.PostScriptName) : null;
        set
        {
            if (value is not null && Text is { } text && !string.Equals(value.PostScriptName, text.PostScriptName, StringComparison.Ordinal))
            {
                WithId(id => Model.SetFontFace(id, value.PostScriptName));
            }
        }
    }

    public double FontSize
    {
        get => Text?.FontSize ?? 0;
        set => WithId(id => Model.SetFontSize(id, value));
    }

    /// The "Common sizes" menu.
    public static IReadOnlyList<double> CommonSizes { get; } = [12, 16, 24, 32, 48, 64, 72, 96, 128, 200];

    public bool IsBold => Text is { } text && Model.FaceTraits(text).IsBold;
    public bool IsItalic => IsItalicFace;
    public bool IsUnderline => Text?.Underline == true;
    public bool IsStrikethrough => Text?.Strikethrough == true;
    public bool IsUppercase => Text?.Uppercase == true;

    public TextAlignment Alignment => Text?.Alignment ?? TextAlignment.Left;
    public bool IsAlignedLeft => Alignment == TextAlignment.Left;
    public bool IsAlignedCenter => Alignment == TextAlignment.Center;
    public bool IsAlignedRight => Alignment == TextAlignment.Right;
    public bool IsJustified => Alignment == TextAlignment.Justified;

    /// The text colour. With a gradient it is the gradient's first colour, and changes both.
    public RGBAColor TextColor
    {
        get => Text?.Color ?? RGBAColor.Black;
        set
        {
            if (HasGradient) SetGradientColor(value, 0);
            else WithId(id => Model.SetTextColor(id, value));
        }
    }

    /// "Text colour", or "Text colour (first gradient colour)".
    public string TextColorLabel => HasGradient ? "Text colour (first gradient colour)" : "Text colour";

    public double LetterSpacing
    {
        get => Text?.LetterSpacing ?? 0;
        set => WithId(id => Model.SetLetterSpacing(id, value));
    }

    /// The letter spacing slider runs from −0.2 to 0.8 × the font size (wider when the text is
    /// already spaced further); the model keeps points.
    public double MinLetterSpacing => Math.Min(LetterSpacing, EditorModel.LetterSpacingRange(Text?.FontSize ?? 0).Minimum);
    public double MaxLetterSpacing => Math.Max(LetterSpacing, EditorModel.LetterSpacingRange(Text?.FontSize ?? 0).Maximum);

    public double LineHeight
    {
        get => Text?.LineHeight ?? 1.15;
        set => WithId(id => Model.SetLineHeight(id, value));
    }

    // MARK: Gradient

    /// Fill the letters with two or more colours (starting from the text colour).
    public bool HasGradient
    {
        get => Text?.Gradient is not null;
        set
        {
            if (value != HasGradient) Model.SetGradient(value, Ids);
        }
    }

    /// One row per gradient colour.
    public IReadOnlyList<GradientStopItem> GradientStops => _gradientStops;

    /// Up to five colours.
    public bool CanAddGradientColor => Text?.Gradient is { Colors.Count: < TextGradient.MaximumColors };

    /// Degrees clockwise from left-to-right.
    public double GradientAngle
    {
        get => Text?.Gradient?.Angle ?? 0;
        set => Model.SetGradientAngle(value, Ids);
    }

    internal RGBAColor GradientColor(int index) =>
        Text?.Gradient is { } gradient && index < gradient.Colors.Count ? gradient.Colors[index] : RGBAColor.Black;

    internal void SetGradientColor(RGBAColor color, int index) => Model.SetGradientColor(color, index, Ids);

    internal void RemoveGradientColor(int index) => Model.RemoveGradientColor(index, Ids);

    // MARK: Older outline

    /// The older, exact-width outline over the letters' edges (new outlines are a text effect):
    /// shown only for text that already has one, so it can be changed or removed.
    public bool HasOlderOutline => Text?.Outline is not null;

    public RGBAColor OutlineColor
    {
        get => Text?.Outline?.Color ?? RGBAColor.White;
        set => WithId(id => Model.SetTextOutlineColor(id, value));
    }

    public double OutlineWidth
    {
        get => Text?.Outline?.Width ?? 1;
        set => WithId(id => Model.SetTextOutlineWidth(id, value));
    }

    /// The outline slider goes up to a quarter of the font size (at least 20).
    public double MaxOutlineWidth => Math.Max(20, (Text?.FontSize ?? 0) / 4);

    // MARK: Curve

    /// Bends the text into an arc (turning it on starts at 50).
    public bool IsCurved
    {
        get => Text?.IsCurved == true;
        set
        {
            if (value != IsCurved) Model.SetCurve(value ? 50 : 0, Ids);
        }
    }

    /// −100…100: positive arches up, negative curves down. The slider never lands on 0 (that would
    /// straighten the text, which the switch above does).
    public double Curve
    {
        get => Text?.Curve ?? 0;
        set => Model.SetCurve(Math.Abs(value) < 1 ? (value < 0 ? -1 : 1) : Math.Round(value), Ids);
    }
}

/// Font and colour for every text element in a multiple selection (the Mac's MultiTextInspector).
public sealed class MultiTextViewModel : InspectorSectionViewModel
{
    TextContent? _first;
    int _count;

    public MultiTextViewModel(EditorModel model, IFontCatalog fonts) : base(model)
    {
        FontPicker = new FontPickerViewModel(fonts, model.Preferences) { Picked = Model.SetSelectedFontFamily };
        Effects = new TextEffectsViewModel(model);
    }

    public FontPickerViewModel FontPicker { get; }

    /// The effects gallery for every selected text ("Text effects (3)").
    public TextEffectsViewModel Effects { get; }

    internal void Show(IReadOnlyList<Element> elements)
    {
        var texts = elements.Select(e => e.Content).OfType<TextContent>().ToList();
        _first = texts.FirstOrDefault();
        _count = texts.Count;
        FontPicker.CurrentFamily = _first?.FontFamily ?? "";
        Effects.ShowMany(texts);
        Refresh();
    }

    /// "Text (3)".
    public string Title => $"Text ({_count})";

    public string FontFamily => _first?.FontFamily ?? "";
    public int FontWeight => _first is { } text ? Model.FaceTraits(text).Weight : 400;
    public bool IsItalicFace => _first is { } text && Model.FaceTraits(text).Italic;
    public string FontLabel => $"Font: {FontFamily}";

    public RGBAColor TextColor
    {
        get => _first?.Color ?? RGBAColor.Black;
        set => Model.SetSelectedTextColor(value);
    }
}

// MARK: - Shapes

/// Shape type, corners, sides, fill and border of one shape (the Mac's ShapeInspector).
public sealed class ShapeInspectorViewModel : ElementInspectorViewModel
{
    public ShapeInspectorViewModel(EditorModel model) : base(model)
    {
        DashCommand = new RelayCommand<StrokeDash>(d => WithId(id => Model.SetShapeStrokeDash(id, d)));
        CapCommand = new RelayCommand<StrokeCap>(c => WithId(id => Model.SetShapeStrokeCap(id, c)));
        JoinCommand = new RelayCommand<StrokeJoin>(j => WithId(id => Model.SetShapeStrokeJoin(id, j)));
        IncreaseSidesCommand = new RelayCommand(() => Sides++);
        DecreaseSidesCommand = new RelayCommand(() => Sides--);
    }

    ShapeContent? Shape => Element?.Content as ShapeContent;

    public ICommand DashCommand { get; }
    public ICommand CapCommand { get; }
    public ICommand JoinCommand { get; }
    public ICommand IncreaseSidesCommand { get; }
    public ICommand DecreaseSidesCommand { get; }

    public static IReadOnlyList<Choice<ShapeKind>> Kinds { get; } =
        Enum.GetValues<ShapeKind>().Select(k => new Choice<ShapeKind>(k, k.DisplayName())).ToList();

    public static IReadOnlyList<Choice<StrokeDash>> Dashes { get; } =
        [new(StrokeDash.Solid, "Solid"), new(StrokeDash.Dashed, "Dashed"), new(StrokeDash.Dotted, "Dotted")];

    public static IReadOnlyList<Choice<StrokeCap>> Caps { get; } =
        [new(StrokeCap.Butt, "Flat"), new(StrokeCap.Round, "Round"), new(StrokeCap.Square, "Square")];

    public static IReadOnlyList<Choice<StrokeJoin>> Joins { get; } =
        [new(StrokeJoin.Miter, "Sharp"), new(StrokeJoin.Round, "Round"), new(StrokeJoin.Bevel, "Bevel")];

    public ShapeKind Kind
    {
        get => Shape?.ShapeKind ?? ShapeKind.Rectangle;
        set
        {
            if (value != Kind) WithId(id => Model.SetShapeKind(id, value));
        }
    }

    public bool IsOpen => Kind.IsOpen();
    public bool IsClosed => !IsOpen;

    public bool HasCornerRadius => Kind is ShapeKind.Rectangle or ShapeKind.Triangle or ShapeKind.Polygon or ShapeKind.Star or ShapeKind.SpeechBubble;

    public double CornerRadius
    {
        get => Shape?.CornerRadius ?? 0;
        set => WithId(id => Model.SetShapeCornerRadius(id, value));
    }

    /// Corners can round up to half the shorter side.
    public double MaxCornerRadius => Element is { } e ? Math.Max(1, Math.Min(e.Frame.Width, e.Frame.Height) / 2) : 1;

    public bool HasSides => Kind is ShapeKind.Polygon or ShapeKind.Star;

    /// "Points" for stars, "Sides" for polygons.
    public string SidesLabel => Kind == ShapeKind.Star ? "Points" : "Sides";

    public int Sides
    {
        get => Shape?.Sides ?? 6;
        set
        {
            int clamped = Math.Clamp(value, MinSides, MaxSides);
            if (clamped != Sides) WithId(id => Model.SetShapeSides(id, clamped));
        }
    }

    /// <see cref="Sides"/> for number fields.
    public double SidesValue
    {
        get => Sides;
        set => Sides = (int)Math.Round(value, MidpointRounding.AwayFromZero);
    }

    public static int MinSides => 3;
    public static int MaxSides => 24;

    public bool HasInnerRadius => Kind == ShapeKind.Star;

    public double InnerRadius
    {
        get => Shape?.InnerRadius ?? 0.45;
        set => WithId(id => Model.SetStarInnerRadius(id, value));
    }

    public bool HasFill
    {
        get => Shape?.Fill is not null;
        set
        {
            if (value != HasFill) WithId(id => Model.SetShapeFillEnabled(id, value));
        }
    }

    public RGBAColor FillColor
    {
        get => Shape?.Fill ?? RGBAColor.BrandBlue;
        set => WithId(id => Model.SetShapeFill(id, value));
    }

    /// "Line" for lines and arrows, "Border" for everything else.
    public string StrokeTitle => IsOpen ? "Line" : "Border";

    public bool HasBorder
    {
        get => Shape?.Stroke is not null;
        set
        {
            if (value != HasBorder) WithId(id => Model.SetShapeBorderEnabled(id, value));
        }
    }

    public bool HasStroke => Shape?.Stroke is not null;

    public RGBAColor StrokeColor
    {
        get => Shape?.Stroke?.Color ?? RGBAColor.Black;
        set => WithId(id => Model.SetShapeStrokeColor(id, value));
    }

    public double StrokeWidth
    {
        get => Shape?.Stroke?.Width ?? 1;
        set => WithId(id => Model.SetShapeStrokeWidth(id, value));
    }

    public StrokeDash Dash => Shape?.Stroke?.Dash ?? StrokeDash.Solid;
    public StrokeCap Cap => Shape?.Stroke?.Cap ?? StrokeCap.Butt;
    public StrokeJoin Join => Shape?.Stroke?.Join ?? StrokeJoin.Miter;

    public bool IsSolid => Dash == StrokeDash.Solid;
    public bool IsDashed => Dash == StrokeDash.Dashed;
    public bool IsDotted => Dash == StrokeDash.Dotted;
    public bool IsFlatCap => Cap == StrokeCap.Butt;
    public bool IsRoundCap => Cap == StrokeCap.Round;
    public bool IsSquareCap => Cap == StrokeCap.Square;
    public bool IsSharpJoin => Join == StrokeJoin.Miter;
    public bool IsRoundJoin => Join == StrokeJoin.Round;
    public bool IsBevelJoin => Join == StrokeJoin.Bevel;

    /// Ends (lines and arrows) or Corners (everything else) apply to the stroke.
    public bool ShowCaps => HasStroke && IsOpen;
    public bool ShowJoins => HasStroke && IsClosed;
}

// MARK: - Images

/// Background removal, corner radius, cropping and replacement for one image (the Mac's ImageInspector).
public sealed class ImageInspectorViewModel : ElementInspectorViewModel
{
    public ImageInspectorViewModel(EditorModel model) : base(model)
    {
        RemoveBackgroundCommand = new RelayCommand(() => WithId(id => _ = Model.RemoveBackgroundQuicklyAsync(id)));
        OpenCutoutStudioCommand = new RelayCommand(() => WithId(id => Model.CutoutElementId = id));
        RestoreOriginalCommand = new RelayCommand(() => WithId(Model.RestoreOriginalImage));
        ResetCropCommand = new RelayCommand(() => WithId(Model.ResetCrop));
        CropOnCanvasCommand = new RelayCommand(() => WithId(id =>
        {
            Model.BeginCropping(id);
            // Enter, Escape and the arrow keys act on the crop from the canvas.
            Model.CanvasCommands.FocusCanvas?.Invoke();
        }));
        DoneCroppingCommand = new RelayCommand(() =>
        {
            Model.EndCropping();
            Model.CanvasCommands.FocusCanvas?.Invoke();
        });
    }

    ImageContent? Image => Element?.Content as ImageContent;

    public ICommand RemoveBackgroundCommand { get; }
    public ICommand OpenCutoutStudioCommand { get; }
    public ICommand RestoreOriginalCommand { get; }
    public ICommand ResetCropCommand { get; }
    /// Starts cropping on the canvas (the Mac's "Crop on Canvas").
    public ICommand CropOnCanvasCommand { get; }
    public ICommand DoneCroppingCommand { get; }

    /// Aspect ratios offered while cropping.
    public static IReadOnlyList<Choice<CropAspect>> CropAspects { get; } =
        CropAspectExtensions.AllCases.Select(a => new Choice<CropAspect>(a, a.DisplayName())).ToList();

    /// What the crop controls do, shown while cropping.
    public static string CropHint =>
        "Drag the corners or edges to crop. Drag the photo to move it behind the crop, or its round corner handles to resize it. Arrow keys move it too.";

    /// This image is being cropped on the canvas.
    public bool IsCropping => Element is { } element && Model.CroppingImageId == element.Id;
    public bool IsNotCropping => !IsCropping;

    /// Locked (or hidden) images can't be cropped on the canvas.
    public bool CanCropOnCanvas => EditorModel.CanCrop(Element);

    /// The aspect ratio the crop keeps; choosing one fits the largest crop of that shape.
    public CropAspect CropAspect
    {
        get => Model.CropAspect;
        set
        {
            if (IsCropping) Model.SetCropAspect(value);
        }
    }

    /// "Reset Crop" under the sliders; while cropping, "Reset" sits next to "Done" instead.
    public bool ShowResetCrop => IsCropped && !IsCropping;

    /// Background removal is running for this image.
    public bool IsBusy => Element is { } element && Model.BusyElementIds.Contains(element.Id);
    public bool IsIdle => !IsBusy;

    public bool HasCutout => Image?.MaskAssetId is not null;

    public string RemoveBackgroundTitle => IsBusy ? "Removing background…" : HasCutout ? "Remove Background Again" : "Remove Background";

    public double CornerRadius
    {
        get => Image?.CornerRadius ?? 0;
        set => WithId(id => Model.SetImageCornerRadius(id, value));
    }

    public double MaxCornerRadius => Element is { } e ? Math.Max(1, Math.Min(e.Frame.Width, e.Frame.Height) / 2) : 1;

    public double CropLeft { get => Crop(CropEdge.Left); set => SetCrop(CropEdge.Left, value); }
    public double CropRight { get => Crop(CropEdge.Right); set => SetCrop(CropEdge.Right, value); }
    public double CropTop { get => Crop(CropEdge.Top); set => SetCrop(CropEdge.Top, value); }
    public double CropBottom { get => Crop(CropEdge.Bottom); set => SetCrop(CropEdge.Bottom, value); }

    /// Each edge can crop away up to 90% of the image.
    public static double MaxCrop => 0.9;

    public bool IsCropped => Image?.IsCropped == true;

    /// "1600 × 1200".
    public string PixelSizeText => Image is { } image ? $"{(int)image.PixelSize.Width} × {(int)image.PixelSize.Height}" : "";

    double Crop(CropEdge edge) => Image is { } image ? EditorModel.CropAmount(image.Crop, edge) : 0;

    void SetCrop(CropEdge edge, double amount) => WithId(id => Model.SetCropEdge(id, edge, amount));
}

// MARK: - Vectors

/// One of a vector's colours, recoloured through its row.
public sealed class VectorColorItem : ObservableObject
{
    readonly Action<RGBAColor, RGBAColor> _recolor;
    RGBAColor _color;
    string _label;

    internal VectorColorItem(RGBAColor color, string label, Action<RGBAColor, RGBAColor> recolor)
    {
        _color = color;
        _label = label;
        _recolor = recolor;
    }

    /// Setting it recolours every fill and outline that uses the current colour.
    public RGBAColor Color
    {
        get => _color;
        set
        {
            if (value == _color) return;
            var old = _color;
            _color = value;
            _recolor(old, value);
            OnPropertyChanged();
        }
    }

    /// "Brand blue", "Brand orange", "Fill" or "Outline".
    public string Label
    {
        get => _label;
        internal set => SetProperty(ref _label, value);
    }

    internal void Update(RGBAColor color, string label)
    {
        if (color != _color)
        {
            _color = color;
            OnPropertyChanged(nameof(Color));
        }
        Label = label;
    }
}

/// Linked logo, colours, one-colour mode and outlines of vector artwork (the Mac's VectorInspector).
public sealed class VectorInspectorViewModel : ElementInspectorViewModel
{
    RGBAColor _singleColor = RGBAColor.Black;
    bool _isOutdated;

    public VectorInspectorViewModel(EditorModel model) : base(model)
    {
        UpdateFromSourceCommand = new RelayCommand(() => WithId(Model.RefreshFromSource));
        ApplySingleColorCommand = new RelayCommand(() => WithId(id => Model.MakeVectorSingleColor(id, _singleColor)));
    }

    VectorContent? Vector => Element?.Content as VectorContent;

    public ICommand UpdateFromSourceCommand { get; }
    public ICommand ApplySingleColorCommand { get; }

    /// One row per colour; rows are kept (and updated in place) while the number of colours is the
    /// same, so a colour picker stays attached to its row while it recolours.
    public ObservableCollection<VectorColorItem> Colors { get; } = [];

    public bool HasNoColors => Colors.Count == 0;

    internal override void Refresh()
    {
        var vector = Vector;
        var colors = vector?.Colors ?? [];
        if (colors.Count != Colors.Count)
        {
            Colors.Clear();
            foreach (var color in colors) Colors.Add(new VectorColorItem(color, EditorModel.VectorColorLabel(vector!, color), Recolor));
        }
        else
        {
            for (int i = 0; i < colors.Count; i++) Colors[i].Update(colors[i], EditorModel.VectorColorLabel(vector!, colors[i]));
        }
        _isOutdated = vector is not null && Model.IsSourceOutdated(vector);
        base.Refresh();
    }

    void Recolor(RGBAColor old, RGBAColor replacement) => WithId(id => Model.RecolorVector(id, old, replacement));

    /// The artwork came from a logo file (placed from the library).
    public bool IsLinked => Vector?.Source is not null;

    public string SourceFileName => Vector?.Source?.FileName ?? "";

    /// The file it came from, if it can be found (for "Show in File Explorer").
    public string? SourcePath => Vector is { } vector ? Model.LinkedSourcePath(vector) : null;
    public bool CanShowSource => SourcePath is not null;

    /// The logo file changed after the artwork was placed.
    public bool IsOutdated => _isOutdated;
    public bool IsUpToDate => IsLinked && !_isOutdated;

    /// Colour for "Apply to All" (one-colour mode); kept while the inspector is open.
    public RGBAColor SingleColor
    {
        get => _singleColor;
        set => SetProperty(ref _singleColor, value.WithAlpha(1));
    }

    public bool HasOutline
    {
        get => Vector?.HasStrokes == true;
        set
        {
            if (value != HasOutline) WithId(id => Model.SetVectorOutlineEnabled(id, value));
        }
    }

    public double OutlineWidth
    {
        get => Vector?.Paths.Select(p => p.Stroke).FirstOrDefault(s => s is not null)?.Width ?? 0;
        set => WithId(id => Model.SetVectorOutlineWidth(id, value));
    }

    /// Outlines go up to a twentieth of the artwork's larger side.
    public double MaxOutlineWidth => Vector is { } v ? Math.Max(v.ViewBox.Width, v.ViewBox.Height) / 20 : 1;
}

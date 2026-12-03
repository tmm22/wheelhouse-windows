using System.Collections.Concurrent;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiaSharp;
using Wheelhouse.Core;

namespace Wheelhouse.Editor.Panels;

// MARK: - Frames panel

/// A tile in the Frames panel: a ready-made frame holding the sample landscape.
public sealed record FrameTile(FramePreset Preset)
{
    public string Name => Preset.Name;

    /// "Polaroid frame" (Narrator; the Mac's VoiceOver label).
    public string AccessibleName => $"{Preset.Name} frame";

    /// What a drag onto the canvas carries.
    public string Payload => DragPayload.Frame(Preset.Id);
}

/// One group of tiles ("Basic shapes", "Prints & mats"…).
public sealed record FrameTileGroup(string Title, IReadOnlyList<FrameTile> Tiles);

/// The Frames tab: ready-made frames in groups, with search. Click one to add it (or to frame the
/// selected photo, or restyle the selected frame), or drag it onto the canvas. The Mac's FramesPanel.
public sealed class FramesPanelViewModel : ObservableObject
{
    string _search = "";
    IReadOnlyList<FrameTileGroup> _groups;

    public FramesPanelViewModel(EditorModel model)
    {
        Model = model;
        _groups = MakeGroups("");
        AddCommand = new RelayCommand<FrameTile>(tile =>
        {
            if (tile is not null) Model.AddFrame(tile.Preset);
        });
        TurnIntoFrameCommand = new RelayCommand(Model.TurnSelectionIntoFrame, () => Model.CanTurnIntoFrame);
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not (nameof(EditorModel.Selection) or nameof(EditorModel.Design))) return;
            OnPropertyChanged(nameof(Hint));
            OnPropertyChanged(nameof(CanTurnIntoFrame));
            ((RelayCommand)TurnIntoFrameCommand).NotifyCanExecuteChanged();
        };
    }

    public EditorModel Model { get; }

    /// Adds the tile's frame, frames the selected photo with it, or restyles the selected frame.
    public ICommand AddCommand { get; }

    /// Turns the selected shape, logo, text or photo into a frame of the same outline.
    public ICommand TurnIntoFrameCommand { get; }

    public bool CanTurnIntoFrame => Model.CanTurnIntoFrame;

    /// Text typed into "Search frames".
    public string SearchText
    {
        get => _search;
        set
        {
            if (!SetProperty(ref _search, value ?? "")) return;
            Groups = MakeGroups(_search);
        }
    }

    /// The groups with at least one frame matching the search.
    public IReadOnlyList<FrameTileGroup> Groups
    {
        get => _groups;
        private set
        {
            if (!SetProperty(ref _groups, value)) return;
            OnPropertyChanged(nameof(HasResults));
            OnPropertyChanged(nameof(NoResultsText));
            OnPropertyChanged(nameof(ResultCount));
        }
    }

    public bool HasResults => _groups.Count > 0;

    /// Number of frames shown (for "12 frames found" announcements).
    public int ResultCount => _groups.Sum(g => g.Tiles.Count);

    public string NoResultsText => $"No frames match “{_search.Trim()}”.";

    /// What clicking a tile will do with the current selection.
    public string Hint
    {
        get
        {
            if (Model.SelectedFrame is not null)
                return "Click a frame to restyle the selected one (its photo stays). Drag one onto the canvas to add another.";
            if (Model.SingleSelection?.Kind == ElementKind.Image) return "Click a frame to put the selected photo in it.";
            return "Click a frame to add it, or drag it onto the canvas. Then drop a photo onto it.";
        }
    }

    static IReadOnlyList<FrameTileGroup> MakeGroups(string search) =>
        FramePresetCategoryExtensions.AllCases
            .Select(category => new FrameTileGroup(category.DisplayName(),
                FramePreset.All.Where(p => p.Category == category && p.Matches(search)).Select(p => new FrameTile(p)).ToList()))
            .Where(g => g.Tiles.Count > 0)
            .ToList();
}

/// Small renders of each ready-made frame holding a sample landscape, made with the canvas's
/// renderer (the Mac's FramePreviews).
public static class FramePreviews
{
    static readonly ConcurrentDictionary<(string Id, double Scale), SKImage?> Cache = new();
    static readonly Lazy<byte[]> Photo = new(MakeSamplePhoto);

    /// The tile picture's size in points.
    public static readonly SizeD TileSize = new(120, 84);

    public static readonly Guid SampleAssetId = Guid.Parse("5A3D1E2F-0000-4000-8000-00000000F7A3");
    public static readonly SizeD SamplePixelSize = new(480, 360);

    /// A made-up landscape (sky, sun and hills) as PNG data: the photo in the tiles, and the sample
    /// photo of the automated walkthrough.
    public static byte[] SamplePhoto => Photo.Value;

    /// The tile picture for <paramref name="preset"/> at <paramref name="scale"/> pixels per point,
    /// letters and captions in faces this PC has. Cached; do not dispose.
    public static SKImage? Image(FramePreset preset, double scale, ITextMetrics? metrics = null) =>
        Cache.GetOrAdd((preset.Id, scale), _ => Render(preset, scale, metrics ?? CoreTextMetrics.Shared));

    static SKImage? Render(FramePreset preset, double scale, ITextMetrics metrics)
    {
        var tile = TileSize;
        var size = preset.Size(76);
        var fitted = size.Width / tile.Width > size.Height / tile.Height
            ? new SizeD(tile.Width - 8, (tile.Width - 8) * size.Height / size.Width)
            : new SizeD((tile.Height - 8) * size.Width / size.Height, tile.Height - 8);
        // Keep outside borders inside the tile.
        var border = preset.Content(fitted).Border;
        double inset = border?.Position == FrameBorderPosition.Outside ? border.Width : 0;
        var box = new SizeD(fitted.Width - inset * 2, fitted.Height - inset * 2);
        var content = EditorModel.ForThisPc(preset.Content(box), metrics);
        content.Photo = new FramePhoto(SampleAssetId, SamplePixelSize);
        var design = new Design(tile, transparent: true)
        {
            Elements = [new Element(new RectD((tile.Width - box.Width) / 2, (tile.Height - box.Height) / 2, box.Width, box.Height), content)],
        };
        design.Assets[SampleAssetId] = SamplePhoto;
        return Renderer.MakeImage(design, scale: scale, transparent: true);
    }

    /// Sky fading from peach to blue, a pale sun and two layers of green hills (the Mac's sample).
    static byte[] MakeSamplePhoto()
    {
        int w = (int)SamplePixelSize.Width, h = (int)SamplePixelSize.Height;
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb()))
                            ?? throw new InvalidOperationException("Couldn't create a drawing surface.");
        var canvas = surface.Canvas;
        // The Mac draws y-up; these are the same shapes with y flipped.
        canvas.Translate(0, h);
        canvas.Scale(1, -1);
        static SKColor Hex(string hex) => RGBAColor.FromHex(hex)!.Value.ToSKColor();
        using (var sky = SKShader.CreateLinearGradient(new SKPoint(0, h * 0.35f), new SKPoint(0, h), [Hex("#ffd59e"), Hex("#7fb8e6")],
                                                       [0, 1], SKShaderTileMode.Clamp))
        using (var paint = new SKPaint { Shader = sky })
        {
            canvas.DrawRect(0, 0, w, h, paint);
        }
        using (var sun = new SKPaint { Color = Hex("#fff3c4"), IsAntialias = true })
        {
            canvas.DrawOval(new SKRect(w * 0.62f, h * 0.58f, w * 0.62f + 70, h * 0.58f + 70), sun);
        }
        void Hill(string hex, float baseline, (float Dx, float Top)[] peaks)
        {
            using var builder = new SKPathBuilder();
            builder.MoveTo(0, 0);
            builder.LineTo(0, baseline);
            float x = 0;
            foreach (var (dx, top) in peaks)
            {
                builder.QuadTo(x + dx / 2, top, x + dx, baseline);
                x += dx;
            }
            builder.LineTo(w, 0);
            builder.Close();
            using var path = builder.Detach();
            using var paint = new SKPaint { Color = Hex(hex), IsAntialias = true };
            canvas.DrawPath(path, paint);
        }
        Hill("#5aa469", 140, [(200, 260), (280, 230)]);
        Hill("#2f7d5b", 80, [(160, 170), (180, 210), (140, 150)]);
        using var image = surface.Snapshot();
        return ImageImport.EncodePng(image) ?? [];
    }
}

// MARK: - Frame inspector

/// A shape in the frame inspector's Shape menu, with its group ("Basic shapes", "Devices"…).
public sealed record FrameKindChoice(FrameShapeKind Kind, string Title, string Group)
{
    /// "Circle, Basic shapes" (Narrator).
    public string AccessibleName => $"{Title}, {Group}";
}

/// A window shape for a mat, or null for "Same as frame".
public sealed record FrameWindowChoice(FrameShapeKind? Kind, string Title);

/// One of the nine photo-position buttons (a corner, a side or the middle of the frame).
public sealed record FrameAnchorItem(double X, double Y, string Name, bool IsOn)
{
    /// "Photo position Top left" (Narrator; the Mac's VoiceOver label).
    public string AccessibleName => $"Photo position {Name}";

    /// "Line the photo up: top left" (tooltip).
    public string Help => $"Line the photo up: {Name.ToLowerInvariant()}";
}

/// A caption face offered in the inspector.
public sealed record CaptionFontChoice(string Family, string Face);

/// Settings for a selected frame: its photo, shape, border, mat and caption, and finishing touches,
/// plus cut lines (the Mac's FrameInspector).
public sealed class FrameInspectorViewModel : ElementInspectorViewModel
{
    static readonly string[][] AnchorNames =
    [
        ["Top left", "Top", "Top right"], ["Left", "Middle", "Right"], ["Bottom left", "Bottom", "Bottom right"],
    ];

    readonly IFontCatalog _fonts;
    IReadOnlyList<FontFaceOption> _faces = [];
    (string Family, string Face)? _facesFor;
    IReadOnlyList<FrameAnchorItem> _anchors = [];
    IReadOnlyList<CaptionFontChoice> _captionFonts = [];

    public FrameInspectorViewModel(EditorModel model, IFontCatalog fonts) : base(model)
    {
        _fonts = fonts;
        FontPicker = new FontPickerViewModel(fonts, model.Preferences) { Picked = family => Model.SetFrameFont(family) };
        AdjustCommand = new RelayCommand(() => WithId(id =>
        {
            if (Model.AdjustingFrameId == id) Model.EndAdjustingFrame();
            else Model.BeginAdjustingFrame(id);
            // Enter, Escape, the arrow keys and + and − act on the photo from the canvas.
            Model.CanvasCommands.FocusCanvas?.Invoke();
        }));
        ChoosePhotoCommand = new RelayCommand(() => WithId(Model.ChoosePhoto));
        DetachCommand = new RelayCommand(() => WithId(Model.DetachPhoto));
        RemovePhotoCommand = new RelayCommand(() => WithId(Model.RemovePhoto));
        FitCommand = new RelayCommand<FramePhotoFit>(Model.SetFramePhotoFit);
        ZoomInCommand = new RelayCommand(() => Model.ZoomFramePhoto(1.15));
        ZoomOutCommand = new RelayCommand(() => Model.ZoomFramePhoto(1 / 1.15));
        AnchorCommand = new RelayCommand<FrameAnchorItem>(a =>
        {
            if (a is not null) Model.AnchorFramePhoto(a.X, a.Y);
        });
        TurnCommand = new RelayCommand(Model.RotateFramePhoto);
        MirrorCommand = new RelayCommand(() => Model.FlipFramePhoto(horizontal: true));
        UpsideDownCommand = new RelayCommand(() => Model.FlipFramePhoto(horizontal: false));
        ResetPhotoCommand = new RelayCommand(Model.ResetFramePhoto);
        CornersCommand = new RelayCommand<FrameCorners>(c => Model.SetFrameShapeValue((int)c, FrameControl.Corners));
        ShuffleCommand = new RelayCommand(Model.ShuffleFrameShape);
        BorderStyleCommand = new RelayCommand<FrameBorderStyle>(Model.SetFrameBorderStyle);
        BorderPositionCommand = new RelayCommand<FrameBorderPosition>(Model.SetFrameBorderPosition);
        AccentCommand = new RelayCommand<string>(raw => Model.SetFrameAccent(raw switch
        {
            "corners" => FrameAccentStyle.PhotoCorners,
            "tape" => FrameAccentStyle.Tape,
            _ => null,
        }));
        AddCutLineCommand = new RelayCommand(() => Model.AddCutLine());
        AddWindowCutLineCommand = new RelayCommand(() => Model.AddCutLine(window: true));
    }

    FrameContent? Frame => Element?.Content as FrameContent;
    FramePhoto? Photo => Frame?.Photo;
    FrameShape? Shape => Frame?.Shape;
    FrameShapeKind Kind => Shape?.Kind ?? FrameShapeKind.Rectangle;

    public FontPickerViewModel FontPicker { get; }
    public ICommand AdjustCommand { get; }
    public ICommand ChoosePhotoCommand { get; }
    public ICommand DetachCommand { get; }
    public ICommand RemovePhotoCommand { get; }
    public ICommand FitCommand { get; }
    public ICommand ZoomInCommand { get; }
    public ICommand ZoomOutCommand { get; }
    public ICommand AnchorCommand { get; }
    public ICommand TurnCommand { get; }
    public ICommand MirrorCommand { get; }
    public ICommand UpsideDownCommand { get; }
    public ICommand ResetPhotoCommand { get; }
    public ICommand CornersCommand { get; }
    public ICommand ShuffleCommand { get; }
    public ICommand BorderStyleCommand { get; }
    public ICommand BorderPositionCommand { get; }
    /// "none", "corners" or "tape".
    public ICommand AccentCommand { get; }
    public ICommand AddCutLineCommand { get; }
    public ICommand AddWindowCutLineCommand { get; }

    internal override void Refresh()
    {
        // The Style menu keeps the same list while the font doesn't change, so it doesn't flicker.
        var family = Shape?.FontFamily ?? FrameShape.DefaultTextFamily;
        var face = Shape?.PostScriptName ?? FrameShape.DefaultTextFace;
        var key = Kind == FrameShapeKind.Text ? (family, face) : default((string, string)?);
        if (key != _facesFor)
        {
            _faces = key is not null ? FontList.FaceOptions(_fonts.Faces(family), face) : [];
            _facesFor = key;
        }
        FontPicker.CurrentFamily = Kind == FrameShapeKind.Text ? family : "";
        _anchors = Photo is { } photo
            ? Enumerable.Range(0, 9).Select(i =>
            {
                double x = i % 3 / 2.0, y = i / 3 / 2.0;
                return new FrameAnchorItem(x, y, AnchorNames[i / 3][i % 3], Math.Abs(photo.FocusX - x) < 0.02 && Math.Abs(photo.FocusY - y) < 0.02);
            }).ToList()
            : [];
        var caption = Frame?.Mat?.Caption;
        var installed = EditorModel.CaptionFonts.Where(f => Model.Services.TextMetrics.IsInstalled(f.Family))
            .Select(f => new CaptionFontChoice(f.Family, f.Face)).ToList();
        if (caption is not null && !installed.Any(f => f.Face == caption.PostScriptName))
        {
            installed.Add(new CaptionFontChoice(caption.FontFamily, caption.PostScriptName));
        }
        // Keep the same list while it doesn't change, so an open menu doesn't reset.
        if (!installed.SequenceEqual(_captionFonts)) _captionFonts = installed;
        base.Refresh();
    }

    // MARK: Photo

    public bool HasPhoto => Photo is not null;
    public bool IsEmpty => Element is not null && Photo is null;

    public bool IsAdjusting => Element is { } element && Model.AdjustingFrameId == element.Id;

    /// "Done" while adjusting, otherwise "Adjust".
    public string AdjustTitle => IsAdjusting ? "Done" : "Adjust";

    public string AdjustHelp => IsAdjusting ? "Finish moving and zooming the photo (Enter)"
                                            : "Move and zoom the photo inside the frame (double-click the frame, or press Enter)";

    public bool IsFill => Photo?.Fit != FramePhotoFit.Fit;
    public bool IsFit => Photo?.Fit == FramePhotoFit.Fit;

    /// The photo's zoom in percent (100…800).
    public double Zoom
    {
        get => (Photo?.Zoom ?? 1) * 100;
        set => Model.SetFramePhotoZoom(value / 100);
    }

    public IReadOnlyList<FrameAnchorItem> Anchors => _anchors;

    /// How sharp the photo prints or shows at this size.
    public string QualityText => Element is { } element ? Model.PhotoQuality(element)?.Text ?? "" : "";
    public bool HasQuality => QualityText.Length > 0;
    public bool IsQualityLow => Element is { } element && Model.PhotoQuality(element)?.IsLow == true;

    public static string EmptyHint =>
        "Or drag a photo from the canvas or File Explorer onto the frame. You can also select a photo and a frame together and choose Frame ▸ Put Photo in Frame (Ctrl+Alt+P).";

    // MARK: Shape

    /// Every shape, in the Mac's groups.
    public static IReadOnlyList<FrameKindChoice> Kinds { get; } =
        FrameShapeKindExtensions.Groups.SelectMany(g => g.Kinds.Select(k => new FrameKindChoice(k, k.DisplayName(), g.Name))).ToList();

    public FrameShapeKind ShapeKind
    {
        get => Kind;
        set
        {
            if (value != Kind) Model.SetFrameKind(value);
        }
    }

    /// "Frame shape: Circle" (Narrator).
    public string ShapeLabel => $"Frame shape: {Kind.DisplayName()}";

    public bool IsLetters => Kind == FrameShapeKind.Text;
    public bool IsCustom => Kind == FrameShapeKind.Custom;

    public string Letters
    {
        get => Shape?.Text ?? FrameShape.DefaultText;
        set
        {
            if (value != Letters) Model.SetFrameLetters(value);
        }
    }

    public string LettersFamily => Shape?.FontFamily ?? FrameShape.DefaultTextFamily;

    /// "Font: Impact".
    public string LettersFontLabel => $"Font: {LettersFamily}";

    FontFaceTraits LettersTraits => Model.Services.TextMetrics.Traits(new TextContent(Letters)
    {
        FontFamily = LettersFamily,
        PostScriptName = Shape?.PostScriptName ?? FrameShape.DefaultTextFace,
    });

    /// The letters face's weight and slant, so the font button shows the face in use.
    public int LettersWeight => IsLetters ? LettersTraits.Weight : 400;
    public bool LettersItalic => IsLetters && LettersTraits.Italic;

    public IReadOnlyList<FontFaceOption> Faces => _faces;
    public bool HasFaceChoice => _faces.Count > 1;

    public FontFaceOption? SelectedFace
    {
        get => FontList.Find(_faces, Shape?.PostScriptName ?? FrameShape.DefaultTextFace);
        set
        {
            if (value is not null && !string.Equals(value.PostScriptName, Shape?.PostScriptName, StringComparison.Ordinal))
            {
                Model.SetFrameFace(value.PostScriptName);
            }
        }
    }

    bool Has(FrameControl control) => Element is not null && Kind.Controls().Contains(control);

    public bool HasCorners => Has(FrameControl.Corners);
    public bool HasShuffle => Has(FrameControl.Shuffle);
    public bool HasCount => Has(FrameControl.Count);
    public bool HasRows => Has(FrameControl.Rows);
    public bool HasDepth => Has(FrameControl.Depth);
    public bool HasAngle => Has(FrameControl.Angle);
    public bool HasRoundness => Has(FrameControl.Roundness);

    public bool IsRoundCorners => Shape?.Corners == FrameCorners.Round;
    public bool IsCutCorners => Shape?.Corners == FrameCorners.Cut;
    public bool IsNotchCorners => Shape?.Corners == FrameCorners.Notch;
    public bool IsScoopCorners => Shape?.Corners == FrameCorners.Scoop;

    public string CountLabel => Kind.CountName();
    public double Count
    {
        get => Shape?.Count ?? 0;
        set => Model.SetFrameShapeValue(value, FrameControl.Count);
    }
    public double CountMinimum => Kind.CountRange().Min;
    public double CountMaximum => Kind.CountRange().Max;

    public double Rows
    {
        get => Shape?.Rows ?? 1;
        set => Model.SetFrameShapeValue(value, FrameControl.Rows);
    }
    public static double RowsMinimum => FrameControl.Rows.Range().Min;
    public static double RowsMaximum => FrameControl.Rows.Range().Max;

    public string DepthLabel => Kind.DepthName();
    public double Depth
    {
        get => Shape?.Depth ?? 0;
        set => Model.SetFrameShapeValue(value, FrameControl.Depth);
    }
    public static double DepthMinimum => FrameControl.Depth.Range().Min;
    public static double DepthMaximum => FrameControl.Depth.Range().Max;

    public double Angle
    {
        get => Shape?.Angle ?? 0;
        set => Model.SetFrameShapeValue(value, FrameControl.Angle);
    }
    public static double AngleMinimum => FrameControl.Angle.Range().Min;
    public static double AngleMaximum => FrameControl.Angle.Range().Max;

    /// "Corner size" for cut, notched and scooped rectangles, otherwise "Roundness".
    public string RoundnessLabel => Kind == FrameShapeKind.Rectangle && Shape?.Corners != FrameCorners.Round ? "Corner size" : "Roundness";
    public double Roundness
    {
        get => Shape?.Roundness ?? 0;
        set => Model.SetFrameShapeValue(value, FrameControl.Roundness);
    }
    public static double RoundnessMinimum => FrameControl.Roundness.Range().Min;
    public static double RoundnessMaximum => FrameControl.Roundness.Range().Max;

    // MARK: Border

    public bool HasBorder
    {
        get => Frame?.Border is not null;
        set
        {
            if (value != HasBorder) Model.SetFrameBorder(value);
        }
    }

    public RGBAColor BorderColor
    {
        get => Frame?.Border?.Color ?? RGBAColor.White;
        set => Model.SetFrameBorderColor(value);
    }

    public double BorderWidth
    {
        get => Frame?.Border?.Width ?? 0;
        set => Model.SetFrameBorderWidth(value);
    }

    public double MaxBorderWidth => Element is { } element ? EditorModel.MaxBorderWidth(element) : 40;

    /// Border thickness in the design's unit ("3 mm").
    public NumberDisplay BorderDisplay => NumberDisplay.Length(Unit, showSuffix: true);

    public bool IsSolidBorder => Frame?.Border?.Style == FrameBorderStyle.Solid;
    public bool IsDashedBorder => Frame?.Border?.Style == FrameBorderStyle.Dashed;
    public bool IsDottedBorder => Frame?.Border?.Style == FrameBorderStyle.Dotted;
    public bool IsDoubleBorder => Frame?.Border?.Style == FrameBorderStyle.Double;

    public bool IsInsideBorder => Frame?.Border?.Position == FrameBorderPosition.Inside;
    public bool IsCenterBorder => Frame?.Border?.Position == FrameBorderPosition.Center;
    public bool IsOutsideBorder => Frame?.Border?.Position == FrameBorderPosition.Outside;

    // MARK: Mat and caption

    public bool IsDevice => Kind.IsDevice();
    public bool IsNotDevice => !IsDevice;

    /// "Body" for devices, "Mat & caption" for everything else.
    public string MatTitle => IsDevice ? "Body" : "Mat & caption";
    public string MatToggleTitle => IsDevice ? "Show device body" : "Mat (border card around the photo)";

    public bool HasMat
    {
        get => Frame?.Mat is not null;
        set
        {
            if (value != HasMat) Model.SetFrameMat(value);
        }
    }

    /// The mat's own controls (the extra-at-the-bottom, window, liner and caption are for mats, not device bodies).
    public bool HasCardMat => HasMat && !IsDevice;

    public string MatColorLabel => IsDevice ? "Body colour" : "Mat colour";

    public RGBAColor MatColor
    {
        get => Frame?.Mat?.Color ?? RGBAColor.White;
        set => Model.SetFrameMatColor(value);
    }

    public string MatMarginLabel => IsDevice ? "Bezel" : "Width";

    /// Mat width as a percentage of the frame's shorter side (0…40).
    public double MatMargin
    {
        get => Frame?.Mat?.Margin ?? 0;
        set => Model.SetFrameMatMargin(value);
    }

    public double MatBottom
    {
        get => Frame?.Mat?.Bottom ?? 0;
        set => Model.SetFrameMatBottom(value);
    }

    public static double MatMarginMaximum => FrameMat.MaxMargin;
    public static double MatBottomMaximum => FrameMat.MaxBottom;

    /// Percentages with one decimal ("6.5%"): mat widths.
    public static NumberDisplay MatPercent { get; } = new(1, "%");

    /// Whole percentages of a 0…100 value ("45%"): zoom, mat bottom and caption size.
    public static NumberDisplay WholePercent { get; } = new(0, "%");

    /// Shapes the mat's window can take, "Same as frame" first.
    public static IReadOnlyList<FrameWindowChoice> WindowKinds { get; } =
        new[] { new FrameWindowChoice(null, "Same as frame") }
            .Concat(FrameShapeKindExtensions.Groups.SelectMany(g => g.Kinds.Where(k => k.CanBeWindow()))
                .Select(k => new FrameWindowChoice(k, k.DisplayName())))
            .ToList();

    public FrameWindowChoice? MatWindow
    {
        get => WindowKinds.FirstOrDefault(w => w.Kind == Frame?.Mat?.Window?.Kind) ?? WindowKinds[0];
        set
        {
            if (value is not null && value.Kind != Frame?.Mat?.Window?.Kind) Model.SetFrameMatWindow(value.Kind);
        }
    }

    public bool HasLiner
    {
        get => Frame?.Mat?.Liner is not null;
        set
        {
            if (value != HasLiner) Model.SetFrameMatLiner(value);
        }
    }

    public RGBAColor LinerColor
    {
        get => Frame?.Mat?.Liner ?? RGBAColor.Black;
        set => Model.SetFrameMatLinerColor(value);
    }

    public string Caption
    {
        get => Frame?.Mat?.Caption?.Text ?? "";
        set
        {
            if (value != Caption) Model.SetFrameCaption(value);
        }
    }

    public bool HasCaption => Frame?.Mat?.Caption is not null;

    /// Handwriting and plain faces installed on this PC (and the caption's own, if it isn't one of them).
    public IReadOnlyList<CaptionFontChoice> CaptionFonts => _captionFonts;

    public CaptionFontChoice? CaptionFont
    {
        get => _captionFonts.FirstOrDefault(f => f.Face == Frame?.Mat?.Caption?.PostScriptName);
        set
        {
            if (value is not null && value.Face != Frame?.Mat?.Caption?.PostScriptName) Model.SetFrameCaptionFont(value.Face);
        }
    }

    public double CaptionSize
    {
        get => Frame?.Mat?.Caption?.Size ?? FrameCaption.MinSize;
        set => Model.SetFrameCaptionSize(value);
    }

    public static double CaptionSizeMinimum => FrameCaption.MinSize;
    public static double CaptionSizeMaximum => FrameCaption.MaxSize;

    public RGBAColor CaptionColor
    {
        get => Frame?.Mat?.Caption?.Color ?? FrameCaption.DefaultColor;
        set => Model.SetFrameCaptionColor(value);
    }

    // MARK: Finishing touches

    public bool HasFill
    {
        get => Frame?.Fill is not null;
        set
        {
            if (value != HasFill) Model.SetFrameFill(value ? EditorModel.DefaultFrameFill : null);
        }
    }

    public RGBAColor FillColor
    {
        get => Frame?.Fill ?? EditorModel.DefaultFrameFill;
        set => Model.SetFrameFill(value);
    }

    public double Vignette
    {
        get => Frame?.Vignette ?? 0;
        set => Model.SetFrameVignette(value);
    }

    public bool HasNoAccent => Frame?.Accent is null;
    public bool HasCornerAccent => Frame?.Accent?.Style == FrameAccentStyle.PhotoCorners;
    public bool HasTapeAccent => Frame?.Accent?.Style == FrameAccentStyle.Tape;
    public bool HasAccent => Frame?.Accent is not null;

    public string AccentColorLabel => HasTapeAccent ? "Tape colour" : "Corner colour";

    public RGBAColor AccentColor
    {
        get => Frame?.Accent?.Color ?? RGBAColor.Black;
        set => Model.SetFrameAccentColor(value);
    }
}

using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// Frames: shapes that photos fill. A photo goes in by dropping it on a frame (from the canvas,
/// Explorer or another app), by selecting a photo and clicking a frame in the Frames panel, by
/// double-clicking an empty frame, or with Put Photo in Frame (both selected). Double-click a filled
/// frame (or press Enter) to move and zoom its photo inside. The Mac's EditorModel+Frames; undo
/// names and coalescing keys are the Mac's.
public sealed partial class EditorModel
{
    Guid? _adjustingFrameId;

    /// Dark grey of device bodies (phones, tablets, laptops, film) when a mat is added for them.
    static readonly RGBAColor DeviceBody = RGBAColor.FromHex("#1c1c1e")!.Value;

    /// Letters frames start in Helvetica Neue Condensed Black on the Mac. Where that isn't installed
    /// (most Windows PCs), new letters frames use Impact, the closest heavy condensed face that ships
    /// with Windows.
    public const string WindowsLettersFamily = "Impact";

    /// Captions start in Marker Felt on the Mac; where that isn't installed they use Ink Free, the
    /// handwriting face that ships with Windows 10 and 11.
    public const string WindowsCaptionFamily = "Ink Free";
    const string WindowsCaptionFace = "InkFree";

    /// Slate, the colour a liner starts in.
    static readonly RGBAColor LinerColor = RGBAColor.FromHex("#2c3e50")!.Value;

    /// Grey-blue, the colour behind the photo when it is switched on.
    public static readonly RGBAColor DefaultFrameFill = RGBAColor.FromHex("#e9edf2")!.Value;

    /// Handwriting and plain faces offered for captions: the Mac's list, then faces that ship with
    /// Windows (the inspector shows the installed ones).
    public static readonly IReadOnlyList<(string Family, string Face)> CaptionFonts =
    [
        ("Marker Felt", "MarkerFelt-Thin"), ("Noteworthy", "Noteworthy-Light"), ("Bradley Hand", "BradleyHandITCTT-Bold"),
        ("Chalkboard SE", "ChalkboardSE-Regular"), ("Snell Roundhand", "SnellRoundhand"), ("Avenir Next", "AvenirNext-Medium"),
        ("Futura", "Futura-Medium"), ("American Typewriter", "AmericanTypewriter"),
        ("Ink Free", "InkFree"), ("Segoe Print", "SegoePrint"), ("Segoe Script", "SegoeScript"), ("Comic Sans MS", "ComicSansMS"),
        ("Gabriola", "Gabriola"), ("Georgia", "Georgia-Italic"), ("Segoe UI", "SegoeUI"), ("Bahnschrift", "Bahnschrift"),
    ];

    /// Frame whose photo is being moved or zoomed on the canvas. Cleared when the selection changes
    /// away from it, or when it is removed, emptied, locked or hidden.
    public Guid? AdjustingFrameId
    {
        get => _adjustingFrameId;
        private set => SetProperty(ref _adjustingFrameId, value);
    }

    // MARK: - Selection helpers

    public IReadOnlyList<Element> SelectedFrames => SelectedElements.Where(e => e.Kind == ElementKind.Frame).ToList();

    /// The single selected frame and its content.
    public (Element Element, FrameContent Frame)? SelectedFrame =>
        SingleSelection is { Content: FrameContent frame } element ? (element, frame) : null;

    /// An image and an unlocked frame selected together (for Put Photo in Frame).
    public (Element Image, Element Frame)? ImageAndFrameSelected
    {
        get
        {
            var selected = SelectedElements;
            if (selected.Count != 2 || selected.FirstOrDefault(e => e.Kind == ElementKind.Image) is not { } image ||
                selected.FirstOrDefault(e => e.Kind == ElementKind.Frame) is not { IsLocked: false } frame)
            {
                return null;
            }
            return (image, frame);
        }
    }

    // MARK: - Adding

    /// Clicking a frame in the panel: restyles a selected frame (keeping its photo), frames a selected
    /// photo in place, or adds a new empty frame. Dragging one in (<paramref name="at"/> set) always adds.
    public void AddFrame(FramePreset preset, PointD? at = null)
    {
        if (at is null && SelectedFrame is { Element.IsLocked: false } selected)
        {
            RestyleFrame(selected.Element.Id, preset);
            return;
        }
        if (at is null && SingleSelection is { Content: ImageContent content, IsLocked: false } image)
        {
            FrameImage(image, content, preset);
            return;
        }
        var size = preset.Size(Rounded(Math.Min(_design.Size.Width, _design.Size.Height) * 0.45));
        var center = at ?? InsertionCenter;
        var element = new Element(new RectD(center.X - size.Width / 2, center.Y - size.Height / 2, size.Width, size.Height),
                                  PresetContent(preset, size));
        Add([element], null, "Add Frame");
        ShowToast("Drop a photo on the frame, or double-click it to choose one");
    }

    /// Replaces a frame's look with a preset's, keeping its photo, its centre and its longer side.
    public void RestyleFrame(Guid id, FramePreset preset)
    {
        if (_design.FindElement(id) is not { Content: FrameContent old } element) return;
        var size = preset.Size(Math.Max(element.Frame.Width, element.Frame.Height));
        var content = PresetContent(preset, size);
        content.Photo = old.Photo?.Copy();
        content.Fill ??= old.Fill;
        Update(id, "Change Frame", e =>
        {
            var center = e.Center;
            if (e.Name == old.DefaultName) e.Name = content.DefaultName;
            e.Frame = new RectD(e.Frame.Origin, size);
            e.Center = center;
            e.Content = content.Copy();
        });
    }

    /// Swaps a selected photo for a frame of <paramref name="preset"/> with the photo inside, in the same place.
    void FrameImage(Element image, ImageContent content, FramePreset preset)
    {
        var size = preset.Size(Math.Max(image.Frame.Width, image.Frame.Height));
        var frame = PresetContent(preset, size);
        frame.Photo = FrameConversion.PhotoFrom(content);
        var center = image.Center;
        var element = new Element(new RectD(center.X - size.Width / 2, center.Y - size.Height / 2, size.Width, size.Height), frame)
        {
            Rotation = image.Rotation,
            Opacity = image.Opacity,
            Shadow = image.Shadow?.Copy(),
        };
        Perform("Put Photo in Frame", design =>
        {
            if (design.IndexOf(image.Id) is { } i) design.Elements[i] = element.Copy();
        });
        Selection = new HashSet<Guid> { element.Id };
        ShowToast("Photo framed. Double-click to move or zoom it; Detach Photo takes it out again.");
    }

    /// A preset's content at <paramref name="size"/>, with letters and caption in faces this PC has.
    FrameContent PresetContent(FramePreset preset, SizeD size) => ForThisPc(preset.Content(size), Services.TextMetrics);

    /// <paramref name="content"/> with the Mac's default letters and caption faces swapped for
    /// <see cref="WindowsLettersFamily"/> and <see cref="WindowsCaptionFamily"/> where those aren't
    /// installed (any other font is left alone: the renderer finds its closest match). Used for new
    /// frames, so files from the Mac keep their fonts.
    public static FrameContent ForThisPc(FrameContent content, ITextMetrics metrics)
    {
        var result = (FrameContent)content.Copy();
        result.Shape = WithInstalledLettersFont(result.Shape, metrics);
        if (result.Mat?.Caption is { } caption) result.Mat.Caption = WithInstalledCaptionFont(caption, metrics);
        return result;
    }

    /// <paramref name="shape"/> with its letters in <see cref="WindowsLettersFamily"/> when it uses
    /// the Mac's default letters face and that isn't installed.
    public static FrameShape WithInstalledLettersFont(FrameShape shape, ITextMetrics metrics)
    {
        if (shape.Kind != FrameShapeKind.Text || (shape.FontFamily ?? FrameShape.DefaultTextFamily) != FrameShape.DefaultTextFamily ||
            metrics.IsInstalled(FrameShape.DefaultTextFamily) || !metrics.IsInstalled(WindowsLettersFamily))
        {
            return shape;
        }
        var result = shape.Copy();
        result.FontFamily = WindowsLettersFamily;
        result.PostScriptName = metrics.PostScriptName(WindowsLettersFamily, 400, false) ?? WindowsLettersFamily;
        return result;
    }

    /// <paramref name="caption"/> in <see cref="WindowsCaptionFamily"/> when it uses the Mac's
    /// default handwriting face (Marker Felt) and that isn't installed.
    public static FrameCaption WithInstalledCaptionFont(FrameCaption caption, ITextMetrics metrics)
    {
        if (caption.FontFamily != FrameCaption.DefaultFontFamily || metrics.IsInstalled(FrameCaption.DefaultFontFamily) ||
            !metrics.IsInstalled(WindowsCaptionFamily))
        {
            return caption;
        }
        var result = caption.Copy();
        result.FontFamily = WindowsCaptionFamily;
        result.PostScriptName = WindowsCaptionFace;
        return result;
    }

    // MARK: - Putting photos in and taking them out

    /// Moves an image element into a frame (the image element goes away).
    public void PutImage(Guid imageId, Guid frameId)
    {
        if (_design.FindElement(imageId) is not { Content: ImageContent content } ||
            _design.FindElement(frameId) is not { Kind: ElementKind.Frame, IsLocked: false })
        {
            return;
        }
        Perform("Put Photo in Frame", design =>
        {
            if (design.FindElement(frameId) is not { Content: FrameContent frame } target) return;
            target.Content = FrameConversion.Filling(frame, FrameConversion.PhotoFrom(content));
            design.Elements.RemoveAll(e => e.Id == imageId);
        });
        Selection = new HashSet<Guid> { frameId };
        ShowToast("Photo framed. Double-click to move or zoom it.");
    }

    /// The Frame menu's Put Photo in Frame: with a photo and a frame selected together.
    public void PutSelectedImageInFrame()
    {
        if (ImageAndFrameSelected is not { } pair)
        {
            ShowToast("Select a photo and a frame together (Shift-click), then try again");
            return;
        }
        PutImage(pair.Image.Id, pair.Frame.Id);
    }

    /// Whether a file is a picture that can go into a frame (not an SVG, which becomes artwork).
    public static bool IsPhotoFile(string path)
    {
        var extension = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        return LogoLibrary.RasterExtensions.Contains(extension) || extension == "heif";
    }

    /// Puts a picture file into a frame. Returns false for files that aren't pictures (such as SVG)
    /// or can't be read.
    public bool PutPhoto(string path, Guid frameId)
    {
        if (!IsPhotoFile(path)) return false;
        byte[] data;
        try
        {
            data = File.ReadAllBytes(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        return PutPhoto(data, frameId);
    }

    /// Puts picture data (a dropped or pasted bitmap) into a frame. Returns false if it isn't a picture.
    public bool PutPhoto(byte[] data, Guid frameId)
    {
        if (_design.FindElement(frameId) is not { Content: FrameContent current, IsLocked: false }) return false;
        ImageImport.Prepared prepared;
        try
        {
            prepared = Services.Importer.PrepareImage(data);
        }
        catch (Exception)
        {
            return false;
        }
        var assetId = Guid.NewGuid();
        var photo = new FramePhoto(assetId, prepared.PixelSize);
        Perform(current.Photo is null ? "Put Photo in Frame" : "Replace Photo", design =>
        {
            design.Assets[assetId] = prepared.Data;
            if (design.FindElement(frameId) is { Content: FrameContent frame } target) target.Content = FrameConversion.Filling(frame, photo);
        });
        Selection = new HashSet<Guid> { frameId };
        return true;
    }

    /// Asks for a picture to put in (or replace in) a frame: the window shows its Open dialog
    /// (<see cref="CanvasCommands.ChoosePhotoForFrame"/>) and calls <see cref="PutPhoto(string, Guid)"/>.
    public void ChoosePhoto(Guid frameId)
    {
        if (_design.FindElement(frameId) is not { Kind: ElementKind.Frame, IsLocked: false }) return;
        CanvasCommands.ChoosePhotoForFrame?.Invoke(frameId);
    }

    /// Takes the photo out of a frame as its own image, on top of the now-empty frame.
    public void DetachPhoto(Guid frameId)
    {
        if (_design.FindElement(frameId) is not { } element || FrameConversion.DetachedImage(element) is not { } image) return;
        Perform("Detach Photo", design =>
        {
            if (design.IndexOf(frameId) is not { } i || design.Elements[i].Content is not FrameContent frame) return;
            frame.Photo = null;
            design.Elements.Insert(i + 1, image.Copy());
        });
        Selection = new HashSet<Guid> { image.Id };
    }

    public void RemovePhoto(Guid frameId) => Update(frameId, "Remove Photo", element =>
    {
        if (element.Content is FrameContent frame) frame.Photo = null;
    });

    // MARK: - Changing selected frames

    /// Changes every selected frame.
    public void UpdateFrames(string actionName, Action<FrameContent> change, string? coalesce = null) =>
        UpdateSelected(actionName, element =>
        {
            if (element.Content is FrameContent frame) change(frame);
        }, coalesce);

    /// Changes the photo of every selected frame that has one.
    public void UpdateFramePhotos(string actionName, Action<FramePhoto> change, string? coalesce = null) =>
        UpdateFrames(actionName, frame =>
        {
            if (frame.Photo is { } photo) change(photo);
        }, coalesce);

    /// Changes the shape. Devices get a dark body (their mat) and lose it again when changed back;
    /// layers still named after the old shape are renamed.
    public void SetFrameKind(FrameShapeKind kind)
    {
        var metrics = Services.TextMetrics;
        UpdateSelected("Frame Shape", element =>
        {
            if (element.Content is not FrameContent frame || frame.Shape.Kind == kind) return;
            var oldName = frame.DefaultName;
            bool wasDevice = frame.Shape.Kind.IsDevice();
            frame.Shape = WithInstalledLettersFont(frame.Shape.ChangingKind(kind), metrics);
            if (kind.IsDevice() && frame.Mat is null)
            {
                frame.Mat = new FrameMat(DeviceBody, margin: kind == FrameShapeKind.Film ? 7 : 4);
            }
            else if (wasDevice && !kind.IsDevice())
            {
                frame.Mat = null;
            }
            if (element.Name == oldName) element.Name = frame.DefaultName;
        });
    }

    public void SetFrameShapeValue(double value, FrameControl control) =>
        UpdateFrames("Frame Shape", frame => frame.Shape.SetValue(value, control), coalesce: $"frame-shape-{FrameRawName(control)}");

    /// Another random variation of a blob, splash or torn edge.
    public void ShuffleFrameShape() => UpdateFrames("Shuffle Shape", frame => frame.Shape.Seed = Random.Shared.Next(1, 100_000));

    /// The letters of a letters frame (blank text is ignored).
    public void SetFrameLetters(string text)
    {
        var trimmed = text.Trim('\r', '\n');
        if (trimmed.Trim().Length == 0) return;
        UpdateFrames("Frame Letters", frame => frame.Shape.Text = trimmed, coalesce: "frame-letters");
    }

    /// The letters' font, in its heaviest regular face (letters frames want thick strokes).
    public void SetFrameFont(string family)
    {
        var face = Services.TextMetrics.PostScriptName(family, 800, false) ?? family;
        Preferences.NoteFontUsed(family);
        UpdateFrames("Frame Font", frame =>
        {
            frame.Shape.FontFamily = family;
            frame.Shape.PostScriptName = face;
        });
    }

    public void SetFrameFace(string postScriptName) => UpdateFrames("Frame Font", frame => frame.Shape.PostScriptName = postScriptName);

    // Border

    /// Adds a white border 3% of the smallest selected frame's shorter side, or removes the border.
    public void SetFrameBorder(bool on)
    {
        var sides = SelectedFrames.Select(e => Math.Min(e.Frame.Width, e.Frame.Height)).ToList();
        double side = sides.Count > 0 ? sides.Min() : 400;
        UpdateFrames(on ? "Add Border" : "Remove Border",
                     frame => frame.Border = on ? new FrameBorder(RGBAColor.White, Math.Max(2, Rounded(side * 0.03))) : null);
    }

    public void UpdateFrameBorder(string actionName, Action<FrameBorder> change, string? coalesce = null) =>
        UpdateFrames(actionName, frame =>
        {
            var border = frame.Border ?? new FrameBorder();
            change(border);
            frame.Border = border;
        }, coalesce);

    public void SetFrameBorderColor(RGBAColor color) => UpdateFrameBorder("Border Colour", b => b.Color = color, coalesce: "frame-border-color");

    public void SetFrameBorderWidth(double width) => UpdateFrameBorder("Border Thickness", b => b.Width = Math.Max(0, width), coalesce: "frame-border-width");

    /// The thickest border the inspector's slider offers for a frame: a fifth of its shorter side (at least 40).
    public static double MaxBorderWidth(Element element) => Rounded(Math.Max(40, Math.Min(element.Frame.Width, element.Frame.Height) * 0.2));

    public void SetFrameBorderPosition(FrameBorderPosition position) => UpdateFrameBorder("Border Position", b => b.Position = position);

    public void SetFrameBorderStyle(FrameBorderStyle style) => UpdateFrameBorder("Border Style", b => b.Style = style);

    // Mat

    /// Adds a mat (a device's dark body for phones, tablets, laptops and the like), or removes it.
    public void SetFrameMat(bool on) =>
        UpdateFrames(on ? "Add Mat" : "Remove Mat", frame =>
            frame.Mat = !on ? null : frame.Shape.Kind.IsDevice() ? new FrameMat(DeviceBody, margin: 4) : new FrameMat());

    public void UpdateFrameMat(string actionName, Action<FrameMat> change, string? coalesce = null) =>
        UpdateFrames(actionName, frame =>
        {
            var mat = frame.Mat ?? new FrameMat();
            change(mat);
            frame.Mat = mat;
        }, coalesce);

    public void SetFrameMatColor(RGBAColor color) => UpdateFrameMat("Mat Colour", m => m.Color = color, coalesce: "frame-mat-color");

    public void SetFrameMatMargin(double margin) =>
        UpdateFrameMat("Mat Width", m => m.Margin = Math.Clamp(margin, 0, FrameMat.MaxMargin), coalesce: "frame-mat-margin");

    public void SetFrameMatBottom(double bottom) =>
        UpdateFrameMat("Mat Bottom", m => m.Bottom = Math.Clamp(bottom, 0, FrameMat.MaxBottom), coalesce: "frame-mat-bottom");

    /// The window cut into the mat: its own shape, or null to follow the frame's.
    public void SetFrameMatWindow(FrameShapeKind? kind) =>
        UpdateFrameMat("Window Shape", m => m.Window = kind is { } k ? new FrameShape(k) : null);

    /// A thin second mat (the liner) around the window, in slate, or none.
    public void SetFrameMatLiner(bool on) =>
        UpdateFrameMat(on ? "Add Liner" : "Remove Liner", m => m.Liner = on ? LinerColor : null);

    public void SetFrameMatLinerColor(RGBAColor color) => UpdateFrameMat("Liner Colour", m => m.Liner = color, coalesce: "frame-liner");

    /// Sets the caption, making room for it at the bottom when there is none.
    public void SetFrameCaption(string text)
    {
        var metrics = Services.TextMetrics;
        UpdateFrameMat("Caption", mat =>
        {
            if (text.Length == 0)
            {
                mat.Caption = null;
                return;
            }
            var caption = mat.Caption ?? WithInstalledCaptionFont(new FrameCaption(text), metrics);
            caption.Text = text;
            mat.Caption = caption;
            if (mat.Bottom < 8) mat.Bottom = 18;
        }, coalesce: "frame-caption");
    }

    public void UpdateFrameCaption(string actionName, Action<FrameCaption> change, string? coalesce = null) =>
        UpdateFrameMat(actionName, mat =>
        {
            if (mat.Caption is { } caption) change(caption);
        }, coalesce);

    /// One of <see cref="CaptionFonts"/> (by its face's PostScript name).
    public void SetFrameCaptionFont(string postScriptName)
    {
        if (CaptionFonts.FirstOrDefault(f => f.Face == postScriptName) is not { Family: not null } font) return;
        UpdateFrameCaption("Caption Font", c =>
        {
            c.FontFamily = font.Family;
            c.PostScriptName = font.Face;
        });
    }

    public void SetFrameCaptionColor(RGBAColor color) => UpdateFrameCaption("Caption Colour", c => c.Color = color, coalesce: "frame-caption-color");

    public void SetFrameCaptionSize(double size) =>
        UpdateFrameCaption("Caption Size", c => c.Size = Math.Clamp(size, FrameCaption.MinSize, FrameCaption.MaxSize), coalesce: "frame-caption-size");

    // Fill, vignette and accents

    /// The colour behind the photo (shows around a fitted photo, or fills an empty frame), or none.
    public void SetFrameFill(RGBAColor? color) =>
        UpdateFrames("Frame Colour", frame => frame.Fill = color, coalesce: color is null ? null : "frame-fill");

    public void SetFrameVignette(double value) =>
        UpdateFrames("Vignette", frame => frame.Vignette = Math.Clamp(value, 0, 100), coalesce: "frame-vignette");

    /// Photo corners or tape, or none. Choosing the style a frame already has keeps its colour.
    public void SetFrameAccent(FrameAccentStyle? style) =>
        UpdateFrames(style is null ? "Remove Accent" : "Accent", frame =>
        {
            if (style is not { } s)
            {
                frame.Accent = null;
                return;
            }
            if (frame.Accent?.Style != s) frame.Accent = new FrameAccent(s);
        });

    public void SetFrameAccentColor(RGBAColor color) =>
        UpdateFrames("Accent Colour", frame =>
        {
            if (frame.Accent is { } accent) accent.Color = color;
        }, coalesce: "frame-accent-color");

    // MARK: - Photo placement

    /// Fill (covers the window) or Fit (the whole photo shows); either starts unzoomed.
    public void SetFramePhotoFit(FramePhotoFit fit) =>
        UpdateFramePhotos(fit == FramePhotoFit.Fill ? "Fill Frame" : "Fit in Frame", photo =>
        {
            photo.Fit = fit;
            photo.Zoom = 1;
        });

    public void SetFramePhotoZoom(double zoom) =>
        UpdateFramePhotos("Zoom Photo", photo => photo.Zoom = Math.Clamp(zoom, FramePhoto.MinZoom, FramePhoto.MaxZoom), coalesce: "frame-zoom");

    /// Zooms by a factor (the + and − keys while adjusting).
    public void ZoomFramePhoto(double factor) =>
        UpdateFramePhotos("Zoom Photo", photo => photo.Zoom = Math.Clamp(photo.Zoom * factor, FramePhoto.MinZoom, FramePhoto.MaxZoom),
                          coalesce: "frame-zoom");

    /// Lines the photo up with a side or corner of the frame (0, 0.5 or 1 on each axis).
    public void AnchorFramePhoto(double x, double y) =>
        UpdateFramePhotos("Position Photo", photo =>
        {
            photo.FocusX = x;
            photo.FocusY = y;
        });

    /// Turns the photo a quarter turn clockwise inside the frame.
    public void RotateFramePhoto() => UpdateFramePhotos("Rotate Photo", photo => photo.QuarterTurns = (photo.QuarterTurns + 1) % 4);

    public void FlipFramePhoto(bool horizontal) =>
        UpdateFramePhotos(horizontal ? "Flip Photo Horizontally" : "Flip Photo Vertically", photo =>
        {
            if (horizontal) photo.FlipX = !photo.FlipX;
            else photo.FlipY = !photo.FlipY;
        });

    /// Centred, unzoomed, unturned and unmirrored (the fit stays).
    public void ResetFramePhoto() =>
        UpdateFramePhotos("Reset Photo", photo =>
        {
            photo.Zoom = 1;
            photo.FocusX = 0.5;
            photo.FocusY = 0.5;
            photo.FlipX = false;
            photo.FlipY = false;
            photo.QuarterTurns = 0;
        });

    // MARK: - Adjusting on the canvas

    /// The frame whose photo is being adjusted, while it can still be.
    public Element? AdjustingFrame =>
        _adjustingFrameId is { } id && _design.FindElement(id) is { } element && CanAdjustFrame(element) ? element : null;

    /// Unlocked, visible frames with a photo can have it adjusted on the canvas.
    public static bool CanAdjustFrame(Element? element) =>
        element is { Content: FrameContent { Photo: not null }, IsLocked: false, IsHidden: false };

    public void BeginAdjustingFrame(Guid id)
    {
        if (!CanAdjustFrame(_design.FindElement(id))) return;
        EndTextEditing(commit: true);
        Selection = new HashSet<Guid> { id };
        AdjustingFrameId = id;
        ShowToast("Drag the photo to move it; drag its corners or press + and − to zoom. Press Enter when done.");
    }

    public void EndAdjustingFrame() => AdjustingFrameId = null;

    /// Leaves adjust mode once the frame can't be adjusted any more (deleted, emptied, locked or hidden).
    void EndAdjustingIfGone()
    {
        if (_adjustingFrameId is { } id && !CanAdjustFrame(_design.FindElement(id))) AdjustingFrameId = null;
    }

    /// Slides the photo inside the frame by a distance on the page (the arrow keys while adjusting).
    public void NudgeFramePhoto(double dx, double dy)
    {
        if ((AdjustingFrame ?? SelectedFrame?.Element) is not { Content: FrameContent { Photo: { } photo } frame } element) return;
        var box = FrameGeometry.LayoutFor(frame, element.Frame.Size).WindowBox;
        // The page direction in the frame's own (rotated, flipped) space.
        var t = element.Transform;
        var linear = new AffineD(t.A, t.B, t.C, t.D, 0, 0);
        var local = new PointD(dx, dy).Applying(linear.Inverted());
        var rect = FrameGeometry.PhotoRect(photo, box).OffsetBy(local.X, local.Y);
        var placed = FrameGeometry.Placing(photo, rect, box);
        Update(element.Id, "Move Photo", e =>
        {
            if (e.Content is FrameContent f) f.Photo = placed.Copy();
        }, coalesce: "frame-nudge");
    }

    // MARK: - Turning things into frames

    public bool CanTurnIntoFrame => SingleSelection is { IsLocked: false } element && FrameConversion.CanMakeFrame(element.Content);

    /// Turns a shape, logo, text or photo into a frame of the same shape, in the same place.
    public void TurnSelectionIntoFrame()
    {
        if (SingleSelection is not { IsLocked: false } element || FrameConversion.FrameFrom(element) is not { } converted)
        {
            ShowToast("Select a shape, logo, text or photo to turn into a frame");
            return;
        }
        Perform("Turn into Frame", design =>
        {
            if (design.IndexOf(element.Id) is { } i) design.Elements[i] = converted.Copy();
        });
        Selection = new HashSet<Guid> { converted.Id };
        ShowToast(element.Kind == ElementKind.Image ? "Now a frame — try a shape in the Frames panel"
                                                    : "Now a frame — drop a photo on it, or double-click it to choose one");
    }

    // MARK: - Cut lines

    /// Adds a thin red outline of the selected frame's edge (or window) on top, for cutters.
    public void AddCutLine(bool window = false)
    {
        if (SelectedFrame?.Element is not { } element) return;
        // A hairline: 0.1 mm on print designs, 1 px on screen designs.
        double width = _design.Unit == MeasurementUnit.Px ? 1 : MeasurementUnit.Mm.ToPixels(0.1);
        if (FrameConversion.CutLine(element, window, width: width) is not { } line) return;
        Add([line], null, window ? "Add Window Cut Line" : "Add Cut Line");
        ShowToast("Cut line added on top. Export as SVG or PDF for your cutter.");
    }

    // MARK: - Print quality

    /// How sharp the photo will print or show at its current size, and whether that is too low.
    public (string Text, bool IsLow)? PhotoQuality(Element element)
    {
        if (element.Content is not FrameContent { Photo: { } photo } frame) return null;
        var box = FrameGeometry.LayoutFor(frame, element.Frame.Size).WindowBox;
        var rect = FrameGeometry.PhotoRect(photo, box);
        if (!(rect.Width > 0)) return null;
        double pixelsPerUnit = photo.ShownSize.Width / rect.Width;
        if (_design.Unit == MeasurementUnit.Px)
        {
            int percent = (int)Rounded(100 / pixelsPerUnit);
            return pixelsPerUnit >= 1 ? ($"Sharp: shown at {percent}% of its full size", false)
                                      : ($"Enlarged to {percent}% — it may look soft", true);
        }
        int dpi = (int)Rounded(pixelsPerUnit * 96);
        return dpi switch
        {
            >= 300 => ($"{dpi} dpi — great for print", false),
            >= 150 => ($"{dpi} dpi — fine for most prints", false),
            _ => ($"{dpi} dpi — may print blurry; use a bigger photo or make the frame smaller", true),
        };
    }

    /// The Mac's raw name of a shape control ("roundness"), for coalescing keys.
    static string FrameRawName(FrameControl control) => control.ToString().ToLowerInvariant();
}

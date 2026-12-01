using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using SkiaSharp;
using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// State for the Cut-out Studio: an automatic mask (subjects or colour key), brush touch-ups on top,
/// and edge refinement. All processing happens on this PC.
///
/// Create, change and read the session on the UI thread (like the model it edits). Subject
/// detection, colour keying and edge refinement run on background threads and report back on the
/// thread that started them; <see cref="WhenIdleAsync"/> waits for all of it. Dispose the session
/// when the studio closes, which stops any work still running.
public sealed partial class CutoutSession : ObservableObject, IDisposable
{
    /// Longest side of the image the studio works on; the result is scaled up to the full image.
    public const int WorkingMaxSide = 3000;
    public const double MinBrushSize = 4, MaxBrushSize = 160, DefaultBrushSize = 28;
    public const double MaxTolerance = 0.6;
    public const double MaxFeather = 20;
    public const int MaxEdgeShift = 12;
    /// Undo name of <see cref="ApplyAsync"/> (as on the Mac).
    public const string ApplyActionName = "Cut Out Background";

    /// Pause after the last colour-key change before keying (slider drags key once, at the end).
    public static readonly TimeSpan ColorKeyDelay = TimeSpan.FromMilliseconds(90);
    /// Pause after the last change before softening or shifting the edge.
    public static readonly TimeSpan RefineDelay = TimeSpan.FromMilliseconds(60);

    readonly ICutoutEngine _engine;
    readonly CancellationTokenSource _lifetime = new();
    readonly List<Task> _pending = [];
    readonly TouchUpHistory _history = new();
    readonly MaskBitmap? _existingMask;

    MaskBitmap _baseMask;
    readonly MaskBitmap _overrides;
    MaskBitmap _combined;
    long _keptCount;

    CancellationTokenSource? _detection;
    CancellationTokenSource? _keying;
    CancellationTokenSource? _refining;
    Task _detectionTask = Task.CompletedTask;
    Task _keyingTask = Task.CompletedTask;

    CutoutMode _mode;
    SubjectAnalysis? _analysis;
    IReadOnlySet<int> _selectedSubjects = new HashSet<int>();
    RGBAColor _keyColor = RGBAColor.White;
    double _tolerance = 0.15;
    bool _contiguous = true;
    CutoutBrush _brush = CutoutBrush.Off;
    double _brushSize = DefaultBrushSize;
    double _feather = 1;
    double _edgeShift;
    bool _showOriginal;
    bool _showRemoved = true;
    CutoutBackdrop _backdrop = CutoutBackdrop.Checkerboard;
    bool _isPickingColor;
    bool _isDetecting, _isKeying, _isRefining, _isApplying;
    string? _message;
    bool _messageIsError;
    long _revision;
    MaskBitmap? _previewMask;
    bool _hasTouchUps;
    bool _disposed;

    public CutoutSession(EditorModel model, Guid elementId, ICutoutEngine? engine = null)
    {
        Model = model;
        ElementId = elementId;
        _engine = engine ?? CutoutEngine.Shared;
        var content = model.Design.FindElement(elementId)?.Content as ImageContent;
        FullPixelSize = content?.PixelSize ?? SizeD.Zero;
        if (content is not null && model.Design.Assets.TryGetValue(content.AssetId, out var data)) Image = Decode(data);
        int w = Image?.Width ?? 1, h = Image?.Height ?? 1;
        _baseMask = new MaskBitmap(w, h, 255);
        _overrides = new MaskBitmap(w, h, 128);
        _combined = _baseMask;
        if (content?.MaskAssetId is { } maskId && model.Design.Assets.TryGetValue(maskId, out var maskData) &&
            MaskBitmap.FromPng(maskData, w, h) is { } mask)
        {
            _existingMask = mask;
            HasExistingMask = true;
            _mode = CutoutMode.Current;
            _baseMask = mask;
        }
        else
        {
            _mode = Image is not null && !_engine.IsSubjectDetectionAvailable ? CutoutMode.ColorKey : CutoutMode.Subject;
        }
        if (Image is not null) _keyColor = _engine.DominantEdgeColor(Image);
        else SetMessage(new ImageImportException().Message, isError: true);
        RebuildPreview();
        if (Image is null) return;
        if (_mode == CutoutMode.Subject)
        {
            _ = DetectSubjectsAsync();
        }
        else if (_mode == CutoutMode.ColorKey)
        {
            // No model: start from the colour key, and say why.
            SetMessage(BackgroundRemovalException.Describe(BackgroundRemovalError.ModelUnavailable), isError: true);
            _ = UpdateColorKeyAsync();
        }
    }

    static SKImage? Decode(byte[] data)
    {
        try
        {
            return ImageImport.Decode(data, WorkingMaxSide);
        }
        catch (ImageImportException)
        {
            return null;
        }
    }

    // MARK: - Image

    public EditorModel Model { get; }
    public Guid ElementId { get; }
    /// The image at working resolution (null if it couldn't be read).
    public SKImage? Image { get; }
    /// The image's full pixel size; the applied mask is made at this size.
    public SizeD FullPixelSize { get; }
    /// The image already has a cut-out, so the studio starts in <see cref="CutoutMode.Current"/>.
    public bool HasExistingMask { get; }

    public int WorkingWidth => _overrides.Width;
    public int WorkingHeight => _overrides.Height;
    public SizeD WorkingSize => new(WorkingWidth, WorkingHeight);

    /// False when the subject-detection model is missing (colour key and brushes still work).
    public bool IsSubjectDetectionAvailable => _engine.IsSubjectDetectionAvailable;

    /// The element currently has a cut-out that <see cref="RestoreOriginal"/> would remove.
    public bool CanRestoreOriginal => Model.Design.FindElement(ElementId)?.Content is ImageContent { MaskAssetId: not null };

    // MARK: - Finding the background

    /// Methods offered: Current only when the image already has a cut-out.
    public IReadOnlyList<CutoutMode> AvailableModes =>
        HasExistingMask ? CutoutModeExtensions.All : [CutoutMode.Subject, CutoutMode.ColorKey];

    public CutoutMode Mode
    {
        get => _mode;
        set
        {
            if (!SetProperty(ref _mode, value)) return;
            OnPropertyChanged(nameof(ModeHint));
            OnPropertyChanged(nameof(CanApply));
            ModeChanged();
        }
    }

    /// The caption under the method picker.
    public string ModeHint => _mode switch
    {
        CutoutMode.Subject => "The on-device model finds the main subjects (people, pets, products).",
        CutoutMode.ColorKey => "Removes a background colour — best for logos and graphics on plain backgrounds.",
        _ => "Touch up the existing cut-out.",
    };

    void ModeChanged()
    {
        if (_mode != CutoutMode.ColorKey) CancelKeying();
        switch (_mode)
        {
            case CutoutMode.Subject:
                if (_analysis is { } analysis)
                {
                    _baseMask = analysis.Mask(_selectedSubjects);
                    RebuildPreview();
                }
                else if (_detection is null)
                {
                    _ = DetectSubjectsAsync();
                }
                break;
            case CutoutMode.ColorKey:
                _ = UpdateColorKeyAsync();
                break;
            default:
                _baseMask = _existingMask ?? new MaskBitmap(_overrides.Width, _overrides.Height, 255);
                RebuildPreview();
                break;
        }
    }

    /// The subjects detection found (null until it has run).
    public SubjectAnalysis? Analysis
    {
        get => _analysis;
        private set
        {
            if (!SetProperty(ref _analysis, value)) return;
            Subjects = value is null
                ? []
                : new ReadOnlyCollection<CutoutSubjectChoice>(value.SubjectIndices
                    .Select(i => new CutoutSubjectChoice(this, i, _selectedSubjects.Contains(i))).ToList());
            OnPropertyChanged(nameof(Subjects));
            OnPropertyChanged(nameof(CanApply));
        }
    }

    /// One check box per subject found, largest first.
    public IReadOnlyList<CutoutSubjectChoice> Subjects { get; private set; } = [];

    /// Subjects included in the cut-out.
    public IReadOnlySet<int> SelectedSubjects
    {
        get => _selectedSubjects;
        private set
        {
            _selectedSubjects = value;
            OnPropertyChanged();
            foreach (var choice in Subjects) choice.Refresh(value.Contains(choice.Index));
        }
    }

    /// Runs subject detection (again), cancelling one already running. The returned task completes
    /// when detection has finished, failed or been cancelled; it never throws.
    public Task DetectSubjectsAsync()
    {
        if (Image is not { } image || _disposed) return Task.CompletedTask;
        _detection?.Cancel();
        var cancellation = _detection = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        IsDetecting = true;
        SetMessage("Looking for the subject…");
        return _detectionTask = Track(Detect(image, cancellation));
    }

    async Task Detect(SKImage image, CancellationTokenSource cancellation)
    {
        try
        {
            if (!_engine.IsSubjectDetectionAvailable) throw new BackgroundRemovalException(BackgroundRemovalError.ModelUnavailable);
            var result = await _engine.AnalyzeSubjectsAsync(image, cancellation.Token);
            if (cancellation.IsCancellationRequested) return;
            if (result.IsEmpty) throw new BackgroundRemovalException(BackgroundRemovalError.NoSubjectFound);
            _selectedSubjects = result.SubjectIndices.ToHashSet();
            Analysis = result;
            SelectedSubjects = _selectedSubjects;
            int count = result.Subjects.Count;
            SetMessage(count == 1 ? "Found 1 subject." : $"Found {count} subjects. Click one to include or exclude it.");
            if (_mode == CutoutMode.Subject)
            {
                _baseMask = result.Mask(_selectedSubjects);
                RebuildPreview();
            }
        }
        catch (Exception error)
        {
            // Cancelled: superseded by another detection, or the studio closed.
            if (!cancellation.IsCancellationRequested)
            {
                SetMessage(error.Message, isError: true);
                // Fall back to the colour key so there's still a useful starting point.
                if (_mode == CutoutMode.Subject) Mode = CutoutMode.ColorKey;
            }
        }
        finally
        {
            if (ReferenceEquals(_detection, cancellation))
            {
                _detection = null;
                IsDetecting = false;
            }
            cancellation.Dispose();
        }
    }

    /// Includes or excludes a subject.
    public void ToggleSubject(int index) => SetSubjectSelected(index, !_selectedSubjects.Contains(index));

    public void SetSubjectSelected(int index, bool selected)
    {
        if (_analysis is not { } analysis || !analysis.Subjects.ContainsKey(index)) return;
        var next = new HashSet<int>(_selectedSubjects);
        if (selected ? !next.Add(index) : !next.Remove(index)) return;
        SelectedSubjects = next;
        if (_mode == CutoutMode.Subject)
        {
            _baseMask = analysis.Mask(next);
            RebuildPreview();
        }
    }

    /// The subject under a point in working-image pixels, if any.
    public int? SubjectAt(PointD pixel) => _analysis?.SubjectAt(pixel);

    /// Background colour removed by the colour key. Changing it keys again.
    public RGBAColor KeyColor
    {
        get => _keyColor;
        set
        {
            if (SetProperty(ref _keyColor, value.WithAlpha(1))) _ = UpdateColorKeyAsync();
        }
    }

    /// How different a colour may be and still count as background (0…0.6).
    public double Tolerance
    {
        get => _tolerance;
        set
        {
            if (!SetProperty(ref _tolerance, Math.Clamp(value, 0, MaxTolerance))) return;
            OnPropertyChanged(nameof(ToleranceText));
            _ = UpdateColorKeyAsync();
        }
    }

    /// "15" (percent, as on the Mac).
    public string ToleranceText => $"{(int)Math.Round(_tolerance * 100, MidpointRounding.AwayFromZero)}";

    /// Only remove background touching the image edges, keeping enclosed areas such as the inside of letters.
    public bool Contiguous
    {
        get => _contiguous;
        set
        {
            if (SetProperty(ref _contiguous, value)) _ = UpdateColorKeyAsync();
        }
    }

    /// Keys the image with the current colour and tolerance after a short pause (in colour mode
    /// only). A newer call cancels an older one. The task never throws.
    public Task UpdateColorKeyAsync()
    {
        if (Image is not { } image || _mode != CutoutMode.ColorKey || _disposed) return Task.CompletedTask;
        _keying?.Cancel();
        var cancellation = _keying = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        IsKeying = true;
        return _keyingTask = Track(Key(image, _keyColor, _tolerance, _contiguous, cancellation));
    }

    async Task Key(SKImage image, RGBAColor key, double tolerance, bool contiguous, CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(ColorKeyDelay, Model.Services.Time, cancellation.Token);
            var mask = await _engine.ColorKeyMaskAsync(image, key, tolerance, contiguous, cancellation.Token);
            if (cancellation.IsCancellationRequested || _mode != CutoutMode.ColorKey) return;
            _baseMask = mask;
            // Status messages no longer apply; errors (such as a missing model) stay visible.
            if (!_messageIsError) SetMessage(null);
            RebuildPreview();
        }
        catch (Exception error)
        {
            if (!cancellation.IsCancellationRequested) SetMessage(error.Message, isError: true);
        }
        finally
        {
            if (ReferenceEquals(_keying, cancellation))
            {
                _keying = null;
                IsKeying = false;
            }
            cancellation.Dispose();
        }
    }

    void CancelKeying()
    {
        if (_keying is null) return;
        _keying.Cancel();
        _keying = null;
        IsKeying = false;
    }

    // MARK: - Colour picking

    /// The next click on the preview picks the background colour.
    public bool IsPickingColor
    {
        get => _isPickingColor;
        set => SetProperty(ref _isPickingColor, value && Image is not null);
    }

    /// The image's colour at a working-image pixel (clamped to the image), ignoring transparency.
    public RGBAColor? ColorAt(PointD pixel)
    {
        if (Image is not { } image) return null;
        int x = Math.Clamp((int)Math.Floor(pixel.X), 0, image.Width - 1), y = Math.Clamp((int)Math.Floor(pixel.Y), 0, image.Height - 1);
        using var bitmap = new SKBitmap(new SKImageInfo(1, 1, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        if (!image.ReadPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes, x, y)) return null;
        var c = bitmap.GetPixel(0, 0);
        return new RGBAColor(c.Red / 255.0, c.Green / 255.0, c.Blue / 255.0);
    }

    /// Uses the colour at a pixel as the key colour and switches to the colour key.
    public void PickColor(PointD pixel)
    {
        if (Image is null) return;
        IsPickingColor = false;
        if (ColorAt(pixel) is { } color) KeyColor = color; // keys again in colour mode
        Mode = CutoutMode.ColorKey;
    }

    // MARK: - Brush

    public CutoutBrush Brush
    {
        get => _brush;
        set
        {
            if (!SetProperty(ref _brush, value)) return;
            OnPropertyChanged(nameof(BrushHint));
            if (value != CutoutBrush.Off) IsPickingColor = false;
        }
    }

    /// The caption under the brush picker.
    public string BrushHint => _brush switch
    {
        CutoutBrush.Off => "Choose Erase or Keep, then paint over the image.",
        CutoutBrush.Erase => "Paint over anything that should disappear.",
        _ => "Paint over anything that should stay.",
    };

    /// Brush diameter in screen pixels (4…160), so it looks the same at every zoom.
    public double BrushSize
    {
        get => _brushSize;
        set
        {
            if (SetProperty(ref _brushSize, Math.Clamp(Math.Round(value), MinBrushSize, MaxBrushSize))) OnPropertyChanged(nameof(BrushSizeText));
        }
    }

    /// "28 px".
    public string BrushSizeText => $"{(int)_brushSize} px";

    /// Makes the brush about a fifth bigger (positive steps) or smaller (the [ and ] keys).
    public void StepBrushSize(int steps)
    {
        double size = _brushSize;
        for (int i = 0; i < Math.Abs(steps); i++)
        {
            double next = Math.Round(steps > 0 ? size * 1.2 : size / 1.2);
            size = Math.Clamp(next == size ? size + Math.Sign(steps) : next, MinBrushSize, MaxBrushSize);
        }
        BrushSize = size;
    }

    /// Paints part of a stroke in working-image pixels with the current brush (does nothing when the
    /// brush is off). The first dab starts a stroke; <see cref="FinishStroke"/> ends it.
    public void Paint(PointD from, PointD to, double radius)
    {
        if (_brush == CutoutBrush.Off || Image is null) return;
        if (!_history.IsRecordingStroke)
        {
            _history.BeginStroke(_overrides);
            // Show the unrefined mask while painting, as the Mac does; the edge is refined again when the stroke ends.
            CancelRefining();
            SetPreview(_combined, null);
        }
        var region = MaskRegion.ForStroke(from, to, radius, _combined.Width, _combined.Height);
        if (region.IsEmpty) return;
        byte value = _brush == CutoutBrush.Keep ? (byte)255 : (byte)0;
        long before = CountKept(_combined, region);
        _overrides.PaintStroke(from, to, radius, value);
        _combined.PaintStroke(from, to, radius, value);
        _keptCount += CountKept(_combined, region) - before;
        _history.ExtendStroke(region);
        HasTouchUps = true;
        OnPropertyChanged(nameof(KeptFraction));
        OnPropertyChanged(nameof(KeptText));
        SetPreview(_combined, region);
    }

    /// Ends the current stroke (one touch-up undo step) and refines the edge again.
    public void FinishStroke()
    {
        if (_history.IsRecordingStroke)
        {
            _history.EndStroke(_overrides.Width);
            OnPropertyChanged(nameof(CanUndoTouchUp));
        }
        RebuildPreview();
    }

    /// Brush strokes have been made (since the last Clear Touch-ups).
    public bool HasTouchUps
    {
        get => _hasTouchUps;
        private set => SetProperty(ref _hasTouchUps, value);
    }

    /// Removes every brush stroke (can be undone with <see cref="UndoTouchUp"/>).
    public void ClearTouchUps()
    {
        if (_history.IsRecordingStroke) _history.EndStroke(_overrides.Width);
        _history.RecordClear(_overrides);
        Array.Fill(_overrides.Pixels, (byte)128);
        HasTouchUps = false;
        OnPropertyChanged(nameof(CanUndoTouchUp));
        RebuildPreview();
    }

    /// A brush stroke or Clear Touch-ups can be undone (Ctrl+Z in the studio).
    public bool CanUndoTouchUp => _history.CanUndo;

    /// Takes back the last brush stroke (or Clear Touch-ups).
    public void UndoTouchUp()
    {
        if (_history.IsRecordingStroke) _history.EndStroke(_overrides.Width);
        if (_history.Undo(_overrides) is null) return;
        HasTouchUps = TouchUpHistory.Changed(_overrides) is not null;
        OnPropertyChanged(nameof(CanUndoTouchUp));
        RebuildPreview();
    }

    /// What a click (mouse down) on the preview does, as on the Mac: picks the key colour while
    /// picking, toggles the subject under it with the brush off, or starts a stroke with a dab of
    /// <paramref name="brushRadius"/> pixels. Follow a dab with <see cref="Paint"/> and <see cref="FinishStroke"/>.
    public CutoutClickResult Click(PointD pixel, double brushRadius)
    {
        if (Image is null) return CutoutClickResult.None;
        if (_isPickingColor)
        {
            PickColor(pixel);
            return CutoutClickResult.PickedColor;
        }
        if (_brush == CutoutBrush.Off)
        {
            if (_mode == CutoutMode.Subject && SubjectAt(pixel) is { } subject)
            {
                ToggleSubject(subject);
                return CutoutClickResult.ToggledSubject;
            }
            return CutoutClickResult.None;
        }
        Paint(pixel, pixel, brushRadius);
        return CutoutClickResult.Painted;
    }

    // MARK: - Edges

    /// Edge softening radius in pixels (0…20).
    public double Feather
    {
        get => _feather;
        set
        {
            if (!SetProperty(ref _feather, Math.Clamp(value, 0, MaxFeather))) return;
            OnPropertyChanged(nameof(FeatherText));
            RefineEdges();
        }
    }

    /// "1 px", "2.5 px".
    public string FeatherText => $"{NumberFormat.Format(_feather, 1)} px";

    /// Moves the edge in (negative, trims a halo) or out (positive, keeps more), in whole pixels (−12…12).
    public double EdgeShift
    {
        get => _edgeShift;
        set
        {
            if (!SetProperty(ref _edgeShift, Math.Clamp(Math.Round(value), -MaxEdgeShift, MaxEdgeShift))) return;
            OnPropertyChanged(nameof(EdgeShiftText));
            RefineEdges();
        }
    }

    /// "-3 px".
    public string EdgeShiftText => $"{(int)_edgeShift} px";

    // MARK: - Preview

    /// Shows the untouched image (before) instead of the cut-out (after).
    public bool ShowOriginal
    {
        get => _showOriginal;
        set
        {
            if (SetProperty(ref _showOriginal, value)) Changed(null);
        }
    }

    /// Shows removed areas faintly, tinted red.
    public bool ShowRemoved
    {
        get => _showRemoved;
        set
        {
            if (SetProperty(ref _showRemoved, value)) Changed(null);
        }
    }

    /// What the cut-out is shown over.
    public CutoutBackdrop Backdrop
    {
        get => _backdrop;
        set
        {
            if (SetProperty(ref _backdrop, value)) Changed(null);
        }
    }

    /// The mask the preview shows: the refined result, or the plain one while painting or refining.
    public MaskBitmap? PreviewMask => _previewMask;

    /// Increases whenever the preview changes.
    public long Revision => _revision;

    /// Raised on the UI thread whenever the preview changes.
    public event EventHandler<CutoutPreviewChangedEventArgs>? PreviewChanged;

    /// Fraction of the image that will be kept (before edge refinement).
    public double KeptFraction => _keptCount / (double)Math.Max(1, (long)_combined.Width * _combined.Height);

    /// "42% kept".
    public string KeptText => $"{(int)Math.Round(KeptFraction * 100, MidpointRounding.AwayFromZero)}% kept";

    /// Recombines the automatic mask with the touch-ups, shows it, and refines the edge after a short pause.
    public void RebuildPreview()
    {
        _combined = MaskBitmap.Combine(_baseMask, _overrides);
        _keptCount = CountKept(_combined, new MaskRegion(0, 0, _combined.Width, _combined.Height));
        OnPropertyChanged(nameof(KeptFraction));
        OnPropertyChanged(nameof(KeptText));
        RefineEdges();
    }

    /// Shows the plain combined mask, then refines its edge after a short pause (the mask itself is
    /// unchanged, so this skips recombining: used while the Soften and Shift edge sliders move).
    void RefineEdges()
    {
        SetPreview(_combined, null);
        CancelRefining();
        double feather = _feather;
        int shift = (int)Math.Round(_edgeShift);
        if (!(feather >= 0.5) && shift == 0 || Image is null || _disposed) return;
        var cancellation = _refining = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        IsRefining = true;
        Track(Refine(_combined.Copy(), shift, feather, cancellation));
    }

    async Task Refine(MaskBitmap source, int shift, double feather, CancellationTokenSource cancellation)
    {
        try
        {
            await Task.Delay(RefineDelay, Model.Services.Time, cancellation.Token);
            var refined = await _engine.RefineAsync(source, shift, feather, cancellation.Token);
            if (!cancellation.IsCancellationRequested) SetPreview(refined, null);
        }
        catch (Exception error)
        {
            if (!cancellation.IsCancellationRequested) SetMessage(error.Message, isError: true);
        }
        finally
        {
            if (ReferenceEquals(_refining, cancellation))
            {
                _refining = null;
                IsRefining = false;
            }
            cancellation.Dispose();
        }
    }

    void CancelRefining()
    {
        if (_refining is null) return;
        _refining.Cancel();
        _refining = null;
        IsRefining = false;
    }

    void SetPreview(MaskBitmap mask, MaskRegion? region)
    {
        bool replaced = !ReferenceEquals(_previewMask, mask);
        _previewMask = mask;
        if (replaced) OnPropertyChanged(nameof(PreviewMask));
        Changed(replaced ? null : region);
    }

    void Changed(MaskRegion? region)
    {
        _revision++;
        OnPropertyChanged(nameof(Revision));
        PreviewChanged?.Invoke(this, new CutoutPreviewChangedEventArgs(region));
    }

    static long CountKept(MaskBitmap mask, MaskRegion region)
    {
        long count = 0;
        var pixels = mask.Pixels;
        for (int y = region.Y; y < region.Bottom; y++)
        {
            int row = y * mask.Width;
            for (int i = row + region.X, end = row + region.Right; i < end; i++) if (pixels[i] >= 128) count++;
        }
        return count;
    }

    // MARK: - Progress and messages

    /// Subject detection is running.
    public bool IsDetecting
    {
        get => _isDetecting;
        private set
        {
            if (!SetProperty(ref _isDetecting, value)) return;
            OnPropertyChanged(nameof(IsWorking));
            OnPropertyChanged(nameof(CanApply));
        }
    }

    /// The colour key is being worked out.
    public bool IsKeying
    {
        get => _isKeying;
        private set
        {
            if (SetProperty(ref _isKeying, value)) OnPropertyChanged(nameof(IsWorking));
        }
    }

    /// The edge is being softened or shifted for the preview.
    public bool IsRefining
    {
        get => _isRefining;
        private set
        {
            if (SetProperty(ref _isRefining, value)) OnPropertyChanged(nameof(IsWorking));
        }
    }

    /// <see cref="ApplyAsync"/> is preparing the final mask.
    public bool IsApplying
    {
        get => _isApplying;
        private set
        {
            if (!SetProperty(ref _isApplying, value)) return;
            OnPropertyChanged(nameof(IsWorking));
            OnPropertyChanged(nameof(CanApply));
        }
    }

    /// Something is being worked out (shows the busy indicator).
    public bool IsWorking => _isDetecting || _isKeying || _isRefining || _isApplying;

    /// Status or error text shown under the method picker.
    public string? Message => _message;

    /// <see cref="Message"/> describes a problem (shown as a warning).
    public bool MessageIsError => _messageIsError;

    void SetMessage(string? message, bool isError = false)
    {
        _messageIsError = message is not null && isError;
        _message = message;
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(MessageIsError));
    }

    /// Completes when no detection, keying, refining or applying is running (including work that
    /// finishing work starts, such as falling back to the colour key).
    public async Task WhenIdleAsync()
    {
        while (true)
        {
            Task[] pending;
            lock (_pending)
            {
                _pending.RemoveAll(t => t.IsCompleted);
                pending = [.. _pending];
            }
            if (pending.Length == 0) return;
            await Task.WhenAll(pending);
        }
    }

    Task Track(Task task)
    {
        lock (_pending)
        {
            _pending.RemoveAll(t => t.IsCompleted);
            _pending.Add(task);
        }
        return task;
    }

    // MARK: - Output

    /// Apply is possible: there is an image, nothing is being applied, and subject mode has a result to use.
    public bool CanApply => Image is not null && !_isApplying && !(_mode == CutoutMode.Subject && _isDetecting && _analysis is null);

    /// Waits for keying or detection still under way, then applies the refined mask, scaled to the
    /// full image, as one undo step ("Cut Out Background"). False if there was nothing to apply, the
    /// studio closed, or it failed (then <see cref="Message"/> says why).
    public async Task<bool> ApplyAsync()
    {
        if (Image is null || _isApplying || _disposed) return false;
        IsApplying = true;
        SetMessage("Applying…");
        try
        {
            if (_history.IsRecordingStroke) FinishStroke();
            // Use the finished automatic mask, not the one from before the last change.
            while (_mode == CutoutMode.Subject && _detection is not null || _mode == CutoutMode.ColorKey && _keying is not null)
            {
                await (_mode == CutoutMode.Subject ? _detectionTask : _keyingTask);
            }
            if (_disposed) return false;
            var source = MaskBitmap.Combine(_baseMask, _overrides);
            int fullWidth = (int)Math.Round(FullPixelSize.Width), fullHeight = (int)Math.Round(FullPixelSize.Height);
            var refined = await _engine.RefineAsync(source, (int)Math.Round(_edgeShift), _feather, _lifetime.Token);
            var final = await Task.Run(() =>
            {
                var sized = fullWidth > 0 && fullHeight > 0 && (refined.Width != fullWidth || refined.Height != fullHeight)
                    ? refined.Resized(fullWidth, fullHeight)
                    : refined;
                return EncodedCutoutMask.From(sized);
            });
            if (_disposed) return false;
            Model.ApplyMask(final, ElementId, ApplyActionName);
            SetMessage(null);
            OnPropertyChanged(nameof(CanRestoreOriginal));
            return true;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            return false; // the studio closed
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Shown in the studio, which stays open so the cut-out isn't lost.
            SetMessage($"The cut-out couldn't be applied. {error.Message}", isError: true);
            return false;
        }
        finally
        {
            IsApplying = false;
        }
    }

    /// Removes the element's cut-out (one undo step, "Restore Original"), as Image ▸ Restore Original Background does.
    public void RestoreOriginal()
    {
        if (!CanRestoreOriginal) return;
        Model.RestoreOriginalImage(ElementId);
        OnPropertyChanged(nameof(CanRestoreOriginal));
    }

    /// Stops any work still running and frees the image once nothing uses it.
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        Task[] pending;
        lock (_pending) pending = [.. _pending];
        var image = Image;
        if (image is null) return;
        if (pending.Length == 0) image.Dispose();
        else _ = Task.WhenAll(pending).ContinueWith(_ => image.Dispose(), TaskScheduler.Default);
    }
}

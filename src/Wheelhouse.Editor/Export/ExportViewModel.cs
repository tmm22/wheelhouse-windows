using CommunityToolkit.Mvvm.ComponentModel;
using SkiaSharp;
using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// One choice in the export dialog's Size (2×) or Resolution (300 DPI) list.
public sealed record ExportScaleOption(double Scale, string Label)
{
    public override string ToString() => Label;
}

/// State of the export dialog (the Mac's ExportSheet): format, size, options, the live pixel and
/// physical sizes, the preview, and writing the file. Use it on the UI thread; rendering and writing
/// run on background threads.
public sealed class ExportViewModel : ObservableObject
{
    /// Longest side of the preview image (twice the 220-point preview box, as on the Mac).
    public const int PreviewSide = 440;

    readonly EditorModel _model;
    readonly HashSet<Guid> _selection;
    ExportFormat _format;
    bool _selectionOnly;
    double _scale;
    bool _transparent;
    double _jpegQuality;
    bool _textAsOutlines;
    bool _isExporting;
    string? _errorText;
    long _previewRevision;

    public ExportViewModel(EditorModel model, string documentName)
    {
        _model = model;
        DocumentName = string.IsNullOrWhiteSpace(documentName) ? "Design" : documentName;
        _selection = [.. model.Selection];
        var initial = DesignExporter.InitialSettings(model);
        _format = initial.Format;
        _scale = initial.Scale;
        _transparent = initial.Transparent;
        _jpegQuality = initial.JpegQuality;
        _textAsOutlines = initial.TextAsOutlines;
        var design = model.Design;
        IsPhysical = DesignExporter.IsPhysical(design);
        ScaleOptions = DesignExporter.ScaleOptions(design).Select(s => new ExportScaleOption(s, DesignExporter.ScaleLabel(design, s))).ToList();
    }

    public EditorModel Model => _model;

    /// Base of the suggested file name (the document's name).
    public string DocumentName { get; }

    public IReadOnlyList<ExportFormat> Formats => ExportFormatExtensions.All;

    public ExportFormat Format
    {
        get => _format;
        set
        {
            if (!SetProperty(ref _format, value)) return;
            OnPropertyChanged(nameof(FormatBlurb));
            OnPropertyChanged(nameof(ShowsScale));
            OnPropertyChanged(nameof(ShowsTransparent));
            OnPropertyChanged(nameof(ShowsJpegQuality));
            OnPropertyChanged(nameof(ShowsTextAsOutlines));
            OnPropertyChanged(nameof(PhysicalSizeTitle));
            OnPropertyChanged(nameof(SuggestedFileName));
            OnPropertyChanged(nameof(FileFilter));
            OnPropertyChanged(nameof(DefaultExtension));
            OnPropertyChanged(nameof(Settings));
            ClearError();
            PreviewChanged();
        }
    }

    /// "Best for social media and the web. Supports transparency."…
    public string FormatBlurb => _format.Blurb();

    // MARK: - What to export

    /// Something is selected, so "Selection only" is offered.
    public bool CanExportSelection => _selection.Count > 0;

    /// Export only the selected elements, cropped to them.
    public bool SelectionOnly
    {
        get => _selectionOnly;
        set
        {
            if (!SetProperty(ref _selectionOnly, value && CanExportSelection)) return;
            OnPropertyChanged(nameof(Region));
            OnPropertyChanged(nameof(PixelSizeText));
            OnPropertyChanged(nameof(PhysicalSizeText));
            OnPropertyChanged(nameof(Settings));
            PreviewChanged();
        }
    }

    /// The area exported, in design coordinates.
    public RectD Region => DesignExporter.Region(_model, _selectionOnly);

    IReadOnlySet<Guid>? OnlyElements => _selectionOnly && _selection.Count > 0 ? _selection : null;

    // MARK: - Size

    /// The design is measured in mm, cm or inches, so bitmap sizes are offered as DPI.
    public bool IsPhysical { get; }

    /// "Resolution" for print designs, "Size" otherwise.
    public string ScaleTitle => IsPhysical ? "Resolution" : "Size";

    public IReadOnlyList<ExportScaleOption> ScaleOptions { get; }

    /// Pixels per design pixel (2 = 2×; 300 DPI = 3.125).
    public double Scale
    {
        get => _scale;
        set
        {
            if (!SetProperty(ref _scale, value)) return;
            OnPropertyChanged(nameof(SelectedScaleOption));
            OnPropertyChanged(nameof(PixelSizeText));
            OnPropertyChanged(nameof(Settings));
        }
    }

    public ExportScaleOption? SelectedScaleOption
    {
        get => ScaleOptions.FirstOrDefault(o => Math.Abs(o.Scale - _scale) < 1e-9);
        set
        {
            if (value is not null) Scale = value.Scale;
        }
    }

    /// PNG and JPEG have a pixel size.
    public bool ShowsScale => _format.IsBitmap();

    /// "2160 × 2160".
    public string PixelSizeText
    {
        get
        {
            var (w, h) = DesignExporter.PixelSize(Region, _scale);
            return $"{w} × {h}";
        }
    }

    /// "Print size" (PNG, JPEG), "Size" (SVG) or "Page size" (PDF).
    public string PhysicalSizeTitle => _format switch
    {
        ExportFormat.Pdf => "Page size",
        ExportFormat.Svg => "Size",
        _ => "Print size",
    };

    /// "210 × 297 mm" in the design's unit (pixel designs in millimetres). Bitmaps carry their DPI,
    /// so they print at this size too.
    public string PhysicalSizeText => DesignExporter.PhysicalSizeLabel(_model.Design, Region);

    // MARK: - Options

    /// PNG, PDF and SVG can leave out the background.
    public bool ShowsTransparent => _format.SupportsTransparency();

    public bool Transparent
    {
        get => _transparent;
        set
        {
            if (!SetProperty(ref _transparent, value)) return;
            OnPropertyChanged(nameof(Settings));
            PreviewChanged();
        }
    }

    public bool ShowsJpegQuality => _format == ExportFormat.Jpeg;

    /// JPEG quality, 0.4…1.
    public double JpegQuality
    {
        get => _jpegQuality;
        set
        {
            if (!SetProperty(ref _jpegQuality, Math.Clamp(value, 0.4, 1))) return;
            OnPropertyChanged(nameof(JpegQualityText));
            OnPropertyChanged(nameof(Settings));
        }
    }

    /// "90%".
    public string JpegQualityText => $"{(int)Math.Round(_jpegQuality * 100, MidpointRounding.AwayFromZero)}%";

    public bool ShowsTextAsOutlines => _format == ExportFormat.Svg;

    /// SVG: convert text to outlines.
    public bool TextAsOutlines
    {
        get => _textAsOutlines;
        set
        {
            if (!SetProperty(ref _textAsOutlines, value)) return;
            OnPropertyChanged(nameof(TextAsOutlinesHint));
            OnPropertyChanged(nameof(Settings));
        }
    }

    public string TextAsOutlinesHint => _textAsOutlines
        ? "Looks identical everywhere — ideal for cutting and engraving."
        : "Text stays editable but needs the same fonts installed.";

    /// Everything chosen, as passed to <see cref="DesignExporter"/>.
    public ExportSettings Settings => new()
    {
        Format = _format,
        SelectionOnly = _selectionOnly,
        Scale = _scale,
        Transparent = _transparent,
        JpegQuality = _jpegQuality,
        TextAsOutlines = _textAsOutlines,
    };

    // MARK: - Preview

    /// Increases whenever the preview needs drawing again.
    public long PreviewRevision => _previewRevision;

    void PreviewChanged()
    {
        _previewRevision++;
        OnPropertyChanged(nameof(PreviewRevision));
    }

    /// Draws the preview on a background thread: what will be exported, at most
    /// <paramref name="maxSide"/> pixels a side. JPEGs are shown flattened onto white, as they are saved.
    public Task<SKImage?> RenderPreviewAsync(int maxSide = PreviewSide)
    {
        var design = _model.Design;
        var region = Region;
        var only = OnlyElements;
        bool isJpeg = _format == ExportFormat.Jpeg;
        bool transparent = _transparent && !isJpeg;
        return Task.Run(() =>
        {
            double longest = Math.Max(region.Width, region.Height);
            var image = Renderer.MakeImage(design, region, maxSide / Math.Max(longest, 1), transparent, only, maxImagePixelSize: 600);
            if (image is null || !isJpeg || design.Background is not null && only is null) return image;
            using (image) return DesignExporter.Flatten(image);
        });
    }

    // MARK: - Saving

    /// "Poster.png".
    public string SuggestedFileName => $"{SafeFileName(DocumentName)}.{_format.FileExtension()}";

    /// ".png".
    public string DefaultExtension => "." + _format.FileExtension();

    /// Save dialog filter for the format.
    public string FileFilter => _format.FileFilter();

    /// Where the save dialog starts: the folder of the last export, else Documents.
    public string InitialDirectory =>
        _model.Preferences.LastExportFolder is { } folder && Directory.Exists(folder)
            ? folder
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    /// Writing the file.
    public bool IsExporting
    {
        get => _isExporting;
        private set
        {
            if (SetProperty(ref _isExporting, value)) OnPropertyChanged(nameof(CanExport));
        }
    }

    public bool CanExport => !_isExporting;

    /// Why the last export failed (shown in red), or null.
    public string? ErrorText
    {
        get => _errorText;
        private set => SetProperty(ref _errorText, value);
    }

    void ClearError() => ErrorText = null;

    /// Saves the choices for next time (format, scale, SVG text setting), as the Mac does when Export… is clicked.
    public void RememberChoices()
    {
        var preferences = _model.Preferences;
        preferences.LastExportFormat = _format.RawValue();
        preferences.LastExportScale = _scale;
        if (_format == ExportFormat.Svg) preferences.SvgTextAsOutlines = _textAsOutlines;
    }

    /// Renders and writes the export to <paramref name="path"/> (replacing any file there) on a
    /// background thread, remembers the folder and shows "Exported name" over the canvas.
    /// False, with <see cref="ErrorText"/> set, if it couldn't be rendered or written.
    public async Task<bool> ExportAsync(string path)
    {
        if (_isExporting) return false;
        RememberChoices();
        _model.Preferences.LastExportFolder = Path.GetDirectoryName(Path.GetFullPath(path));
        _model.EndTextEditing(commit: true);
        var design = _model.Design;
        var settings = Settings;
        var region = Region;
        var only = OnlyElements;
        IsExporting = true;
        ClearError();
        try
        {
            await Task.Run(() => AtomicFile.Write(path, DesignExporter.Export(design, settings, region, only)));
            _model.ShowToast($"Exported {Path.GetFileName(path)}");
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Rendering, encoding and file errors are all shown in the dialog, which stays open.
            ErrorText = e is ExportException ? e.Message : $"“{Path.GetFileName(path)}” couldn't be saved. {e.Message}";
            return false;
        }
        finally
        {
            IsExporting = false;
        }
    }

    /// The name with characters Windows doesn't allow in file names replaced.
    static string SafeFileName(string name)
    {
        var invalid = new HashSet<char>(Path.GetInvalidFileNameChars()) { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };
        var safe = new string(name.Select(c => invalid.Contains(c) || char.IsControl(c) ? '-' : c).ToArray()).Trim().TrimEnd('.');
        return safe.Length == 0 ? "Design" : safe;
    }
}

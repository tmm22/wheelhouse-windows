using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Wheelhouse.Core;
using Wheelhouse.Editor;

namespace Wheelhouse.Shell;

/// What the editor window's chrome shows: title, menu titles that change, status text and which
/// panes are open. The editing state itself lives in <see cref="EditorModel"/>.
public sealed class EditorWindowViewModel : ObservableObject
{
    bool _isSidebarVisible = true;
    bool _isInspectorVisible = true;

    public EditorWindowViewModel(DesignDocument document, LogoLibraryModel library)
    {
        Document = document;
        Library = library;
        document.PropertyChanged += DocumentChanged;
        document.Model.PropertyChanged += ModelChanged;
    }

    public DesignDocument Document { get; }
    public EditorModel Model => Document.Model;
    public UndoManager Undo => Model.UndoManager;
    public LogoLibraryModel Library { get; }
    /// Printer and paper chosen with Page Setup.
    public PrintSetup PrintSetup { get; } = new();

    /// "*Poster - Wheelhouse" (the star marks unsaved changes, as in other Windows apps).
    public string WindowTitle => $"{(Document.IsDirty ? "*" : "")}{Document.DisplayName} - {AppIdentity.ProductName}";

    public bool IsSidebarVisible
    {
        get => _isSidebarVisible;
        set => SetProperty(ref _isSidebarVisible, value);
    }

    public bool IsInspectorVisible
    {
        get => _isInspectorVisible;
        set => SetProperty(ref _isInspectorVisible, value);
    }

    /// "100%".
    public string ZoomTitle => $"{Math.Round(Model.Zoom * 100, MidpointRounding.AwayFromZero)}%";

    /// "Lock" or "Unlock", following the selection.
    public string LockTitle => Model.IsSelectionLocked ? "Unlock" : "Lock";

    /// "Crop", or "Done Cropping" while an image is being cropped on the canvas.
    public string CropTitle => Model.CroppingImageId is not null ? "Done Cropping" : Model.AdjustingFrameId is not null ? "Done Adjusting" : "Crop";

    /// The Frame menu's title for the same command.
    public string AdjustTitle => Model.AdjustingFrameId is not null ? "Done Adjusting" : "Adjust Photo in Frame";

    /// The Text menu's check marks and Curve title, for the text it acts on.
    public TextFormatState TextFormat => Model.TextFormat;

    /// Artboard size in the design's unit, e.g. "210 × 297 mm".
    public string CanvasSizeText
    {
        get
        {
            var unit = Model.Unit;
            var size = Model.Design.Size;
            return $"{NumberFormat.Format(unit.FromPixels(size.Width), unit.Decimals())} × " +
                   $"{NumberFormat.Format(unit.FromPixels(size.Height), unit.Decimals())} {unit.Symbol()}";
        }
    }

    public string SelectionText => Model.Selection.Count switch
    {
        0 => "Nothing selected",
        1 => $"{Model.SingleSelection?.Name ?? "1 item"} selected",
        int n => $"{n} items selected",
    };

    void DocumentChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DesignDocument.IsDirty) or nameof(DesignDocument.DisplayName)) OnPropertyChanged(nameof(WindowTitle));
    }

    void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(EditorModel.Zoom):
                OnPropertyChanged(nameof(ZoomTitle));
                break;
            case nameof(EditorModel.Design):
                OnPropertyChanged(nameof(CanvasSizeText));
                OnPropertyChanged(nameof(SelectionText));
                OnPropertyChanged(nameof(LockTitle));
                OnPropertyChanged(nameof(TextFormat));
                break;
            case nameof(EditorModel.Selection):
                OnPropertyChanged(nameof(SelectionText));
                OnPropertyChanged(nameof(LockTitle));
                OnPropertyChanged(nameof(TextFormat));
                break;
            case nameof(EditorModel.EditingTextId):
                OnPropertyChanged(nameof(TextFormat));
                break;
            case nameof(EditorModel.CroppingImageId):
            case nameof(EditorModel.AdjustingFrameId):
                OnPropertyChanged(nameof(CropTitle));
                OnPropertyChanged(nameof(AdjustTitle));
                break;
        }
    }

    /// Stops listening to the document (when the window closes).
    public void Detach()
    {
        Document.PropertyChanged -= DocumentChanged;
        Document.Model.PropertyChanged -= ModelChanged;
    }
}

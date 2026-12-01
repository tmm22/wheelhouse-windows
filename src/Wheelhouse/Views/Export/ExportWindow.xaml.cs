using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Wheelhouse.Editor;
using Wheelhouse.Imaging;
using Wheelhouse.Views.Cutout;

namespace Wheelhouse.Views.Export;

/// Chooses format, size and options, then writes the file with <see cref="DesignExporter"/>
/// (the Mac's ExportSheet). The choices live in <see cref="ExportViewModel"/>; this window shows
/// them, keeps the preview up to date and asks where to save with the Windows save dialog.
public partial class ExportWindow : Window
{
    long _previewRequest;

    public ExportWindow(EditorModel model, string documentName)
    {
        Model = model;
        DocumentName = documentName;
        ViewModel = new ExportViewModel(model, documentName);
        InitializeComponent();
        DataContext = ViewModel;
        ViewModel.PropertyChanged += ViewModelChanged;
        Loaded += (_, _) => _ = RefreshPreview();
    }

    public EditorModel Model { get; }
    /// Used for the suggested file name.
    public string DocumentName { get; }
    public ExportViewModel ViewModel { get; }
    /// The choices as they stand.
    public ExportSettings Settings => ViewModel.Settings;

    void ViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ExportViewModel.PreviewRevision):
                _ = RefreshPreview();
                break;
            case nameof(ExportViewModel.ErrorText) when ViewModel.ErrorText is not null:
                Dispatcher.BeginInvoke(() => Narrator.Announce(ErrorMessage), DispatcherPriority.Background);
                break;
            case nameof(ExportViewModel.IsExporting) when ViewModel.IsExporting:
                Dispatcher.BeginInvoke(() => Narrator.Announce(ExportingText), DispatcherPriority.Background);
                break;
        }
    }

    /// Draws the preview in the background; only the newest request is shown.
    async Task RefreshPreview()
    {
        long request = ++_previewRequest;
        using var image = await ViewModel.RenderPreviewAsync(ExportViewModel.PreviewSide);
        if (request != _previewRequest || !IsLoaded) return;
        PreviewImage.Source = image is null ? null : BitmapConversion.ToBitmapSource(image);
    }

    async void Export(object sender, RoutedEventArgs e)
    {
        ViewModel.RememberChoices();
        var dialog = new SaveFileDialog
        {
            Title = "Export",
            Filter = ViewModel.FileFilter,
            DefaultExt = ViewModel.DefaultExtension,
            AddExtension = true,
            OverwritePrompt = true,
            FileName = ViewModel.SuggestedFileName,
            InitialDirectory = ViewModel.InitialDirectory,
        };
        if (dialog.ShowDialog(this) != true) return;
        if (await ViewModel.ExportAsync(dialog.FileName) && IsLoaded) DialogResult = true;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (ViewModel.IsExporting) e.Cancel = true; // the file is being written
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        ViewModel.PropertyChanged -= ViewModelChanged;
    }
}

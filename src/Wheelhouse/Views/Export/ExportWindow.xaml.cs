// PLACEHOLDER: built in the next phase
using System.Windows;
using Wheelhouse.Editor;

namespace Wheelhouse.Views.Export;

/// Chooses format, size and options, then writes the file with <see cref="DesignExporter"/>.
public partial class ExportWindow : Window
{
    public ExportWindow(EditorModel model, string documentName)
    {
        Model = model;
        DocumentName = documentName;
        Settings = DesignExporter.InitialSettings(model);
        InitializeComponent();
    }

    public EditorModel Model { get; }
    /// Used for the suggested file name.
    public string DocumentName { get; }
    public ExportSettings Settings { get; }

    void Cancel(object sender, RoutedEventArgs e) => Close();
}

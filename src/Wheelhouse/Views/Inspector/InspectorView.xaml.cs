// PLACEHOLDER: built in the next phase
using System.Windows.Controls;
using Wheelhouse.Editor;

namespace Wheelhouse.Views.Inspector;

/// Right-hand inspector: controls for whatever is selected (or the canvas when nothing is).
public partial class InspectorView : UserControl
{
    public InspectorView(EditorModel model, LogoLibraryModel library)
    {
        Model = model;
        Library = library;
        InitializeComponent();
        DataContext = model;
    }

    public EditorModel Model { get; }
    /// Brand colours for the swatch strips.
    public LogoLibraryModel Library { get; }
}

// PLACEHOLDER: built in the next phase
using System.Windows.Controls;
using Wheelhouse.Editor;

namespace Wheelhouse.Views.Sidebar;

/// Left sidebar: the Brand (logo library and colours), Shapes, Text and Layers panels, switched
/// by <see cref="EditorModel.SidebarTab"/>.
public partial class SidebarView : UserControl
{
    public SidebarView(EditorModel model, LogoLibraryModel library)
    {
        Model = model;
        Library = library;
        InitializeComponent();
        DataContext = model;
    }

    public EditorModel Model { get; }
    public LogoLibraryModel Library { get; }
}

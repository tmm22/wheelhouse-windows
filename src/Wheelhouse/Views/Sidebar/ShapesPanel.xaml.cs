using System.Windows;
using System.Windows.Controls;
using Wheelhouse.Editor;
using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Views.Sidebar;

/// The Shapes panel (the Mac's ShapesPanel).
public partial class ShapesPanel : UserControl
{
    EditorModel? _model;

    public ShapesPanel() => InitializeComponent();

    public void Setup(EditorModel model) => _model = model;

    void ShapeClicked(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ShapeTile tile) _model?.AddShape(tile.Kind);
    }
}

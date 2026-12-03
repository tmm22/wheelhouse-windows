using System.Windows;
using System.Windows.Controls;
using Wheelhouse.Editor;
using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Views.Sidebar;

/// The Frames panel (the Mac's FramesPanel).
public partial class FramesPanel : UserControl
{
    FramesPanelViewModel? _panel;

    public FramesPanel() => InitializeComponent();

    public void Setup(EditorModel model)
    {
        _panel = new FramesPanelViewModel(model);
        DataContext = _panel;
    }

    void FrameClicked(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FrameTile tile) _panel?.AddCommand.Execute(tile);
    }
}

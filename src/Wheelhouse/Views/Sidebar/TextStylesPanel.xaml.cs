using System.Windows;
using System.Windows.Controls;
using Wheelhouse.Editor;
using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Views.Sidebar;

/// The Text panel (the Mac's TextStylesPanel). Adding text starts editing it on the canvas, so
/// the keyboard moves there.
public partial class TextStylesPanel : UserControl
{
    EditorModel? _model;

    public TextStylesPanel() => InitializeComponent();

    public void Setup(EditorModel model) => _model = model;

    void AddTextBox(object sender, RoutedEventArgs e) => Add(TextPreset.All[0]);

    void TextClicked(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TextStyleTile tile) Add(tile.Preset);
    }

    void Add(TextPreset preset)
    {
        if (_model is null) return;
        _model.AddText(preset);
        _model.CanvasCommands.FocusCanvas?.Invoke();
    }
}

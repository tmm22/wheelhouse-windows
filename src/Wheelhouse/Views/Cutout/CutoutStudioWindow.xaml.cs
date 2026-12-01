// PLACEHOLDER: built in the next phase
using System.Windows;
using Wheelhouse.Editor;

namespace Wheelhouse.Views.Cutout;

/// Refines an image's cut-out: subject picking, colour key, erase/keep brushes and edge
/// softening. Applies its result with <see cref="EditorModel.ApplyMask"/>.
public partial class CutoutStudioWindow : Window
{
    public CutoutStudioWindow(EditorModel model, Guid elementId)
    {
        Model = model;
        ElementId = elementId;
        InitializeComponent();
    }

    public EditorModel Model { get; }
    public Guid ElementId { get; }

    void Done(object sender, RoutedEventArgs e) => Close();
}

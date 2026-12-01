// PLACEHOLDER: built in the next phase
using System.Windows.Controls;
using System.Windows.Input;
using Wheelhouse.Editor;

namespace Wheelhouse.Views.Canvas;

/// The design canvas (drawing with SkiaSharp, hit testing, handles, snapping, in-place text
/// editing, drops). It fills in <see cref="EditorModel.CanvasCommands"/> and
/// <see cref="EditorModel.VisibleCenterProvider"/> for the rest of the window.
public partial class CanvasView : UserControl
{
    public CanvasView(EditorModel model)
    {
        Model = model;
        InitializeComponent();
        DataContext = model;
    }

    public EditorModel Model { get; }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Keyboard.Focus(this);
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Wheelhouse.Controls;
using Wheelhouse.Editor;
using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Views.Inspector;

/// Right-hand inspector: controls for whatever is selected (or the canvas when nothing is).
public partial class InspectorView : UserControl
{
    Window? _window;

    public InspectorView(EditorModel model, LogoLibraryModel library)
    {
        Model = model;
        Library = library;
        ViewModel = new InspectorViewModel(model, library);
        InitializeComponent();
        DataContext = ViewModel;
        ColorPicking.SetSources(this, ViewModel.Colors);
        NameBox.PreviewKeyDown += NameKeyDown;
        NameBox.LostKeyboardFocus += (_, _) => CommitName();
        NameBox.GotKeyboardFocus += (_, _) => NameBox.SelectAll();
        Loaded += (_, _) =>
        {
            ViewModel.Attach();
            if (Window.GetWindow(this) is { } window && _window is null)
            {
                _window = window;
                window.Closed += WindowClosed;
            }
        };
        Unloaded += (_, _) => ViewModel.Detach();
    }

    /// Lets go of the app-wide logo library and settings when the window closes.
    void WindowClosed(object? sender, EventArgs e)
    {
        if (_window is not null) _window.Closed -= WindowClosed;
        ViewModel.Dispose();
    }

    public EditorModel Model { get; }
    /// Brand colours for the swatch strips.
    public LogoLibraryModel Library { get; }
    public InspectorViewModel ViewModel { get; }

    // MARK: - Layer name (renamed when committed, so typing doesn't add an undo step per letter)

    void NameKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                CommitName();
                NameBox.SelectAll();
                e.Handled = true;
                break;
            case Key.Escape:
                ShowName();
                NameBox.SelectAll();
                e.Handled = true;
                break;
        }
    }

    void CommitName()
    {
        if (NameBox.Text != ViewModel.Header.Name) ViewModel.Header.Rename(NameBox.Text);
        ShowName();
    }

    void ShowName() => BindingOperations.GetBindingExpression(NameBox, TextBox.TextProperty)?.UpdateTarget();
}

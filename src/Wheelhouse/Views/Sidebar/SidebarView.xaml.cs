using System.Windows;
using System.Windows.Controls;
using Wheelhouse.Controls;
using Wheelhouse.Editor;
using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Views.Sidebar;

/// Left sidebar: the Brand (logo library and colours), Shapes, Frames, Text and Layers panels, switched
/// by <see cref="EditorModel.SidebarTab"/>.
public partial class SidebarView : UserControl
{
    Window? _window;

    public SidebarView(EditorModel model, LogoLibraryModel library)
    {
        Model = model;
        Library = library;
        Colors = new ColorSources(model, library);
        InitializeComponent();
        DataContext = model;
        ColorPicking.SetSources(this, Colors);
        BrandPanel.Setup(model, library, Colors);
        ShapesPanel.Setup(model);
        FramesPanel.Setup(model);
        TextPanel.Setup(model);
        LayersPanel.Setup(model);
        Loaded += (_, _) =>
        {
            Colors.Attach();
            if (Window.GetWindow(this) is { } window && _window is null)
            {
                _window = window;
                window.Closed += WindowClosed;
            }
        };
        Unloaded += (_, _) => Colors.Detach();
    }

    /// Lets go of the app-wide logo library and settings when the window closes, even for panels
    /// that were never shown (and so never unloaded).
    void WindowClosed(object? sender, EventArgs e)
    {
        if (_window is not null) _window.Closed -= WindowClosed;
        BrandPanel.Release();
        LayersPanel.Release();
        Colors.Detach();
    }

    public EditorModel Model { get; }
    public LogoLibraryModel Library { get; }

    /// Brand colours, the design's palette and recent colours for this window's colour controls.
    public ColorSources Colors { get; }
}

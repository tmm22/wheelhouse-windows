using System.Windows;
using System.Windows.Controls;
using Wheelhouse.Editor;
using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Views.Sidebar;

/// The Brand panel (the Mac's BrandPanel and BrandColorsSection).
public partial class BrandPanel : UserControl
{
    LogoPanelViewModel? _logos;

    public BrandPanel()
    {
        InitializeComponent();
        Loaded += (_, _) => _logos?.Attach();
        Unloaded += (_, _) => _logos?.Detach();
    }

    /// Connects the panel to a window's editor and the logo library.
    public void Setup(EditorModel model, LogoLibraryModel library, ColorSources colors)
    {
        _logos = new LogoPanelViewModel(model, library);
        LogoSection.DataContext = _logos;
        ColorSection.DataContext = new BrandColorsViewModel(colors);
    }

    /// Stops following the logo library for good (the window closed).
    public void Release() => _logos?.Detach();

    void LogoClicked(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is LogoTile tile) _logos?.PlaceCommand.Execute(tile);
    }
}

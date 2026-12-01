using System.Windows;
using System.Windows.Controls;
using Wheelhouse.Editor;
using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Views.Sidebar;

/// The Brand panel (the Mac's BrandPanel and BrandColorsSection). It follows the logo library only
/// while its tab is shown, and catches up when the tab comes back (logos added meanwhile, or a
/// folder changed in Settings).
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

    /// The logos the panel is showing (the automated walkthrough checks the panel catches up with
    /// the library after another tab was shown).
    internal IReadOnlyList<LogoTile> ShownTiles => LogoGrid.Items.OfType<LogoTile>().ToList();

    void LogoClicked(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is LogoTile tile) _logos?.PlaceCommand.Execute(tile);
    }
}

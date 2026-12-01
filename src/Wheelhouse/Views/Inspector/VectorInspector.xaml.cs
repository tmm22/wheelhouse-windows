using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Views.Inspector;

/// The Linked logo, Colours, One colour and Outline sections for vector artwork (the Mac's VectorInspector).
public partial class VectorInspector : UserControl
{
    public VectorInspector() => InitializeComponent();

    /// Opens File Explorer with the logo's file selected (the Mac's "Show in Finder").
    void ShowInExplorer(object sender, RoutedEventArgs e)
    {
        if ((DataContext as VectorInspectorViewModel)?.SourcePath is not { } path) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Win32Exception error)
        {
            MessageBox.Show(Window.GetWindow(this), error.Message, "File Explorer couldn't be opened", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}

// PLACEHOLDER: built in the next phase
using System.Windows;
using Wheelhouse.Editor;

namespace Wheelhouse.Views.Settings;

/// Logo folder, export defaults and snapping (everything in <see cref="Preferences"/>).
public partial class SettingsWindow : Window
{
    public SettingsWindow(Preferences preferences, LogoLibraryModel library)
    {
        Preferences = preferences;
        Library = library;
        InitializeComponent();
        DataContext = preferences;
    }

    public Preferences Preferences { get; }
    public LogoLibraryModel Library { get; }
}

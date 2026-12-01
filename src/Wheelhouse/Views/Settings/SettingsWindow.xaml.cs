using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Wheelhouse.Core;
using Wheelhouse.Editor;
using Wheelhouse.Shell;
using Wheelhouse.Views.Cutout;

namespace Wheelhouse.Views.Settings;

/// Logo folder, export defaults and snapping (everything in <see cref="Preferences"/> that the
/// Mac's Settings window offers). Changes apply straight away: the logo library reloads, the next
/// export uses the SVG setting, and every open design window picks up the snapping setting.
public partial class SettingsWindow : Window
{
    public SettingsWindow(Preferences preferences, LogoLibraryModel library)
    {
        Preferences = preferences;
        Library = library;
        InitializeComponent();
        DataContext = this;
        Preferences.PropertyChanged += PreferencesChanged;
        Library.PropertyChanged += LibraryChanged;
        UpdateFolderState();
        if (!BackgroundRemover.IsModelAvailable)
        {
            ModelMissingText.Text = BackgroundRemovalException.Describe(BackgroundRemovalError.ModelUnavailable);
            ModelMissingNote.Visibility = Visibility.Visible;
        }
    }

    public Preferences Preferences { get; }
    public LogoLibraryModel Library { get; }

    void PreferencesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Editor.Preferences.LogoFolder)) UpdateFolderState();
    }

    void LibraryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LogoLibraryModel.Items) or nameof(LogoLibraryModel.IsLoading)) UpdateFolderState();
        if (e.PropertyName == nameof(LogoLibraryModel.FolderMissing) && Library.FolderMissing)
        {
            Dispatcher.BeginInvoke(() => Narrator.Announce(FolderMissingText), DispatcherPriority.Background);
        }
    }

    void UpdateFolderState()
    {
        static string Trimmed(string path) => path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        UseDefaultButton.IsEnabled = !string.Equals(Trimmed(Preferences.LogoFolder), Trimmed(Preferences.DefaultLogoFolder),
                                                    StringComparison.OrdinalIgnoreCase);
        int count = Library.Items.Count;
        LogoCount.Text = Library.IsLoading ? "Reading the folder…" : count == 1 ? "1 logo file" : $"{count} logo files";
    }

    void ChooseFolder(object sender, RoutedEventArgs e)
    {
        if (FileDialogs.ChooseLogoFolder(this, Preferences.LogoFolder) is { } folder) Preferences.LogoFolder = folder;
    }

    void UseDefaultFolder(object sender, RoutedEventArgs e) => Preferences.LogoFolder = Preferences.DefaultLogoFolder;

    /// Opens the folder in File Explorer, or asks for one if it doesn't exist (as on the Mac).
    void ShowFolder(object sender, RoutedEventArgs e)
    {
        var folder = Preferences.LogoFolder;
        if (!Directory.Exists(folder))
        {
            ChooseFolder(sender, e);
            return;
        }
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    /// Saves the setting and switches snapping in every open design window too.
    void SnappingClicked(object sender, RoutedEventArgs e)
    {
        bool enabled = SnappingBox.IsChecked == true;
        Preferences.SnappingEnabled = enabled;
        foreach (var window in Application.Current.Windows.OfType<EditorWindow>()) window.ViewModel.Model.SnappingEnabled = enabled;
    }

    void CloseClicked(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        Preferences.PropertyChanged -= PreferencesChanged;
        Library.PropertyChanged -= LibraryChanged;
    }
}

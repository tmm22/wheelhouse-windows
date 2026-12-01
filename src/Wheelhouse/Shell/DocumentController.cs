using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Shell;
using System.Windows.Threading;
using Wheelhouse.Core;
using Wheelhouse.Editor;
using Wheelhouse.Views.Settings;

namespace Wheelhouse.Shell;

/// The app's documents and their windows, like AppKit's NSDocumentController: new, open, open
/// recent (also on the taskbar Jump List), reopening work after a crash, autosave every 30 seconds
/// while there are unsaved changes, and quitting.
public sealed class DocumentController
{
    /// How often unsaved changes are written to the autosave folder.
    public static readonly TimeSpan AutosaveInterval = TimeSpan.FromSeconds(30);

    readonly List<EditorWindow> _windows = [];
    readonly DispatcherTimer _autosaveTimer;
    int _untitledCount;
    bool _exiting;
    SettingsWindow? _settings;

    public DocumentController(Preferences preferences, LogoLibraryModel library)
    {
        Preferences = preferences;
        Library = library;
        Services = new EditorServices { Preferences = preferences };
        _autosaveTimer = new DispatcherTimer(AutosaveInterval, DispatcherPriority.Background, (_, _) => _ = AutosaveAll(), Dispatcher.CurrentDispatcher);
    }

    public Preferences Preferences { get; }
    public LogoLibraryModel Library { get; }
    public EditorServices Services { get; }
    public AutosaveStore Autosaves { get; } = new(AutosaveStore.DefaultDirectory);
    public VersionStore Versions { get; } = new(VersionStore.DefaultDirectory);

    /// Open design windows, oldest first.
    public IReadOnlyList<EditorWindow> Windows => _windows;

    /// Raised when a window opens or closes, or a document's name changes.
    public event EventHandler? WindowsChanged;

    // MARK: - Launch

    /// Offers to recover work from a crash, then opens what the command line asked for (or a new design).
    public void Start(LaunchOptions options)
    {
        RecoverAutosaves();
        foreach (var path in options.Files) Open(path);
        if (options.NewDesign || _windows.Count == 0) NewDocument();
        _autosaveTimer.Start();
    }

    /// A launch handed over by a second copy of Wheelhouse: files double-clicked in Explorer, the
    /// Jump List, or starting Wheelhouse again (which opens a new design window, as Windows apps do).
    public void HandleLaunch(LaunchOptions options)
    {
        foreach (var path in options.Files) Open(path);
        if (options.NewDesign || options.Files.Count == 0) NewDocument();
        if (_windows.LastOrDefault() is { } front)
        {
            if (front.WindowState == WindowState.Minimized) front.WindowState = WindowState.Normal;
            front.Activate();
        }
    }

    void RecoverAutosaves()
    {
        IReadOnlyList<AutosaveEntry> entries;
        try
        {
            entries = Autosaves.Entries();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }
        if (entries.Count == 0) return;
        var names = string.Join("\n", entries.Select(e => $"• {e.DisplayName} ({e.SavedAt.LocalDateTime:g})"));
        int choice = PromptDialog.Ask(null, AppIdentity.ProductName,
            entries.Count == 1 ? "Wheelhouse closed before a design was saved. Recover it?" : $"Wheelhouse closed before {entries.Count} designs were saved. Recover them?",
            names + "\n\nRecovered designs open with their changes, ready to save.", ["Recover", "Discard"], defaultAnswer: 0, cancelAnswer: 0);
        foreach (var entry in entries)
        {
            if (choice != 0)
            {
                Autosaves.Remove(entry.Id);
                continue;
            }
            try
            {
                var document = DesignDocument.Recover(entry, Services);
                if (document.IsUntitled) _untitledCount++;
                Show(document);
            }
            catch (Exception e) when (e is IOException or DesignFormatException or UnauthorizedAccessException)
            {
                MessageBox.Show($"“{entry.DisplayName}” couldn't be recovered.\n\n{e.Message}", AppIdentity.ProductName,
                                MessageBoxButton.OK, MessageBoxImage.Warning);
                Autosaves.Remove(entry.Id);
            }
        }
    }

    // MARK: - Documents

    /// A new, empty design ("Untitled", "Untitled 2"…).
    public EditorWindow NewDocument()
    {
        var document = new DesignDocument(new EditorModel(new Design(), Services));
        _untitledCount++;
        if (_untitledCount > 1) document.SetUntitledName($"{DesignDocument.UntitledName} {_untitledCount}");
        return Show(document);
    }

    /// File ▸ New Design from SVG or Image…
    public void NewDesignFromFile(Window? owner)
    {
        if (FileDialogs.ChooseImages(owner, "Start a new design from an SVG or image", multiple: false) is [var path]) NewDesignFromFile(path);
    }

    /// A new design sized to an SVG or image file, with the file placed in it.
    public void NewDesignFromFile(string path)
    {
        try
        {
            Show(DesignDocument.NewFromFile(path, Services), replaceEmptyWindow: true);
        }
        catch (Exception e)
        {
            MessageBox.Show($"“{Path.GetFileName(path)}” couldn't be opened.\n\n{e.Message}", AppIdentity.ProductName,
                            MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// Opens <paramref name="design"/> as a new untitled document (Browse Versions ▸ Open a Copy).
    public void OpenCopy(Design design, string name)
    {
        var document = new DesignDocument(new EditorModel(design, Services), displayName: name);
        document.MarkDirty();
        Show(document);
    }

    public void OpenWithDialog(Window? owner)
    {
        foreach (var path in FileDialogs.OpenDesigns(owner)) Open(path);
    }

    /// Opens a .wheelhouse file (or brings its window forward); SVGs and images start new designs.
    public void Open(string path)
    {
        if (!Path.GetExtension(path).Equals(DesignDocument.FileExtension, StringComparison.OrdinalIgnoreCase))
        {
            NewDesignFromFile(path);
            return;
        }
        var full = Path.GetFullPath(path);
        if (_windows.FirstOrDefault(w => string.Equals(w.ViewModel.Document.FilePath, full, StringComparison.OrdinalIgnoreCase)) is { } open)
        {
            open.Activate();
            return;
        }
        try
        {
            var document = DesignDocument.Open(full, Services);
            Show(document, replaceEmptyWindow: true);
            NoteRecent(full);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DesignFormatException)
        {
            if (e is FileNotFoundException or DirectoryNotFoundException) Preferences.RemoveRecentDocument(full);
            MessageBox.Show($"“{Path.GetFileName(full)}” couldn't be opened.\n\n{e.Message}", AppIdentity.ProductName,
                            MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    EditorWindow Show(DesignDocument document, bool replaceEmptyWindow = false)
    {
        // Like the Mac, opening a file replaces the untouched empty window shown at launch.
        var replaced = replaceEmptyWindow && _windows.Count == 1 && _windows[0].ViewModel.Document.IsReplaceable ? _windows[0] : null;
        document.Versions = Versions;
        document.Autosaves = Autosaves;
        var window = new EditorWindow(document, this);
        if (replaced is not null)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = replaced.Left;
            window.Top = replaced.Top;
            window.Width = replaced.Width;
            window.Height = replaced.Height;
            window.WindowState = replaced.WindowState;
        }
        else if (_windows.LastOrDefault() is { WindowState: WindowState.Normal } last)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = last.Left + 28;
            window.Top = last.Top + 28;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        _windows.Add(window);
        document.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DesignDocument.DisplayName)) WindowsChanged?.Invoke(this, EventArgs.Empty);
        };
        window.Show();
        window.Activate();
        replaced?.Close();
        WindowsChanged?.Invoke(this, EventArgs.Empty);
        return window;
    }

    internal void WindowClosed(EditorWindow window)
    {
        _windows.Remove(window);
        window.ViewModel.Document.DiscardAutosave();
        WindowsChanged?.Invoke(this, EventArgs.Empty);
        if (_windows.Count == 0) Application.Current.Shutdown();
    }

    /// Adds a file to File ▸ Open Recent and the taskbar Jump List.
    public void NoteRecent(string path)
    {
        Preferences.NoteDocumentOpened(path);
        try
        {
            JumpList.AddToRecentCategory(path);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // The Jump List needs the file type registered (done by the installer); the menu still works.
        }
    }

    // MARK: - Autosave

    async Task AutosaveAll()
    {
        foreach (var window in _windows.ToList())
        {
            try
            {
                await window.ViewModel.Document.AutosaveIfNeededAsync();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Try again at the next interval; the document itself is unaffected.
            }
        }
    }

    // MARK: - Quitting

    /// File ▸ Exit: closes every window, asking about unsaved changes; stops if any is cancelled.
    public void Exit()
    {
        _exiting = true;
        foreach (var window in _windows.ToList())
        {
            window.Close(); // the last window to close shuts the app down
            if (!_exiting) return;
        }
    }

    /// Called when the user cancels closing a window, which also cancels quitting.
    internal void CancelExit() => _exiting = false;

    // MARK: - App windows and the logo folder

    public void ShowSettings()
    {
        if (_settings is null)
        {
            _settings = new SettingsWindow(Preferences, Library);
            _settings.Closed += (_, _) => _settings = null;
            _settings.Show();
        }
        _settings.Activate();
    }

    /// Opens the logo folder in File Explorer (or asks for one if it doesn't exist).
    public void RevealLogoFolder(Window? owner)
    {
        var folder = Preferences.LogoFolder;
        if (!Directory.Exists(folder))
        {
            ChooseLogoFolder(owner);
            return;
        }
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    public void ChooseLogoFolder(Window? owner)
    {
        if (FileDialogs.ChooseLogoFolder(owner, Preferences.LogoFolder) is { } folder) Preferences.LogoFolder = folder;
    }

    /// Puts New Design on the taskbar Jump List and shows recent designs there.
    public static void ConfigureJumpList(Application app)
    {
        var jumpList = new JumpList { ShowRecentCategory = true, ShowFrequentCategory = false };
        jumpList.JumpItems.Add(new JumpTask
        {
            Title = "New Design",
            Description = "Start a new, empty design",
            Arguments = "--new",
            ApplicationPath = Environment.ProcessPath,
            IconResourcePath = Environment.ProcessPath,
            IconResourceIndex = 0,
        });
        JumpList.SetJumpList(app, jumpList);
        jumpList.Apply();
    }
}

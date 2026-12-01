using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Threading;
using Wheelhouse.Core;
using Wheelhouse.Editor;
using Wheelhouse.Views.Settings;

namespace Wheelhouse.Shell;

/// The app's documents and their windows, like AppKit's NSDocumentController: new, open, open
/// recent (also on the taskbar Jump List), reopening work after a crash and the designs that were
/// open last time, autosave every 30 seconds while there are unsaved changes, renaming, quitting,
/// and keeping unsaved work safe when Windows signs out, restarts or shuts down.
public sealed class DocumentController
{
    /// How often unsaved changes are written to the autosave folder.
    public static readonly TimeSpan AutosaveInterval = TimeSpan.FromSeconds(30);

    /// What Windows shows for Wheelhouse when signing out or restarting while designs are unsaved.
    public const string ShutdownBlockReason = "Wheelhouse has unsaved designs";

    readonly List<EditorWindow> _windows = [];
    readonly DispatcherTimer _autosaveTimer;
    int _untitledCount;
    bool _exiting;
    bool _sessionEnding;
    EditorWindow? _blockingWindow;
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

    /// Windows is ending the session: windows close without asking, and unsaved designs keep their
    /// recovery copies for the next launch.
    public bool IsSessionEnding => _sessionEnding;

    // MARK: - Launch

    /// Offers to recover work from a crash, reopens the designs that were open when Wheelhouse last
    /// closed (unless the launch asked for particular files), then opens what the command line asked
    /// for (or a new design).
    public void Start(LaunchOptions options)
    {
        // The automated walkthrough can't answer the recovery question, so it starts afresh.
        if (options.SnapshotDirectory is null) RecoverAutosaves();
        foreach (var path in SessionRestore.DocumentsToReopen(Preferences, options, _windows.Select(w => w.ViewModel.Document.FilePath)))
        {
            Open(path, quietly: true);
        }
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
            Alerts.Show(_windows.LastOrDefault(), HeifSupport.ImportFailure($"“{Path.GetFileName(path)}” couldn't be opened.", path, e));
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
    /// <paramref name="quietly"/> (reopening last session's designs) logs problems instead of
    /// showing them and leaves Open Recent's order alone.
    public void Open(string path, bool quietly = false)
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
            if (!quietly) NoteRecent(full);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DesignFormatException)
        {
            if (quietly)
            {
                ErrorLog.Write($"Reopening “{full}” from the last session", e);
                return;
            }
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
        else
        {
            WindowPlacement.Apply(window, _windows.LastOrDefault());
        }
        window.Closing += (_, _) => WindowPlacement.Remember(window);
        _windows.Add(window);
        document.PropertyChanged += DocumentChanged;
        window.Show();
        window.Activate();
        replaced?.Close();
        WindowsChanged?.Invoke(this, EventArgs.Empty);
        NoteOpenDocuments();
        UpdateShutdownBlock();
        return window;
    }

    void DocumentChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DesignDocument.DisplayName):
                WindowsChanged?.Invoke(this, EventArgs.Empty);
                break;
            case nameof(DesignDocument.FilePath):
                NoteOpenDocuments();
                break;
            case nameof(DesignDocument.IsDirty):
                UpdateShutdownBlock();
                break;
        }
    }

    /// A design window has closed. Its recovery copy goes unless it holds unsaved work nobody chose
    /// to discard (Windows ended the session), and the list of designs to reopen next time follows
    /// along, except while quitting or for the last window (closing that quits Wheelhouse, so its
    /// design reopens at the next launch).
    internal void WindowClosed(EditorWindow window, bool userDecided)
    {
        _windows.Remove(window);
        var document = window.ViewModel.Document;
        document.PropertyChanged -= DocumentChanged;
        document.WindowClosed(userDecided);
        WindowsChanged?.Invoke(this, EventArgs.Empty);
        if (ReferenceEquals(window, _blockingWindow)) _blockingWindow = null;
        UpdateShutdownBlock();
        if (_windows.Count == 0)
        {
            Application.Current.Shutdown();
            return;
        }
        NoteOpenDocuments();
    }

    /// Keeps <see cref="Preferences.OpenDocuments"/> listing the saved designs that are open, so
    /// they reopen at the next launch (left alone while quitting).
    void NoteOpenDocuments()
    {
        if (_exiting || _sessionEnding) return;
        Preferences.OpenDocuments = _windows.Select(w => w.ViewModel.Document.FilePath).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // MARK: - Renaming

    /// File ▸ Rename…: asks for a new name and renames the file, keeping Open Recent, the Jump List
    /// and the designs to reopen pointing at it.
    public void Rename(EditorWindow window)
    {
        var document = window.ViewModel.Document;
        if (document.FilePath is not { } oldPath) return;
        document.Model.EndTextEditing(commit: true);
        var folder = Path.GetDirectoryName(oldPath)!;
        var name = PromptDialog.AskText(window, "Rename", $"Rename “{document.DisplayName}”",
                                        $"The file stays in {folder}.", document.DisplayName, "Rename",
                                        text => NameProblem(text, folder, oldPath));
        if (name is null) return;
        bool wasRecent = Preferences.RecentDocuments.Contains(oldPath, StringComparer.OrdinalIgnoreCase);
        RecentDestinations.Remove(oldPath);
        try
        {
            document.Rename(name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            MessageBox.Show(window, e.Message, $"“{document.DisplayName}” couldn't be renamed", MessageBoxButton.OK, MessageBoxImage.Warning);
            if (wasRecent) NoteRecent(oldPath);
            return;
        }
        if (document.FilePath is not { } newPath) return;
        Preferences.RenameDocument(oldPath, newPath);
        if (wasRecent) NoteRecent(newPath);
        NoteOpenDocuments();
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

    /// What's wrong with a new name for the file at <paramref name="oldPath"/>, or null if it's fine.
    static string? NameProblem(string text, string folder, string oldPath)
    {
        if (DesignFileName.Validate(text, out var error) is not { } fileName) return error;
        var newPath = Path.Combine(folder, fileName);
        bool sameFile = string.Equals(newPath, oldPath, StringComparison.OrdinalIgnoreCase);
        return !sameFile && (File.Exists(newPath) || Directory.Exists(newPath))
            ? $"There's already a file called “{fileName}” in this folder. Choose another name."
            : null;
    }

    // MARK: - Quitting

    /// File ▸ Exit: closes every window, asking about unsaved changes; stops if any is cancelled.
    /// The designs open now are the ones reopened at the next launch.
    public void Exit()
    {
        NoteOpenDocuments();
        _exiting = true;
        foreach (var window in _windows.ToList())
        {
            window.Close(); // the last window to close shuts the app down
            if (!_exiting) return;
        }
    }

    /// Called when the user cancels closing a window, which also cancels quitting.
    internal void CancelExit()
    {
        if (!_exiting) return;
        _exiting = false;
        NoteOpenDocuments();
    }

    // MARK: - Signing out, restarting and shutting down

    /// Windows is signing out, restarting or shutting down (Application.SessionEnding), when there's
    /// no time to ask about each design. Every unsaved design's recovery copy is written at once and
    /// kept. With unsaved designs, Wheelhouse asks Windows to wait: Windows then lists it with
    /// <see cref="ShutdownBlockReason"/>, so the user can go back and save, or carry on anyway and
    /// get the designs back from the recovery copies at the next launch.
    internal void SessionEnding(SessionEndingCancelEventArgs e)
    {
        var unsaved = SessionEnd.SecureUnsavedWork(_windows.Select(w => w.ViewModel.Document),
            (document, error) => ErrorLog.Write($"Writing the recovery copy of “{document.DisplayName}” as Windows ended the session", error));
        if (unsaved.Count > 0 && App.Options.SnapshotDirectory is null)
        {
            UpdateShutdownBlock();
            e.Cancel = true;
            return;
        }
        // Nothing unsaved (or Windows insists): the windows close without asking, keeping the
        // designs to reopen as they are.
        _sessionEnding = true;
    }

    /// Registers <see cref="ShutdownBlockReason"/> with Windows while any design has unsaved
    /// changes (on one of the design windows, as Windows requires), and removes it when none has.
    void UpdateShutdownBlock()
    {
        bool unsaved = _windows.Any(w => w.ViewModel.Document.IsDirty);
        var target = unsaved ? _blockingWindow ?? _windows.FirstOrDefault(w => new WindowInteropHelper(w).Handle != 0) : null;
        if (ReferenceEquals(target, _blockingWindow)) return;
        if (_blockingWindow is { } previous && new WindowInteropHelper(previous).Handle is var oldHandle && oldHandle != 0)
        {
            NativeMethods.ShutdownBlockReasonDestroy(oldHandle);
        }
        _blockingWindow = null;
        if (target is not null && NativeMethods.ShutdownBlockReasonCreate(new WindowInteropHelper(target).Handle, ShutdownBlockReason))
        {
            _blockingWindow = target;
        }
    }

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

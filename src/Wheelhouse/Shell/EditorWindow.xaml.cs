using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Wheelhouse.Core;
using Wheelhouse.Editor;
using Wheelhouse.Views.Canvas;
using Wheelhouse.Views.Cutout;
using Wheelhouse.Views.Export;
using Wheelhouse.Views.Inspector;
using Wheelhouse.Views.Sidebar;

namespace Wheelhouse.Shell;

/// One design window: sidebar (library), canvas and inspector, with the menu bar and toolbar.
/// The window hosts the views, presents the Cut-out Studio and Export dialogs when the model asks
/// for them, accepts dropped files and asks about unsaved changes when closing.
public partial class EditorWindow : Window
{
    public static readonly Nudge NudgeLeft = new(-1, 0);
    public static readonly Nudge NudgeRight = new(1, 0);
    public static readonly Nudge NudgeUp = new(0, -1);
    public static readonly Nudge NudgeDown = new(0, 1);

    readonly DocumentController _controller;
    readonly EditorCommandHandler _commands;
    readonly List<Action> _unsubscribe = [];
    GridLength _sidebarWidth = new(PaneLayout.DefaultSidebarWidth);
    GridLength _inspectorWidth = new(PaneLayout.DefaultInspectorWidth);
    CutoutStudioWindow? _cutout;
    ExportWindow? _export;
    (WindowState State, WindowStyle Style, ResizeMode Resize)? _beforeFullScreen;
    bool _closeConfirmed;

    public EditorWindow(DesignDocument document, DocumentController controller)
    {
        _controller = controller;
        ViewModel = new EditorWindowViewModel(document, controller.Library);
        InitializeComponent();
        DataContext = ViewModel;

        var model = document.Model;
        CanvasContent.Content = new CanvasView(model);
        SidebarHost.Content = new SidebarView(model, controller.Library);
        InspectorHost.Content = new InspectorView(model, controller.Library);

        _commands = new EditorCommandHandler(this, ViewModel, controller);
        CommandBindings.AddRange(_commands.CreateBindings().ToList());
        // Double-clicking an empty frame, its inspector and the Frame menu ask for a photo here.
        model.CanvasCommands.ChoosePhotoForFrame = _commands.ChoosePhotoForFrame;
        _unsubscribe.Add(() => model.CanvasCommands.ChoosePhotoForFrame = null);

        DynamicMenus.FillShapes(InsertShapeMenu);
        DynamicMenus.FillShapes(ShapeDropDown);
        _unsubscribe.Add(DynamicMenus.BindLogos(InsertLogoMenu, controller.Library));
        _unsubscribe.Add(DynamicMenus.BindLogos(LogoDropDown, controller.Library));
        _unsubscribe.Add(DynamicMenus.BindRecentDocuments(OpenRecentMenu, controller.Preferences));
        _unsubscribe.Add(DynamicMenus.BindWindows(WindowMenu, WindowMenu.Items.Count, controller, this));

        model.PropertyChanged += ModelChanged;
        model.AlertRequested += ShowAlert;
        ViewModel.PropertyChanged += ViewModelChanged;
        ApplyPaneLayout(WindowPlacement.LoadPanes());
        SidebarSplitter.DragCompleted += (_, _) => WindowPlacement.RememberPanes(CurrentPaneLayout());
        InspectorSplitter.DragCompleted += (_, _) => WindowPlacement.RememberPanes(CurrentPaneLayout());
        _unsubscribe.Add(() =>
        {
            model.PropertyChanged -= ModelChanged;
            model.AlertRequested -= ShowAlert;
            ViewModel.PropertyChanged -= ViewModelChanged;
            ViewModel.Detach();
        });

        Drop += DropFiles;
        DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        Loaded += (_, _) =>
        {
            model.CanvasCommands.ZoomToFit?.Invoke();
            if (model.CanvasCommands.FocusCanvas is { } focus) focus();
            else (CanvasContent.Content as UIElement)?.Focus();
        };
    }

    public EditorWindowViewModel ViewModel { get; }

    /// Saves the document (asking for a file name for new designs). False if cancelled or failed.
    public bool Save() => _commands.Save();

    // MARK: - Presenting dialogs the model asks for

    void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(EditorModel.CutoutElementId):
                Dispatcher.InvokeAsync(SyncCutout, DispatcherPriority.Background);
                break;
            case nameof(EditorModel.IsExportSheetPresented):
                Dispatcher.InvokeAsync(SyncExport, DispatcherPriority.Background);
                break;
        }
    }

    void SyncCutout()
    {
        var model = ViewModel.Model;
        if (model.CutoutElementId is { } id && _cutout is null)
        {
            if (model.Design.FindElement(id) is not { Kind: ElementKind.Image })
            {
                model.CutoutElementId = null;
                return;
            }
            _cutout = new CutoutStudioWindow(model, id) { Owner = this };
            _cutout.ShowDialog();
            _cutout = null;
            model.CutoutElementId = null;
        }
        else if (model.CutoutElementId is null && _cutout is { } open)
        {
            open.Close();
        }
    }

    void SyncExport()
    {
        var model = ViewModel.Model;
        if (model.IsExportSheetPresented && _export is null)
        {
            _export = new ExportWindow(model, ViewModel.Document.DisplayName) { Owner = this };
            _export.ShowDialog();
            _export = null;
            model.IsExportSheetPresented = false;
        }
        else if (!model.IsExportSheetPresented && _export is { } open)
        {
            open.Close();
        }
    }

    void ShowAlert(object? sender, EditorAlertEventArgs e) => Alerts.Show(this, e.Alert);

    // MARK: - Panes and full screen

    void ViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(EditorWindowViewModel.IsSidebarVisible):
                ShowPane(SidebarColumn, ViewModel.IsSidebarVisible, ref _sidebarWidth, PaneLayout.SidebarMinWidth);
                if (IsLoaded) WindowPlacement.RememberPanes(CurrentPaneLayout());
                break;
            case nameof(EditorWindowViewModel.IsInspectorVisible):
                ShowPane(InspectorColumn, ViewModel.IsInspectorVisible, ref _inspectorWidth, PaneLayout.InspectorMinWidth);
                if (IsLoaded) WindowPlacement.RememberPanes(CurrentPaneLayout());
                break;
        }
    }

    /// Opens the window with the sidebar and inspector as they were last left.
    void ApplyPaneLayout(PaneLayout layout)
    {
        _sidebarWidth = new GridLength(layout.SidebarWidth);
        _inspectorWidth = new GridLength(layout.InspectorWidth);
        SidebarColumn.Width = _sidebarWidth;
        InspectorColumn.Width = _inspectorWidth;
        ViewModel.IsSidebarVisible = layout.SidebarVisible;
        ViewModel.IsInspectorVisible = layout.InspectorVisible;
    }

    /// The panes' widths (as shown, or as they will be when shown again) and visibility.
    PaneLayout CurrentPaneLayout() => new PaneLayout
    {
        SidebarWidth = ViewModel.IsSidebarVisible && SidebarColumn.ActualWidth > 0 ? SidebarColumn.ActualWidth : _sidebarWidth.Value,
        InspectorWidth = ViewModel.IsInspectorVisible && InspectorColumn.ActualWidth > 0 ? InspectorColumn.ActualWidth : _inspectorWidth.Value,
        SidebarVisible = ViewModel.IsSidebarVisible,
        InspectorVisible = ViewModel.IsInspectorVisible,
    }.Clamped();

    /// Collapses a side column to nothing, or restores it at the width it had.
    static void ShowPane(ColumnDefinition column, bool visible, ref GridLength savedWidth, double minWidth)
    {
        if (visible)
        {
            column.MinWidth = minWidth;
            column.Width = savedWidth;
        }
        else
        {
            savedWidth = column.Width;
            column.MinWidth = 0;
            column.Width = new GridLength(0);
        }
    }

    /// Fills the screen without the title bar (F11), or goes back.
    public void ToggleFullScreen()
    {
        if (_beforeFullScreen is { } before)
        {
            WindowStyle = before.Style;
            ResizeMode = before.Resize;
            WindowState = before.State;
            _beforeFullScreen = null;
            return;
        }
        _beforeFullScreen = (WindowState, WindowStyle, ResizeMode);
        WindowState = WindowState.Normal; // re-maximising applies the borderless style
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Maximized;
    }

    // MARK: - Drag and drop

    /// Designs open in their own window; images and SVGs are added to this design.
    /// (The canvas handles drops onto the artboard itself, placing them where they land.)
    void DropFiles(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;
        e.Handled = true;
        var designs = paths.Where(p => Path.GetExtension(p).Equals(DesignDocument.FileExtension, StringComparison.OrdinalIgnoreCase)).ToList();
        var others = paths.Except(designs).ToList();
        foreach (var design in designs) _controller.Open(design);
        if (others.Count > 0)
        {
            var library = ViewModel.Model.Preferences.LogoFolder;
            bool linked = others.All(p => string.Equals(Path.GetDirectoryName(Path.GetFullPath(p)), Path.GetFullPath(library),
                                                        StringComparison.OrdinalIgnoreCase));
            ViewModel.Model.ImportFiles(others, linked: linked);
            Activate();
        }
    }

    // MARK: - Closing

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _closeConfirmed) return;
        // Windows is ending the session: no time to ask. Unsaved changes stay in the recovery copy.
        if (_controller.IsSessionEnding)
        {
            WindowPlacement.RememberPanes(CurrentPaneLayout());
            return;
        }
        if (!ConfirmClose())
        {
            e.Cancel = true;
            _controller.CancelExit();
            return;
        }
        WindowPlacement.RememberPanes(CurrentPaneLayout());
    }

    /// Asks what to do with unsaved changes. True when the window may close.
    bool ConfirmClose()
    {
        var document = ViewModel.Document;
        document.Model.EndTextEditing(commit: true);
        if (!document.IsDirty) return _closeConfirmed = true;
        Activate();
        int choice = PromptDialog.Ask(this, AppIdentity.ProductName, $"Do you want to save the changes to “{document.DisplayName}”?",
                                      "Your changes will be lost if you don't save them.", ["Save", "Don't Save", "Cancel"],
                                      defaultAnswer: 0, cancelAnswer: 2);
        switch (choice)
        {
            case 0:
                return _closeConfirmed = Save();
            case 1:
                document.DiscardAutosave();
                return _closeConfirmed = true;
            default:
                return false;
        }
    }

    /// Closes without asking about unsaved changes, which are discarded (the automated walkthrough's clean-up).
    internal void CloseDiscardingChanges()
    {
        _closeConfirmed = true;
        ViewModel.Document.DiscardAutosave();
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        foreach (var unsubscribe in _unsubscribe) unsubscribe();
        _controller.WindowClosed(this, userDecided: _closeConfirmed);
    }
}

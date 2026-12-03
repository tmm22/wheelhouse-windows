using System.Globalization;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Input;
using Wheelhouse.Core;
using Wheelhouse.Editor;

namespace Wheelhouse.Shell;

/// What each command does in one editor window, and when it is available (the Mac version's
/// action methods and validateMenuItem in EditorWindowController). The window adds
/// <see cref="CreateBindings"/> to its CommandBindings.
public sealed class EditorCommandHandler(EditorWindow window, EditorWindowViewModel viewModel, DocumentController controller)
{
    DesignDocument Document => viewModel.Document;
    EditorModel Model => viewModel.Model;
    Preferences Preferences => Model.Preferences;

    bool HasSelection => Model.HasSelection;
    bool HasUnlockedSelection => Model.SelectedElements.Any(e => !e.IsLocked);
    Element? SingleImage => Model.SingleSelection is { Kind: ElementKind.Image } e ? e : null;
    Element? UnlockedFrame => Model.SelectedFrame?.Element is { IsLocked: false } e ? e : null;

    public IEnumerable<CommandBinding> CreateBindings()
    {
        var bindings = new List<CommandBinding>();
        void On(ICommand command, Action<object?> execute, Func<object?, bool>? canExecute = null) =>
            bindings.Add(new CommandBinding(command,
                (_, e) => { execute(e.Parameter); e.Handled = true; },
                (_, e) => { e.CanExecute = canExecute?.Invoke(e.Parameter) ?? true; e.Handled = true; }));
        void Do(ICommand command, Action execute, Func<bool>? canExecute = null) =>
            On(command, _ => execute(), canExecute is null ? null : _ => canExecute());

        // File
        Do(ApplicationCommands.New, () => controller.NewDocument());
        Do(EditorCommands.NewFromFile, () => controller.NewDesignFromFile(window));
        Do(ApplicationCommands.Open, () => controller.OpenWithDialog(window));
        On(EditorCommands.OpenRecent, p => { if (p is string path) controller.Open(path); }, p => p is string);
        Do(EditorCommands.ClearRecent, Preferences.ClearRecentDocuments, () => Preferences.RecentDocuments.Count > 0);
        Do(EditorCommands.CloseWindow, window.Close);
        Do(ApplicationCommands.Save, () => Save());
        Do(EditorCommands.SaveAs, () => SaveAs());
        Do(EditorCommands.Rename, () => controller.Rename(window), () => !Document.IsUntitled);
        Do(EditorCommands.RevertToSaved, RevertToSaved, () => !Document.IsUntitled && Document.IsDirty);
        Do(EditorCommands.BrowseVersions, () => new VersionsWindow(Document, controller) { Owner = window }.ShowDialog(), () => !Document.IsUntitled);
        Do(EditorCommands.Import, Import);
        Do(EditorCommands.Export, () =>
        {
            Model.EndTextEditing(commit: true);
            Model.IsExportSheetPresented = true;
        });
        Do(EditorCommands.SaveSelectionToLogoLibrary, SaveSelectionToLogoLibrary, () => HasSelection);
        Do(EditorCommands.PageSetup, () => DesignPrinter.PageSetup(window, Document, viewModel.PrintSetup));
        Do(ApplicationCommands.Print, () => DesignPrinter.Print(window, Document, viewModel.PrintSetup));
        Do(EditorCommands.Settings, controller.ShowSettings);
        Do(EditorCommands.Exit, controller.Exit);

        // Edit
        Do(ApplicationCommands.Undo, Model.Undo, () => Model.UndoManager.CanUndo);
        Do(ApplicationCommands.Redo, Model.Redo, () => Model.UndoManager.CanRedo);
        Do(ApplicationCommands.Cut, () =>
        {
            if (CopySelection()) Model.DeleteSelection();
        }, () => HasSelection);
        Do(ApplicationCommands.Copy, () =>
        {
            if (CopySelection()) Model.ShowToast(Model.Selection.Count == 1 ? "Copied" : $"Copied {Model.Selection.Count} items");
        }, () => HasSelection);
        Do(ApplicationCommands.Paste, Paste, WindowsClipboard.CanPaste);
        Do(EditorCommands.CopyAsPng, CopyAsPng, () => HasSelection);
        Do(EditorCommands.Duplicate, () => Model.DuplicateSelection(), () => HasSelection);
        Do(ApplicationCommands.Delete, Model.DeleteSelection, () => HasSelection);
        Do(ApplicationCommands.SelectAll, Model.SelectAll, () => Model.Design.Elements.Count > 0);
        Do(EditorCommands.DeselectAll, Model.DeselectAll, () => HasSelection);
        Do(EditorCommands.EditText, () =>
        {
            if (Model.SingleSelection is { Kind: ElementKind.Text } text) Model.BeginTextEditing(text.Id);
            Model.CanvasCommands.FocusCanvas?.Invoke();
        }, () => Model.SingleSelection is { Kind: ElementKind.Text });

        // Insert
        Do(EditorCommands.InsertHeading, () => Model.AddText(TextPreset.All[0]));
        Do(EditorCommands.InsertSubheading, () => Model.AddText(TextPreset.All[1]));
        Do(EditorCommands.InsertBody, () => Model.AddText(TextPreset.All[2]));
        On(EditorCommands.InsertShape, p => { if (p is ShapeKind kind) Model.AddShape(kind); }, p => p is ShapeKind);
        On(EditorCommands.PlaceLogo, p => { if (p is LogoFile logo) Model.PlaceLogo(logo); }, p => p is LogoFile);

        // Arrange
        Do(EditorCommands.BringToFront, () => Model.Arrange(ArrangeOrder.Front), () => HasSelection);
        Do(EditorCommands.BringForward, () => Model.Arrange(ArrangeOrder.Forward), () => HasSelection);
        Do(EditorCommands.SendBackward, () => Model.Arrange(ArrangeOrder.Backward), () => HasSelection);
        Do(EditorCommands.SendToBack, () => Model.Arrange(ArrangeOrder.Back), () => HasSelection);
        On(EditorCommands.Align, p => { if (p is AlignEdge edge) Model.Align(edge); }, p => p is AlignEdge && HasUnlockedSelection);
        Do(EditorCommands.DistributeHorizontally, () => Model.Distribute(horizontally: true), () => Model.Selection.Count >= 3);
        Do(EditorCommands.DistributeVertically, () => Model.Distribute(horizontally: false), () => Model.Selection.Count >= 3);
        Do(EditorCommands.FlipHorizontal, () => Model.Flip(horizontal: true), () => HasUnlockedSelection);
        Do(EditorCommands.FlipVertical, () => Model.Flip(horizontal: false), () => HasUnlockedSelection);
        Do(EditorCommands.RotateLeft, () => Model.RotateSelection(-90), () => HasUnlockedSelection);
        Do(EditorCommands.RotateRight, () => Model.RotateSelection(90), () => HasUnlockedSelection);
        Do(EditorCommands.ToggleLock, Model.ToggleLock, () => HasSelection);
        On(EditorCommands.Nudge, p =>
        {
            if (p is not Nudge nudge) return;
            double step = nudge.Large || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
            Model.Nudge(nudge.Dx * step, nudge.Dy * step);
        }, p => p is Nudge && HasUnlockedSelection);

        // Text (the text being edited, or every selected text that isn't locked)
        bool HasText() => Model.HasTextTargets;
        Do(EditorCommands.TextBold, Model.ToggleTextBold, HasText);
        Do(EditorCommands.TextItalic, Model.ToggleTextItalic, HasText);
        Do(EditorCommands.TextUnderline, Model.ToggleTextUnderline, HasText);
        Do(EditorCommands.TextStrikethrough, Model.ToggleTextStrikethrough, HasText);
        Do(EditorCommands.TextAllCaps, Model.ToggleTextUppercase, HasText);
        Do(EditorCommands.AlignTextLeft, () => Model.SetTextAlignment(Core.TextAlignment.Left), HasText);
        Do(EditorCommands.AlignTextCenter, () => Model.SetTextAlignment(Core.TextAlignment.Center), HasText);
        Do(EditorCommands.AlignTextRight, () => Model.SetTextAlignment(Core.TextAlignment.Right), HasText);
        Do(EditorCommands.JustifyText, () => Model.SetTextAlignment(Core.TextAlignment.Justified), HasText);
        Do(EditorCommands.TextBigger, () => Model.StepFontSize(up: true), HasText);
        Do(EditorCommands.TextSmaller, () => Model.StepFontSize(up: false), HasText);
        Do(EditorCommands.TextWiderSpacing, () => Model.StepLetterSpacing(up: true), HasText);
        Do(EditorCommands.TextTighterSpacing, () => Model.StepLetterSpacing(up: false), HasText);
        Do(EditorCommands.TextMoreLineSpacing, () => Model.StepLineHeight(up: true), HasText);
        Do(EditorCommands.TextLessLineSpacing, () => Model.StepLineHeight(up: false), HasText);
        Do(EditorCommands.TextCurve, Model.ToggleCurve, HasText);
        Do(EditorCommands.TextRemoveEffect, () => Model.SetTextEffect(null), () => Model.TextFormat.HasEffect);

        // Image
        Do(EditorCommands.Crop, () =>
        {
            if (Model.CroppingImageId is not null)
            {
                Model.EndCropping();
            }
            else if (Model.AdjustingFrameId is not null)
            {
                // On a frame, this moves and zooms the photo inside it.
                Model.EndAdjustingFrame();
            }
            else if (Model.SelectedFrame is { } frame)
            {
                if (frame.Frame.Photo is null)
                {
                    Model.ChoosePhoto(frame.Element.Id);
                    return;
                }
                Model.BeginAdjustingFrame(frame.Element.Id);
            }
            else if (Model.SingleSelection is { } element && EditorModel.CanCrop(element))
            {
                Model.BeginCropping(element.Id);
            }
            else
            {
                Model.ShowToast("Select a photo or image first");
                return;
            }
            // Enter, Escape and the arrow keys act on the crop from the canvas.
            Model.CanvasCommands.FocusCanvas?.Invoke();
        }, () => Model.CroppingImageId is not null || EditorModel.CanCrop(Model.SingleSelection) ||
                 Model.AdjustingFrameId is not null || EditorModel.CanAdjustFrame(Model.SingleSelection));
        Do(EditorCommands.RemoveBackground, () =>
        {
            if (SingleImage is { } image) _ = Model.RemoveBackgroundQuicklyAsync(image.Id);
        }, () => SingleImage is { } image && !Model.BusyElementIds.Contains(image.Id));
        Do(EditorCommands.CutoutStudio, () => Model.CutoutElementId = SingleImage?.Id, () => SingleImage is not null);
        Do(EditorCommands.RestoreOriginalBackground, () =>
        {
            if (SingleImage is { } image) Model.RestoreOriginalImage(image.Id);
        }, () => SingleImage?.Content is ImageContent { MaskAssetId: not null });
        Do(EditorCommands.ReplaceImage, ReplaceImage, () => SingleImage is not null);

        // Frame
        Do(EditorCommands.PutPhotoInFrame, Model.PutSelectedImageInFrame, () => Model.ImageAndFrameSelected is not null);
        Do(EditorCommands.ChoosePhotoForFrame, () =>
        {
            if (UnlockedFrame is { } frame) Model.ChoosePhoto(frame.Id);
        }, () => UnlockedFrame is not null);
        Do(EditorCommands.DetachPhoto, () =>
        {
            if (UnlockedFrame is { } frame) Model.DetachPhoto(frame.Id);
        }, () => UnlockedFrame?.Content is FrameContent { Photo: not null });
        Do(EditorCommands.TurnIntoFrame, Model.TurnSelectionIntoFrame, () => Model.CanTurnIntoFrame);
        Do(EditorCommands.AddCutLine, () => Model.AddCutLine(), () => UnlockedFrame is not null);

        // View
        Do(EditorCommands.ZoomIn, () => Model.CanvasCommands.ZoomIn?.Invoke());
        Do(EditorCommands.ZoomOut, () => Model.CanvasCommands.ZoomOut?.Invoke());
        Do(EditorCommands.ActualSize, () => Model.CanvasCommands.ZoomTo?.Invoke(1));
        Do(EditorCommands.ZoomToFit, () => Model.CanvasCommands.ZoomToFit?.Invoke());
        On(EditorCommands.ZoomTo, p =>
        {
            if (ZoomLevel(p) is { } level) Model.CanvasCommands.ZoomTo?.Invoke(level);
        }, p => ZoomLevel(p) is not null);
        Do(EditorCommands.ToggleSnapping, () =>
        {
            Model.SnappingEnabled = !Model.SnappingEnabled;
            Model.ShowToast(Model.SnappingEnabled ? "Snapping on" : "Snapping off");
        });
        On(EditorCommands.ShowSidebarTab, p =>
        {
            if (p is not SidebarTab tab) return;
            Model.SidebarTab = tab;
            viewModel.IsSidebarVisible = true;
        }, p => p is SidebarTab);
        Do(EditorCommands.ToggleSidebar, () => viewModel.IsSidebarVisible = !viewModel.IsSidebarVisible);
        Do(EditorCommands.ToggleInspector, () => viewModel.IsInspectorVisible = !viewModel.IsInspectorVisible);
        Do(EditorCommands.ToggleFullScreen, window.ToggleFullScreen);

        // Window and Help
        Do(EditorCommands.Minimize, () => window.WindowState = WindowState.Minimized);
        Do(EditorCommands.Maximize, () => window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
        On(EditorCommands.ActivateWindow, p => (p as Window)?.Activate(), p => p is Window);
        Do(EditorCommands.ShowLogoFolder, () => controller.RevealLogoFolder(window));
        Do(EditorCommands.ChooseLogoFolder, () => controller.ChooseLogoFolder(window));
        Do(EditorCommands.ReloadLogos, () => _ = viewModel.Library.Reload());
        Do(EditorCommands.ShowTips, ShowTips);
        Do(EditorCommands.About, ShowAbout);
        return bindings;
    }

    static double? ZoomLevel(object? parameter) => parameter switch
    {
        double d => d,
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
        _ => null,
    };

    // MARK: - Saving

    /// Saves (asking where for a new design). Returns false if cancelled or it failed.
    public bool Save() => Document.IsUntitled ? SaveAs() : Write(() => Document.Save());

    public bool SaveAs()
    {
        Model.EndTextEditing(commit: true);
        if (FileDialogs.SaveDesign(window, Document) is not { } path) return false;
        return Write(() => Document.SaveAs(path));
    }

    bool Write(Action save)
    {
        try
        {
            save();
            if (Document.FilePath is { } path) controller.NoteRecent(path);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(window, error.Message, $"“{Document.DisplayName}” couldn't be saved", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    void RevertToSaved()
    {
        int choice = PromptDialog.Ask(window, "Revert to Saved", $"Revert “{Document.DisplayName}” to the last saved version?",
                                      "Changes made since then will be lost.", ["Revert", "Cancel"]);
        if (choice != 0) return;
        try
        {
            Document.Revert();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or DesignFormatException)
        {
            MessageBox.Show(window, error.Message, "The saved version couldn't be opened", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // MARK: - Files

    void Import()
    {
        var paths = FileDialogs.ChooseImages(window);
        if (paths.Count > 0) Model.ImportFiles(paths);
    }

    /// Asks for a photo for a frame (the canvas, inspector and Frame menu all come here) and puts
    /// it in.
    public void ChoosePhotoForFrame(Guid frameId)
    {
        if (FileDialogs.ChooseImages(window, "Choose a Photo for the Frame", multiple: false) is not [var path]) return;
        if (!Model.PutPhoto(path, frameId)) Model.ShowToast("That file isn't a photo Wheelhouse can put in a frame");
    }

    void ReplaceImage()
    {
        if (SingleImage is not { } image) return;
        if (FileDialogs.ChooseImages(window, "Replace Image", multiple: false) is [var path]) Model.ReplaceImage(image.Id, path);
    }

    /// Saves the selection as an SVG straight into the logo folder.
    void SaveSelectionToLogoLibrary()
    {
        if (FileDialogs.SaveLogo(window, Preferences.LogoFolder, Model.SuggestedLogoFileName) is not { } path) return;
        if (Model.SaveSelectionToLogoLibrary(path)) _ = viewModel.Library.Reload();
    }

    // MARK: - Clipboard

    bool CopySelection()
    {
        if (ElementClipboard.Copy(Model.SelectedElements, Model.Design, Preferences) is not { } contents) return false;
        if (WindowsClipboard.Copy(contents)) return true;
        Model.ShowToast("The clipboard is in use by another app — try again");
        return false;
    }

    void Paste()
    {
        if (WindowsClipboard.Current() is not { } board || !ElementClipboard.Paste(Model, board)) SystemSounds.Beep.Play();
    }

    void CopyAsPng()
    {
        if (ElementClipboard.RenderPng(Model.SelectedElements, Model.Design) is not { } png)
        {
            Model.ShowToast("The selection couldn't be drawn as a PNG");
            return;
        }
        if (WindowsClipboard.CopyPng(png)) Model.ShowToast("Copied as PNG");
    }

    // MARK: - Help

    void ShowTips() => MessageBox.Show(window,
        "• Click a logo, shape or text style in the sidebar to add it, or drag it onto the canvas.\n" +
        "• Double-click text to edit it in place. Esc or Ctrl+Enter finishes.\n" +
        "• Arrow keys nudge (Shift = 10 px). Tab steps through elements.\n" +
        "• Shift-drag keeps proportions or constrains movement. Ctrl-drag or Alt-drag duplicates. Press Ctrl while dragging to turn snapping off.\n" +
        "• While you drag, distances to nearby elements appear. Gaps that match another gap snap into place, so things stay evenly spaced.\n" +
        "• Ctrl+mouse wheel or pinching zooms; the middle button or Space-drag moves the view.\n" +
        "• Double-click a photo (or press Enter or Ctrl+Shift+X) to crop it: drag the corners or edges, drag the photo to move it, and press Enter when done.\n" +
        "• Frames (Ctrl+3) hold a photo: drag a photo onto a frame, or select both and press Ctrl+Alt+P. Double-click a framed photo (or press Enter) " +
        "to move it, zoom with + and − or its corners, and press Enter when done. Turn into Frame makes a frame from a logo, shape or word.\n" +
        "• Text effects (Shadow, Outline, Neon and more), Curve and gradient colours are in the inspector when text is selected.\n" +
        "• Text shortcuts (Text menu): Ctrl+B bold, Ctrl+I italic, Ctrl+U underline, Alt+Shift+5 strikethrough, Ctrl+Shift+K all caps, " +
        "Alt+Shift+L/C/R/J alignment, Ctrl+Shift+> and < size, Ctrl+Alt+. and , letter spacing, Ctrl+Alt+Up and Down line spacing.\n" +
        "• Remove Background works entirely on this PC. Refine a cut-out in Cut-out Studio (Ctrl+Alt+B).\n" +
        "• Files saved into your logo folder appear in the Brand panel automatically.\n" +
        "• Every action is in the menus: press Alt to reach them from the keyboard.",
        "Wheelhouse tips", MessageBoxButton.OK, MessageBoxImage.Information);

    void ShowAbout()
    {
        var version = typeof(EditorCommandHandler).Assembly.GetName().Version?.ToString(3) ?? "1.0";
        MessageBox.Show(window,
            $"Wheelhouse {version}\n\nA design studio for Wheelie Mods graphics: social posts, product labels, stickers, flyers and engraving plates.\n\nEverything runs on this PC. No image, font or logo is ever uploaded.",
            "About Wheelhouse", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}

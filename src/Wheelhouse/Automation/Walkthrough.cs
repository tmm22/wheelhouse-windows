using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SkiaSharp;
using Wheelhouse.Controls;
using Wheelhouse.Core;
using Wheelhouse.Editor;
using Wheelhouse.Editor.Panels;
using Wheelhouse.Shell;
using Wheelhouse.Views.Canvas;
using Wheelhouse.Views.Cutout;
using Wheelhouse.Views.Export;
using Wheelhouse.Views.Inspector;
using Wheelhouse.Views.Settings;
using Wheelhouse.Views.Sidebar;

namespace Wheelhouse.Automation;

/// Scripted walkthrough used to check the UI without clicking around (the Mac's DebugAutomation):
///
///     Wheelhouse.exe --snapshot-dir C:\shots [--theme dark]
///
/// Builds a demo design (logo and photo from the logo folder, a text style, a star), captures each
/// window state to PNG, drives the canvas with simulated pointer and keyboard input and checks the
/// results (including text effects, curved text and frames), checks the Brand panel catches up with logos added while it was hidden and that open
/// designs are remembered for the next launch, opens the colour picker, exports the design, then
/// closes everything without asking to save and exits with code 0, or 1 when a check failed.
/// <c>log.txt</c> in the folder lists every check.
///
/// Every step is guarded: an exception or a step that takes too long is logged as a failure and the
/// walkthrough carries on; unexpected dialogs are reported and closed; and a watchdog ends the
/// process if the whole thing hasn't finished after <see cref="Deadline"/>.
sealed class Walkthrough
{
    /// Comfortably inside CI's 10-minute wait (scripts/ci/launch-and-capture.ps1).
    static readonly TimeSpan Deadline = TimeSpan.FromMinutes(8);
    /// Demo files looked up in the logo folder (CI copies tests/Fixtures/demo-logos there).
    const string StackedLogoFile = "stacked-logo-coloured.svg";
    const string PhotoFile = "wheelchair-only-logo-coloured.png";
    const string TypedText = "Built for you";

    /// Static so they stay alive (and keep firing) whatever happens to the walkthrough itself.
    static Timer? s_watchdog;
    static Timer? s_exitBackstop;

    readonly string _out;
    readonly DocumentController _documents;
    readonly Dispatcher _dispatcher;
    readonly WalkthroughLog _log;
    DialogGuard? _guard;
    EditorWindow? _window;
    bool? _snappingBefore;
    volatile int _elementCount;

    Walkthrough(string directory, DocumentController documents)
    {
        _out = directory;
        _documents = documents;
        _dispatcher = Dispatcher.CurrentDispatcher;
        Directory.CreateDirectory(directory);
        _log = new WalkthroughLog(Path.Combine(directory, "log.txt"));
    }

    /// Starts the walkthrough once the first design window is up. Call on the UI thread after the
    /// launch has opened its windows.
    public static void Start(string directory, DocumentController documents)
    {
        Walkthrough walkthrough;
        try
        {
            walkthrough = new Walkthrough(directory, documents);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ErrorLog.Write("The walkthrough couldn't create its folder", e);
            Application.Current.Shutdown(1);
            return;
        }
        walkthrough._dispatcher.InvokeAsync(walkthrough.RunAsync, DispatcherPriority.Background);
    }

    EditorModel Model => _window!.ViewModel.Model;
    UndoManager Undo => Model.UndoManager;
    CanvasView? EditorCanvas => _window?.CanvasContent.Content as CanvasView;

    // MARK: - The sequence

    async Task RunAsync()
    {
        s_watchdog = new Timer(_ => GiveUp(), null, Deadline, Timeout.InfiniteTimeSpan);
        _guard = new DialogGuard(_dispatcher, text => _log.Fail("unexpected dialog", text));
        try
        {
            _log.Step($"Wheelhouse {typeof(App).Assembly.GetName().Version} walkthrough, theme {App.Options.Theme?.ToString() ?? "system"}, " +
                      $"work area {SystemParameters.WorkArea.Width}×{SystemParameters.WorkArea.Height}, output {_out}");
            await Step("design window", WaitForWindowAsync, timeoutSeconds: 90);
            if (_window is null) return;

            await Step("01 empty", EmptyWindowAsync);
            await Step("02 demo content", DemoContentAsync);
            await Step("03-04 text", TextScreenshotsAsync);
            await Step("05 quick background removal", QuickBackgroundRemovalAsync, timeoutSeconds: 180);
            await Step("06 Cut-out Studio", CutoutStudioAsync, timeoutSeconds: 180);
            await Step("07 layers", LayersAsync);
            await Step("08 text panel", TextPanelAsync);
            await Step("Brand panel catches up", BrandPanelRefreshAsync);
            await Step("09 export", ExportWindowAsync);

            await Step("canvas setup", PrepareCanvasAsync);
            if (EditorCanvas is not null)
            {
                await Step("click", ClickSelectsAsync);
                await Step("drag", DragMovesAsync);
                await Step("resize", HandleResizesAsync);
                await Step("rotate", RotateKnobAsync);
                await Step("marquee", MarqueeSelectsAsync);
                await Step("ctrl-drag", ControlDragDuplicatesAsync);
                await Step("nudge", KeyboardNudgeAsync);
                await Step("text editing", TextEditingAsync);
                await Step("copy and paste", CopyPasteAsync);
                await Step("13 spacing guides", SpacingGuidesAsync);
                await Step("14 crop", CropOnCanvasAsync);
                await Step("15 text effects", TextEffectsAsync);
                await Step("16 frames", FramesAsync);
            }
            await Step("Cut-out Studio session", CutoutSessionAsync, timeoutSeconds: 300);
            await Step("save and reload", SaveAndReloadAsync);
            await Step("SVG export", SvgExportAsync);
            await Step("export files", ExportFilesAsync);
            await Step("reopen at launch", ReopenAtLaunchAsync);
            await Step("10 settings", SettingsWindowAsync);
            await Step("11 dark theme", DarkThemeAsync);
            await Step("12 colour picker", ColorPickerAsync);
        }
        catch (Exception e)
        {
            _log.Fail("walkthrough", e);
        }
        finally
        {
            Finish();
        }
    }

    async Task WaitForWindowAsync()
    {
        for (int i = 0; i < 600 && _documents.Windows.FirstOrDefault() is not { IsLoaded: true }; i++) await Task.Delay(100);
        _window = _documents.Windows.FirstOrDefault();
        _log.Check("design window opens", _window is { IsLoaded: true }, () => _window is null ? "no window" : "window never loaded");
        if (_window is null) return;
        await Pause(1.5);
    }

    async Task EmptyWindowAsync()
    {
        var window = _window!;
        var area = SystemParameters.WorkArea;
        double width = Math.Min(1440, area.Width), height = Math.Min(900, area.Height);
        window.WindowState = WindowState.Normal;
        window.Width = width;
        window.Height = height;
        window.Left = Math.Clamp(area.Left + 60, area.Left, Math.Max(area.Left, area.Right - width));
        window.Top = Math.Clamp(area.Top + 60, area.Top, Math.Max(area.Top, area.Bottom - height));
        window.Activate();
        await Pause(0.8);
        await Snapshot(window, "01-empty.png");
    }

    async Task DemoContentAsync()
    {
        var model = Model;
        var library = _documents.Library;
        for (int i = 0; i < 50 && (library.Items.Count == 0 || library.IsLoading); i++) await Task.Delay(200);
        var stacked = library.Items.FirstOrDefault(item =>
            string.Equals(Path.GetFileName(item.File.Path), StackedLogoFile, StringComparison.OrdinalIgnoreCase));
        _log.Check("logo library lists the demo logo", stacked is not null,
                   () => $"{StackedLogoFile} not among {library.Items.Count} files in {library.Folder}");
        if (stacked is not null) model.PlaceLogo(stacked.File, new PointD(540, 300));
        var presets = TextPreset.BrandCombos;
        model.AddText(presets[Math.Min(1, presets.Count - 1)], new PointD(540, 620), edit: false);
        model.AddShape(ShapeKind.Star, new PointD(880, 880));
        var photo = Path.Combine(library.Folder, PhotoFile);
        _log.Check("logo folder has the demo photo", File.Exists(photo), () => $"{photo} is missing");
        if (File.Exists(photo)) model.ImportFiles([photo], new PointD(260, 860));
        await Pause(0.8);
        if (model.Design.Elements.FirstOrDefault() is { } logo)
        {
            model.Selection = new HashSet<Guid> { logo.Id };
            model.Update(logo.Id, "Rotate", e => e.Rotation = -4);
        }
        _log.Step($"demo design: {string.Join(", ", model.Design.Elements.Select(e => $"{e.Kind} “{e.Name}”"))}");
        await Pause(0.8);
        await Snapshot(_window, "02-logo-selected.png");
    }

    async Task TextScreenshotsAsync()
    {
        var model = Model;
        if (TextElement() is not { } text)
        {
            _log.Fail("text screenshots", "the demo design has no text");
            return;
        }
        model.Selection = new HashSet<Guid> { text.Id };
        await Pause(0.8);
        await Snapshot(_window, "03-text-inspector.png");
        model.BeginTextEditing(text.Id);
        await Pause(0.8);
        await Snapshot(_window, "04-text-editing.png");
        model.EndTextEditing(commit: true);
        await Pause(0.3);
    }

    async Task QuickBackgroundRemovalAsync()
    {
        var model = Model;
        if (ImageElement() is not { } image)
        {
            _log.Fail("quick background removal", "the demo design has no photo");
            return;
        }
        model.Selection = new HashSet<Guid> { image.Id };
        var removal = model.RemoveBackgroundQuicklyAsync(image.Id);
        await Pause(0.4); // shows the busy state while it works
        bool finished = await Within(removal, TimeSpan.FromSeconds(150));
        _log.Check("quick background removal finishes", finished, () => "still working after 150 s");
        _log.Check("quick background removal sets a mask", MaskOf(image.Id) is not null,
                   () => $"no mask (toast: {model.Toast ?? "none"})");
        await Pause(0.6);
        await Snapshot(_window, "05-image-cutout.png");
    }

    async Task CutoutStudioAsync()
    {
        var model = Model;
        if (ImageElement() is not { } image)
        {
            _log.Fail("Cut-out Studio", "the demo design has no photo");
            return;
        }
        model.CutoutElementId = image.Id;
        var studio = await WaitForWindow<CutoutStudioWindow>(TimeSpan.FromSeconds(15));
        _log.Check("Cut-out Studio opens", studio is not null, () => "no Cut-out Studio window after 15 s");
        try
        {
            if (studio is null) return;
            bool idle = await Within(studio.Session.WhenIdleAsync(), TimeSpan.FromSeconds(120));
            if (!idle) _log.Step("Cut-out Studio still working after 120 s; taking the screenshot anyway");
            await Pause(1.2);
            await Snapshot(studio, "06-cutout-studio.png");
        }
        finally
        {
            model.CutoutElementId = null;
            await CloseWindow<CutoutStudioWindow>("Cut-out Studio");
        }
    }

    async Task LayersAsync()
    {
        var model = Model;
        model.SidebarTab = SidebarTab.Layers;
        model.Selection = model.Design.Elements.Select(e => e.Id).ToHashSet();
        await Pause(0.8);
        await Snapshot(_window, "07-layers-multi.png");
    }

    async Task TextPanelAsync()
    {
        var model = Model;
        model.SidebarTab = SidebarTab.Text;
        model.DeselectAll();
        await Pause(0.8);
        await Snapshot(_window, "08-text-panel-canvas-inspector.png");
    }

    async Task ExportWindowAsync()
    {
        var model = Model;
        model.IsExportSheetPresented = true;
        var export = await WaitForWindow<ExportWindow>(TimeSpan.FromSeconds(15));
        _log.Check("Export window opens", export is not null, () => "no Export window after 15 s");
        try
        {
            if (export is null) return;
            await Pause(1.2);
            await Snapshot(export, "09-export.png");
        }
        finally
        {
            model.IsExportSheetPresented = false;
            await CloseWindow<ExportWindow>("Export");
        }
    }

    /// A logo saved into the folder while another sidebar tab is showing appears as soon as the
    /// Brand tab is shown again.
    async Task BrandPanelRefreshAsync()
    {
        var model = Model;
        var library = _documents.Library;
        if (_window!.SidebarHost.Content is not SidebarView sidebar)
        {
            _log.Fail("Brand panel catches up", "the window has no sidebar");
            return;
        }
        var source = Path.Combine(library.Folder, StackedLogoFile);
        if (!File.Exists(source))
        {
            _log.Fail("Brand panel catches up", $"{source} is missing");
            return;
        }
        model.SidebarTab = SidebarTab.Text; // the Brand panel is off screen and stops following the library
        await Pause(0.5);
        var added = Path.Combine(library.Folder, "Walkthrough Added Logo.svg");
        File.Copy(source, added, overwrite: true);
        try
        {
            if (!await WaitUntil(() => library.Find(added) is not null, TimeSpan.FromSeconds(10)))
            {
                _log.Step("the folder watcher didn't report the new logo within 10 s; reloading the library");
                await library.Reload();
            }
            model.SidebarTab = SidebarTab.Brand;
            await Pause(0.8);
            var shown = sidebar.BrandPanel.ShownTiles;
            _log.Check("Brand panel shows a logo added while another tab was showing",
                       shown.Any(t => string.Equals(t.FilePath, added, StringComparison.OrdinalIgnoreCase)),
                       () => $"{shown.Count} tiles: {string.Join(", ", shown.Select(t => t.Name))}");
        }
        finally
        {
            File.Delete(added);
            if (!await WaitUntil(() => library.Find(added) is null, TimeSpan.FromSeconds(10))) await library.Reload();
        }
    }

    /// Saved designs that are open are remembered, so a plain launch reopens them; closing a
    /// window forgets its design.
    async Task ReopenAtLaunchAsync()
    {
        var preferences = _documents.Preferences;
        var path = Path.Combine(Path.GetTempPath(), $"Wheelhouse walkthrough reopen {Guid.NewGuid():N}{DesignDocument.FileExtension}");
        var comparer = StringComparer.OrdinalIgnoreCase;
        AtomicFile.Write(path, Model.Design.Encode());
        EditorWindow? opened = null;
        try
        {
            _documents.Open(path);
            await Pause(0.8);
            opened = _documents.Windows.FirstOrDefault(w => comparer.Equals(w.ViewModel.Document.FilePath, Path.GetFullPath(path)));
            _log.Check("saved design opens in its own window", opened is not null, () => $"{_documents.Windows.Count} windows");
            _log.Check("open designs are remembered for the next launch", preferences.OpenDocuments.Contains(Path.GetFullPath(path), comparer),
                       () => string.Join(", ", preferences.OpenDocuments));
            var reopened = SessionRestore.DocumentsToReopen(preferences, LaunchOptions.Empty, []);
            _log.Check("a plain launch reopens it", !preferences.ReopenDocumentsAtLaunch || reopened.Contains(Path.GetFullPath(path), comparer),
                       () => $"would reopen: {string.Join(", ", reopened)}");
            _log.Check("a launch with files or --new doesn't",
                       SessionRestore.DocumentsToReopen(preferences, new LaunchOptions { NewDesign = true }, []).Count == 0,
                       () => "--new would reopen designs");
            opened?.CloseDiscardingChanges();
            opened = null;
            await Pause(0.5);
            _log.Check("closing a design's window forgets it", !preferences.OpenDocuments.Contains(Path.GetFullPath(path), comparer),
                       () => string.Join(", ", preferences.OpenDocuments));
        }
        finally
        {
            opened?.CloseDiscardingChanges();
            preferences.RemoveRecentDocument(Path.GetFullPath(path));
            _window?.Activate();
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Only a temporary file.
            }
        }
    }

    /// The colour picker from the Brand panel's "Add a colour" well, with Pick colour from screen.
    async Task ColorPickerAsync()
    {
        Model.SidebarTab = SidebarTab.Brand;
        Model.DeselectAll();
        await Pause(0.5);
        var well = _window!.SidebarHost.Content is SidebarView sidebar ? Descendant<ColorWell>(sidebar.BrandPanel) : null;
        _log.Check("Brand panel has a colour well", well is not null, () => "no ColorWell in the Brand panel");
        if (well is null) return;
        well.BringIntoView();
        await Pause(0.4);
        well.OpenPicker();
        try
        {
            await WaitUntil(() => well.OpenPanel is { IsLoaded: true }, TimeSpan.FromSeconds(5));
            var panel = well.OpenPanel;
            _log.Check("colour picker opens", panel is { IsLoaded: true }, () => "no picker after 5 s");
            if (panel is null) return;
            var sample = Descendant<Button>(panel, b => AutomationProperties.GetName(b) == "Pick colour from screen");
            _log.Check("colour picker offers Pick colour from screen", sample is not null, () => "no such button");
            await Pause(0.6);
            var (width, height) = WindowCapture.SavePopup(panel, Path.Combine(_out, "12-color-picker.png"));
            _log.Step($"screenshot 12-color-picker.png {width}×{height} ({WindowCapture.LastMethod})");
        }
        finally
        {
            well.ClosePicker();
            await Pause(0.3);
        }
    }

    /// The first element of type <typeparamref name="T"/> below <paramref name="root"/> (that matches).
    static T? Descendant<T>(DependencyObject root, Func<T, bool>? match = null) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found && (match is null || match(found))) return found;
            if (Descendant(child, match) is { } deeper) return deeper;
        }
        return null;
    }

    /// Waits until <paramref name="condition"/> holds, checking every 100 ms. False on timeout.
    static async Task<bool> WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) return false;
            await Task.Delay(100);
        }
        return true;
    }

    // MARK: - Canvas interaction checks

    async Task PrepareCanvasAsync()
    {
        var canvas = EditorCanvas;
        _log.Check("canvas found", canvas is not null, () => $"the window's canvas area holds {_window?.CanvasContent.Content?.GetType().Name ?? "nothing"}");
        if (canvas is null) return;
        var model = Model;
        _snappingBefore = model.SnappingEnabled;
        model.SnappingEnabled = false;
        _window!.Activate();
        canvas.Controller.ZoomToFit();
        canvas.FocusCanvas();
        await Pause(0.5);
        var viewport = canvas.Controller.Viewport;
        _log.Step($"canvas {viewport.ViewSize.Width:0}×{viewport.ViewSize.Height:0} at {viewport.Zoom * 100:0.#}%");
    }

    /// Puts the canvas back to a known state before each check.
    void ResetCanvas()
    {
        var model = Model;
        EditorCanvas?.Controller.CancelDrag();
        model.EndTextEditing(commit: true);
        model.EndCropping();
        model.CutoutElementId = null;
        model.IsExportSheetPresented = false;
    }

    async Task ClickSelectsAsync()
    {
        ResetCanvas();
        if (Star() is not { } star)
        {
            _log.Fail("star exists", "the demo design has no shape");
            return;
        }
        var model = Model;
        model.DeselectAll();
        Click(star.Center);
        _log.Check("click selects", model.Selection.Count == 1 && model.Selection.Contains(star.Id), () => Describe(model.Selection));
        await Pause(0.3);
    }

    async Task DragMovesAsync()
    {
        ResetCanvas();
        if (Star() is not { } star) return;
        var model = Model;
        model.Selection = new HashSet<Guid> { star.Id };
        Drag(star.Center, new PointD(star.Center.X - 120, star.Center.Y - 60));
        var moved = E(star.Id);
        _log.Check("drag moves", moved is not null && Math.Abs(moved.Frame.MinX - (star.Frame.MinX - 120)) < 0.5 &&
                                 Math.Abs(moved.Frame.MinY - (star.Frame.MinY - 60)) < 0.5,
                   () => $"{moved?.Frame} vs {star.Frame}");
        _log.Check("undo name", Undo.UndoActionName == "Move", () => $"“{Undo.UndoActionName}”");
        model.Undo();
        _log.Check("undo restores move", E(star.Id)?.Frame == star.Frame, () => $"{E(star.Id)?.Frame}");
        model.Redo();
        _log.Check("redo reapplies", moved is not null && E(star.Id)?.Frame == moved.Frame, () => $"{E(star.Id)?.Frame}");
        model.Undo();
        await Pause(0.3);
    }

    /// Dragging a box close to an equal gap snaps to it and shows the distances (as on the Mac).
    async Task SpacingGuidesAsync()
    {
        ResetCanvas();
        var model = Model;
        var controller = EditorCanvas!.Controller;
        model.SnappingEnabled = true;
        var boxes = new[] { 140.0, 400, 760 }
            .Select(x => new Element(new RectD(x, 440, 160, 160), new ShapeContent(ShapeKind.Rectangle) { CornerRadius = 12 }))
            .ToList();
        model.Perform("Spacing test", design =>
        {
            design.Elements.Clear();
            design.Elements.AddRange(boxes.Select(b => b.Copy()));
        });
        model.Selection = new HashSet<Guid> { boxes[2].Id };
        var grab = controller.DesignToView(boxes[2].Center);
        var release = controller.DesignToView(new PointD(boxes[2].Center.X - 97, boxes[2].Center.Y));
        controller.PointerDown(grab, CanvasModifiers.None, 1, PointerKind.Mouse);
        for (int i = 1; i <= 12; i++)
        {
            double t = i / 12.0;
            controller.PointerMove(new PointD(grab.X + (release.X - grab.X) * t, grab.Y), CanvasModifiers.None, PointerKind.Mouse);
        }
        var spaced = E(boxes[2].Id)?.Frame;
        _log.Check("drag snaps to an equal gap", spaced is { } f && Math.Abs(f.MinX - 660) < 0.01, () => $"{spaced}");
        var spacing = controller.Spacing;
        _log.Check("spacing shows matching gaps",
                   spacing.Any(m => m.Kind == SpacingKind.MatchingGap && Math.Abs(m.Distance - 100) < 0.01) &&
                   spacing.Any(m => m.Kind == SpacingKind.Neighbour && Math.Abs(m.Distance - 100) < 0.01),
                   () => string.Join("; ", spacing.Select(m => $"{m.Kind} {m.Distance:0.##}")));
        await Snapshot(_window, "13-spacing.png");
        controller.PointerUp(release, CanvasModifiers.None, PointerKind.Mouse);
        _log.Check("spacing clears after the drag", controller.Spacing.Count == 0, () => $"{controller.Spacing.Count} left");
        model.Undo();
        model.Undo();
        _log.Check("undo removes spacing test", E(boxes[0].Id) is null && model.Design.Elements.Count > 0,
                   () => $"{model.Design.Elements.Count} elements");
        model.SnappingEnabled = false;
        await Pause(0.3);
    }

    /// Cropping on the canvas, as on the Mac: double-click the photo, drag the crop's edge, slide the
    /// photo behind the crop, Enter finishes, and undo puts everything back.
    async Task CropOnCanvasAsync()
    {
        ResetCanvas();
        var model = Model;
        var controller = EditorCanvas!.Controller;
        if (ImageElement() is not { } photo || photo.Content is not ImageContent { } original)
        {
            _log.Fail("double-click starts cropping", "the demo design has no photo");
            return;
        }
        model.DeselectAll();
        var point = HitPoint(photo);
        Click(point);
        Click(point, clicks: 2);
        _log.Check("double-click starts cropping", model.CroppingImageId == photo.Id,
                   () => $"cropping {model.CroppingImageId?.ToString() ?? "nothing"}, Cut-out Studio {model.CutoutElementId?.ToString() ?? "closed"}");

        PointD[] Corners(Element e)
        {
            var full = CropGeometry.Layout(e)!.Value.Image;
            return [CropGeometry.ToDesign(new PointD(full.MinX, full.MinY), e), CropGeometry.ToDesign(new PointD(full.MaxX, full.MaxY), e)];
        }
        double w = photo.Frame.Width, h = photo.Frame.Height;
        var edge = CropGeometry.ToDesign(new PointD(w, h / 2), photo);
        Drag(edge, CropGeometry.ToDesign(new PointD(w * 0.75, h / 2), photo));
        var cropped = E(photo.Id);
        var after = (cropped?.Content as ImageContent)?.Crop ?? RectD.Null;
        _log.Check("dragging the crop's edge crops",
                   cropped is not null && Math.Abs(cropped.Frame.Width - w * 0.75) < 0.5 && Math.Abs(after.Width - original.Crop.Width * 0.75) < 0.01 &&
                   Corners(cropped).Zip(Corners(photo)).All(c => c.First.DistanceTo(c.Second) < 0.5),
                   () => $"{cropped?.Frame} crop {after}");
        _log.Check("crop undo name", Undo.UndoActionName == "Crop", () => $"“{Undo.UndoActionName}”");
        if (cropped is null) return;

        // Slide the photo to the left behind the crop (held for the screenshot, with the thirds grid).
        var grab = controller.DesignToView(cropped.Center);
        var to = controller.DesignToView(CropGeometry.ToDesign(new PointD(cropped.Frame.Width / 2 - w / 8, h / 2), cropped));
        controller.PointerDown(grab, CanvasModifiers.None, 1, PointerKind.Mouse);
        for (int i = 1; i <= 12; i++)
        {
            double t = i / 12.0;
            controller.PointerMove(new PointD(grab.X + (to.X - grab.X) * t, grab.Y + (to.Y - grab.Y) * t), CanvasModifiers.None, PointerKind.Mouse);
        }
        await Snapshot(_window, "14-crop.png");
        controller.PointerUp(to, CanvasModifiers.None, PointerKind.Mouse);
        var slid = E(photo.Id);
        var slidCrop = (slid?.Content as ImageContent)?.Crop ?? RectD.Null;
        _log.Check("dragging the photo slides it behind the crop", slid?.Frame == cropped.Frame && slidCrop.MinX > after.MinX + 0.05,
                   () => $"{slid?.Frame} crop {slidCrop} vs {after}");

        EditorCanvas.FocusCanvas();
        bool handled = controller.KeyDown(CanvasKey.Enter, CanvasModifiers.None);
        _log.Check("Enter finishes cropping", handled && model.CroppingImageId is null && model.Selection.SetEquals([photo.Id]),
                   () => $"handled {handled}, cropping {model.CroppingImageId?.ToString() ?? "nothing"}, {Describe(model.Selection)}");
        model.Undo();
        model.Undo();
        _log.Check("undo restores the crop", (E(photo.Id)?.Content as ImageContent)?.Crop == original.Crop && E(photo.Id)?.Frame == photo.Frame,
                   () => $"{E(photo.Id)?.Frame} crop {(E(photo.Id)?.Content as ImageContent)?.Crop}");
        await Pause(0.3);
    }

    /// Text effects and Curve from the inspector, as on the Mac: the Outline and Neon tiles are
    /// pressed the way Narrator or a switch does (its Toggle), the canvas must draw the outline,
    /// and Curve text bends the text into a box sized to the arc about the same centre, with corner
    /// handles only. The text keeps Neon and the curve, so saving, reloading and exporting check
    /// them too.
    async Task TextEffectsAsync()
    {
        ResetCanvas();
        var model = Model;
        var controller = EditorCanvas!.Controller;
        if (TextElement() is not { } text)
        {
            _log.Fail("text effects", "the demo design has no text");
            return;
        }
        model.Selection = new HashSet<Guid> { text.Id };
        model.Arrange(ArrangeOrder.Front);
        await Pause(0.6);

        var gallery = Descendant<TextEffectsGallery>(_window!, g => g.IsVisible);
        _log.Check("inspector shows the text effects", gallery is not null, () => "no visible TextEffectsGallery");
        if (gallery is null) return;
        gallery.BringIntoView();
        await Pause(0.4);
        var tiles = new List<ChoiceToggle>();
        CollectTiles(gallery, tiles);
        var names = tiles.Select(AutomationProperties.GetName).ToList();
        _log.Check("eleven effect tiles with Narrator names", tiles.Count == 11 && names[0] == "No effect" && names.Skip(1).All(n => n.EndsWith(" effect", StringComparison.Ordinal)),
                   () => string.Join(", ", names));
        _log.Check("None is highlighted at first", tiles.Count > 0 && tiles[0].IsChecked == true, () => $"None checked: {tiles.FirstOrDefault()?.IsChecked}");

        var area = text.BoundingBox.InsetBy(-0.6 * ((TextContent)text.Content).FontSize, -0.6 * ((TextContent)text.Content).FontSize);
        var before = CanvasPixels();
        _log.Check("Outline tile picks Outline", PressTile(tiles, "Outline effect") && (E(text.Id)?.Content as TextContent)?.Effect?.Style == TextEffectStyle.Outline,
                   () => $"effect {(E(text.Id)?.Content as TextContent)?.Effect?.Style.ToString() ?? "none"}");
        _log.Check("effect undo name", Undo.UndoActionName == "Outline Effect", () => $"“{Undo.UndoActionName}”");
        await Pause(0.4);
        int changed = ChangedPixels(before, CanvasPixels(), area);
        _log.Check("the canvas draws the outline", changed >= 40, () => $"{changed} pixels changed around the text");

        _log.Check("Neon tile picks Neon", PressTile(tiles, "Neon effect") && (E(text.Id)?.Content as TextContent)?.Effect?.Style == TextEffectStyle.Neon,
                   () => $"effect {(E(text.Id)?.Content as TextContent)?.Effect?.Style.ToString() ?? "none"}");
        await Pause(0.4);
        var highlighted = tiles.Where(t => t.IsChecked == true).Select(AutomationProperties.GetName).ToList();
        _log.Check("only the Neon tile is highlighted", highlighted.SequenceEqual(["Neon effect"]), () => string.Join(", ", highlighted));

        var straight = E(text.Id)!;
        var curveBox = Descendant<CheckBox>(_window!, c => c.IsVisible && Equals(c.Content, "Curve text"));
        _log.Check("inspector has Curve text", curveBox is not null, () => "no visible “Curve text” check box");
        if (curveBox is null) return;
        curveBox.BringIntoView();
        await Pause(0.3);
        Toggle(curveBox);
        await Pause(0.4);
        var curved = E(text.Id);
        var content = curved?.Content as TextContent;
        _log.Check("Curve text curves the text", content is { IsCurved: true, Curve: 50 }, () => $"curve {content?.Curve}");
        _log.Check("curve undo name", Undo.UndoActionName == "Curve Text", () => $"“{Undo.UndoActionName}”");
        if (curved is null || content is null) return;
        var arc = model.Services.TextMetrics.LayoutSize(content, curved.Frame.Width);
        _log.Check("the box fits the arc", Math.Abs(arc.Width - curved.Frame.Width) < 0.5 && Math.Abs(arc.Height - curved.Frame.Height) < 0.5 &&
                                          curved.Frame.Size != straight.Frame.Size,
                   () => $"{curved.Frame} vs arc {arc.Width:0.#}×{arc.Height:0.#}, straight {straight.Frame}");
        _log.Check("the box keeps its centre", curved.Center.DistanceTo(straight.Center) < 0.5, () => $"{curved.Center} vs {straight.Center}");
        var handles = controller.Chrome()?.Handles ?? [];
        _log.Check("curved text has corner handles only", handles.Count == 4 && handles.All(h => h.Handle.IsCorner()),
                   () => string.Join(", ", handles.Select(h => h.Handle)));

        // Zoomed in on the text (centred, about half the view wide) so the glow shows clearly.
        var viewport = controller.Viewport;
        double zoom = Math.Min(2, Math.Min(viewport.ViewSize.Width * 0.5 / curved.Frame.Width, viewport.ViewSize.Height * 0.4 / curved.Frame.Height));
        viewport.ZoomTo(Math.Max(zoom, viewport.Zoom));
        var visible = viewport.VisibleRect;
        viewport.ScrollToVisible(new RectD(curved.Center.X - visible.Width / 2 - 1, curved.Center.Y - visible.Height / 2 - 1, visible.Width + 2, visible.Height + 2));
        gallery.BringIntoView();
        await Pause(0.6);
        await Snapshot(_window, "15-text-effects.png");
        controller.ZoomToFit();

        model.Undo();
        _log.Check("undo straightens the text", E(text.Id)?.Frame == straight.Frame && (E(text.Id)?.Content as TextContent)?.IsCurved == false,
                   () => $"{E(text.Id)?.Frame} vs {straight.Frame}");
        model.Redo();
        _log.Check("redo curves it again", E(text.Id)?.Frame == curved.Frame, () => $"{E(text.Id)?.Frame} vs {curved.Frame}");
        await Pause(0.3);
    }

    /// Frames, as on the Mac (its frameChecks): a sample photo and a circle frame away from it; the
    /// photo dragged onto the frame goes in as one "Put Photo in Frame" step; double-click adjusts,
    /// dragging slides the photo, + zooms and Enter finishes; the Captioned Print tile in the Frames
    /// panel (pressed the way Narrator does) restyles the frame and keeps the photo; the inspector's
    /// Border check box adds a border, coloured orange. Then Detach, Turn into Frame and Add Cut
    /// Line are each checked and undone, and undo steps back to the design as it was.
    async Task FramesAsync()
    {
        ResetCanvas();
        var model = Model;
        var controller = EditorCanvas!.Controller;
        var before = model.Design;
        string Names(IEnumerable<Element> elements) => string.Join(", ", elements.Select(e => $"{e.Name}/{e.Kind}"));
        model.DeselectAll();

        // Ctrl+3 shows the Frames panel; Ctrl+Alt+P (Put Photo in Frame) gives way while typing.
        var ctrl3 = _window!.InputBindings.OfType<KeyBinding>()
            .FirstOrDefault(b => b.Gesture is KeyGesture { Key: Key.D3, Modifiers: ModifierKeys.Control });
        if (ctrl3?.Command is RoutedCommand show) show.Execute(ctrl3.CommandParameter, _window);
        _log.Check("Ctrl+3 shows the Frames panel", model.SidebarTab == SidebarTab.Frames, () => $"tab {model.SidebarTab}");
        _log.Check("Ctrl+Alt+P puts a photo in a frame",
                   EditorCommands.PutPhotoInFrame.InputGestures.OfType<TypingSafeKeyGesture>()
                       .Any(g => g.Key == Key.P && g.Modifiers == (ModifierKeys.Control | ModifierKeys.Alt)),
                   () => "no typing-safe Ctrl+Alt+P gesture");
        model.SidebarTab = SidebarTab.Frames;
        await Pause(0.6);
        var panel = Descendant<FramesPanel>(_window, p => p.IsVisible);
        var tiles = new List<Button>();
        if (panel is not null) CollectButtons(panel, tiles, name => name.EndsWith(" frame", StringComparison.Ordinal));
        _log.Check("Frames panel shows 77 frames with Narrator names", tiles.Count == FramePreset.All.Count && tiles.Count == 77,
                   () => $"{tiles.Count} tiles");

        // A made-up landscape photo, and a circle frame away from it.
        model.ImportData(FramePreviews.SamplePhoto, "Sample photo", new PointD(300, 560));
        await Pause(0.3);
        if (model.SingleSelection is not { Kind: ElementKind.Image } photo)
        {
            _log.Fail("sample photo added", Describe(model.Selection));
            return;
        }
        var photoAsset = ((ImageContent)photo.Content).AssetId;
        model.DeselectAll();
        model.AddFrame(FramePreset.Preset("circle")!, new PointD(820, 300));
        await Pause(0.3);
        if (model.SingleSelection is not { Content: FrameContent empty } added)
        {
            _log.Fail("adding a frame", Describe(model.Selection));
            return;
        }
        _log.Check("adding a frame selects an empty frame", empty.Photo is null && added.Name == "Circle Frame", () => added.Name);
        _log.Check("add frame undo name", Undo.UndoActionName == "Add Frame", () => $"“{Undo.UndoActionName}”");

        // Drag the photo onto the frame: it previews inside (held for the screenshot), then goes in on release.
        model.Selection = new HashSet<Guid> { photo.Id };
        var token = Undo.StateToken;
        var from = controller.DesignToView(HitPoint(photo));
        var to = controller.DesignToView(added.Center);
        controller.PointerDown(from, CanvasModifiers.None, 1, PointerKind.Mouse);
        for (int i = 1; i <= 12; i++)
        {
            double t = i / 12.0;
            controller.PointerMove(new PointD(from.X + (to.X - from.X) * t, from.Y + (to.Y - from.Y) * t), CanvasModifiers.None, PointerKind.Mouse);
        }
        _log.Check("a photo dragged over a frame targets it", controller.FrameDropTargetId == added.Id,
                   () => $"target {controller.FrameDropTargetId?.ToString() ?? "none"}");
        await Snapshot(_window, "16-frame-drop.png");
        controller.PointerUp(to, CanvasModifiers.None, PointerKind.Mouse);
        await Pause(0.3);
        var filled = E(added.Id)?.Content as FrameContent;
        _log.Check("dropping a photo on a frame puts it in",
                   filled?.Photo?.AssetId == photoAsset && E(photo.Id) is null && model.Selection.SetEquals([added.Id]),
                   () => $"photo {filled?.Photo?.AssetId}, image {(E(photo.Id) is null ? "gone" : "still there")}, {Describe(model.Selection)}");
        _log.Check("drop undo name", Undo.UndoActionName == "Put Photo in Frame", () => $"“{Undo.UndoActionName}”");
        model.Undo();
        bool oneStep = Undo.StateToken == token && E(photo.Id) is not null && (E(added.Id)?.Content as FrameContent)?.Photo is null;
        model.Redo();
        _log.Check("putting the photo in is one undo step", oneStep && (E(added.Id)?.Content as FrameContent)?.Photo is not null,
                   () => $"after one undo: {Names(model.Design.Elements)}");

        // Double-click to adjust; dragging slides the photo inside; + zooms; Enter finishes.
        var center = added.Center;
        Click(center);
        Click(center, clicks: 2);
        _log.Check("double-click adjusts the frame's photo", model.AdjustingFrameId == added.Id,
                   () => $"adjusting {model.AdjustingFrameId?.ToString() ?? "nothing"}");
        // Earlier steps left the inspector scrolled down; show its Photo section (Done, zoom, position).
        Descendant<FrameInspector>(_window, i => i.IsVisible)?.BringIntoView(new Rect(0, 0, 1, 1));
        await Pause(0.3);
        var grab = controller.DesignToView(center);
        controller.PointerDown(grab, CanvasModifiers.None, 1, PointerKind.Mouse);
        for (int i = 1; i <= 8; i++) controller.PointerMove(new PointD(grab.X + i * 5, grab.Y), CanvasModifiers.None, PointerKind.Mouse);
        await Snapshot(_window, "16b-frame-adjust.png");
        controller.PointerUp(new PointD(grab.X + 40, grab.Y), CanvasModifiers.None, PointerKind.Mouse);
        var slid = (E(added.Id)?.Content as FrameContent)?.Photo;
        _log.Check("dragging slides the photo in the frame", (slid?.FocusX ?? 0.5) < 0.45 && Undo.UndoActionName == "Move Photo",
                   () => $"focus x {slid?.FocusX}, “{Undo.UndoActionName}”");
        EditorCanvas.FocusCanvas();
        bool zoomed = controller.KeyDown(CanvasKey.Plus, CanvasModifiers.None);
        _log.Check("+ zooms the photo", zoomed && ((E(added.Id)?.Content as FrameContent)?.Photo?.Zoom ?? 1) > 1.05,
                   () => $"handled {zoomed}, zoom {(E(added.Id)?.Content as FrameContent)?.Photo?.Zoom}");
        bool finished = controller.KeyDown(CanvasKey.Enter, CanvasModifiers.None);
        _log.Check("Enter finishes adjusting", finished && model.AdjustingFrameId is null && model.Selection.SetEquals([added.Id]),
                   () => $"handled {finished}, adjusting {model.AdjustingFrameId?.ToString() ?? "nothing"}, {Describe(model.Selection)}");

        // The Captioned Print tile restyles the selected frame and keeps the photo.
        var captioned = tiles.FirstOrDefault(t => AutomationProperties.GetName(t) == "Captioned Print frame");
        bool pressed = captioned is not null && Invoke(captioned);
        if (!pressed) model.AddFrame(FramePreset.Preset("instant-caption")!);
        await Pause(0.6);
        var restyled = E(added.Id)?.Content as FrameContent;
        _log.Check("the Captioned Print tile restyles the selected frame", pressed && restyled?.Shape.Kind == FrameShapeKind.Rectangle &&
                   restyled.Mat?.Caption?.Text == "Best day ever" && restyled.Photo?.AssetId == photoAsset,
                   () => $"pressed {pressed}, shape {restyled?.Shape.Kind}, caption “{restyled?.Mat?.Caption?.Text}”");

        // The inspector's Border check box, then an orange border.
        await Pause(0.3);
        var inspector = Descendant<FrameInspector>(_window, i => i.IsVisible);
        _log.Check("the inspector shows the frame's settings", inspector is not null, () => "no visible FrameInspector");
        var borderBox = inspector is null ? null : Descendant<CheckBox>(inspector, c => AutomationProperties.GetName(c) == "Frame border");
        bool toggled = borderBox is not null && Toggle(borderBox);
        if (!toggled) model.SetFrameBorder(true);
        model.SetFrameBorderColor(RGBAColor.BrandOrange);
        await Pause(0.6);
        var bordered = (E(added.Id)?.Content as FrameContent)?.Border;
        _log.Check("the Border check box adds an orange border", toggled && bordered?.Color == RGBAColor.BrandOrange && bordered.Width > 0,
                   () => $"toggled {toggled}, border {bordered?.Color.HexString ?? "none"}");
        await Snapshot(_window, "16c-frames.png");

        // The Mat & caption section, scrolled into view.
        var matTitle = inspector is null ? null : Descendant<TextBlock>(inspector, t => t.IsVisible && t.Text == "Mat & caption");
        if (matTitle is not null)
        {
            matTitle.BringIntoView(new Rect(0, 0, 1, 600));
            await Pause(0.4);
            await Snapshot(_window, "16d-frame-inspector.png");
        }
        var svg = System.Text.Encoding.UTF8.GetString(SvgExporter.ExportData(model.Design));
        _log.Check("SVG export clips the framed photo", svg.Contains("<clipPath id=\"window-", StringComparison.Ordinal),
                   () => $"{svg.Length} characters, no window clip");

        // Detach gives the photo back as an image, on top of the emptied frame.
        var framed = model.Design;
        model.DetachPhoto(added.Id);
        await Pause(0.3);
        var detached = model.SingleSelection;
        _log.Check("Detach Photo makes an image again",
                   detached is { Kind: ElementKind.Image, Content: ImageContent { } image } && image.AssetId == photoAsset &&
                   (E(added.Id)?.Content as FrameContent)?.Photo is null,
                   () => $"{detached?.Name}/{detached?.Kind}");
        model.Undo();
        _log.Check("undo detach puts it back", model.Design == framed, () => Names(model.Design.Elements));

        // A shape turns into a frame of the same outline; a cut line follows a frame.
        if (Star() is { } star)
        {
            model.Selection = new HashSet<Guid> { star.Id };
            model.TurnSelectionIntoFrame();
            await Pause(0.3);
            _log.Check("Turn into Frame makes a custom frame", (E(star.Id)?.Content as FrameContent)?.Shape.Kind == FrameShapeKind.Custom,
                       () => $"{E(star.Id)?.Kind}");
            model.Undo();
            _log.Check("undo turns it back", E(star.Id)?.Kind == ElementKind.Shape, () => $"{E(star.Id)?.Kind}");
        }
        else
        {
            _log.Fail("Turn into Frame makes a custom frame", "the demo design has no shape");
        }
        model.Selection = new HashSet<Guid> { added.Id };
        model.AddCutLine();
        await Pause(0.3);
        var last = model.Design.Elements[^1];
        _log.Check("Add Cut Line adds an outline on top", last.Name == "Cut Line" && last.Content is VectorContent { Paths: [{ Stroke: not null }, ..] },
                   () => $"{last.Name}/{last.Kind}");
        model.Undo();

        // Undo the rest, step by step, back to how the design was. (Each change is its own step on
        // Windows, so Add Border and Border Colour are two, where the Mac's run loop grouped them.)
        string[] expected = ["Border Colour", "Add Border", "Change Frame", "Zoom Photo", "Move Photo", "Put Photo in Frame", "Add Frame", "Paste"];
        var undone = new List<string>();
        for (int i = 0; i < 12 && expected.Contains(Undo.UndoActionName) && model.Design != before; i++)
        {
            undone.Add(Undo.UndoActionName);
            model.Undo();
        }
        _log.Check("undo steps back through the frame changes", undone.SequenceEqual(expected), () => string.Join(", ", undone));
        _log.Check("undo removes the frame and the sample photo", model.Design == before,
                   () => $"“{Undo.UndoActionName}”: {Names(model.Design.Elements)}");
        model.DeselectAll();
        model.SidebarTab = SidebarTab.Brand;
        await Pause(0.3);
    }

    /// Buttons under <paramref name="root"/> whose Narrator name matches, in order.
    static void CollectButtons(DependencyObject root, List<Button> buttons, Func<string, bool> match)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button button && match(AutomationProperties.GetName(button))) buttons.Add(button);
            else CollectButtons(child, buttons, match);
        }
    }

    /// Presses <paramref name="button"/> the way Narrator does (its Invoke pattern).
    static bool Invoke(Button button)
    {
        if (UIElementAutomationPeer.CreatePeerForElement(button)?.GetPattern(PatternInterface.Invoke) is not IInvokeProvider invoke) return false;
        invoke.Invoke();
        return true;
    }

    /// The effect tiles in the gallery, in order.
    static void CollectTiles(DependencyObject root, List<ChoiceToggle> tiles)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ChoiceToggle tile && AutomationProperties.GetName(tile).EndsWith("effect", StringComparison.Ordinal)) tiles.Add(tile);
            else CollectTiles(child, tiles);
        }
    }

    /// Presses the tile Narrator calls <paramref name="name"/> through its Toggle pattern.
    static bool PressTile(IEnumerable<ChoiceToggle> tiles, string name) =>
        tiles.FirstOrDefault(t => AutomationProperties.GetName(t) == name) is { } tile && Toggle(tile);

    /// Toggles <paramref name="control"/> the way Narrator does. False if it has no Toggle pattern.
    static bool Toggle(UIElement control)
    {
        if (UIElementAutomationPeer.CreatePeerForElement(control)?.GetPattern(PatternInterface.Toggle) is not IToggleProvider toggle) return false;
        toggle.Toggle();
        return true;
    }

    /// The canvas as drawn now: RGBA pixels at the viewport's device scale.
    (byte[] Pixels, int Width, int Height) CanvasPixels()
    {
        using var image = EditorCanvas!.Painter.Snapshot();
        var info = new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        var pixels = new byte[info.BytesSize];
        unsafe
        {
            fixed (byte* p = pixels)
            {
                if (!image.ReadPixels(info, (IntPtr)p, info.RowBytes, 0, 0)) return ([], 0, 0);
            }
        }
        return (pixels, image.Width, image.Height);
    }

    /// How many pixels inside <paramref name="area"/> (design coordinates) clearly differ between
    /// two canvas pictures. Only pixels inside both pictures are read; −1 if they don't match in size.
    int ChangedPixels((byte[] Pixels, int Width, int Height) a, (byte[] Pixels, int Width, int Height) b, RectD area)
    {
        if (a.Width != b.Width || a.Height != b.Height || a.Pixels.Length == 0 || a.Pixels.Length != b.Pixels.Length) return -1;
        var viewport = EditorCanvas!.Controller.Viewport;
        var p0 = viewport.ToView(new PointD(area.MinX, area.MinY));
        var p1 = viewport.ToView(new PointD(area.MaxX, area.MaxY));
        double scale = viewport.DeviceScale;
        int x0 = Math.Clamp((int)Math.Floor(Math.Min(p0.X, p1.X) * scale), 0, a.Width);
        int x1 = Math.Clamp((int)Math.Ceiling(Math.Max(p0.X, p1.X) * scale), 0, a.Width);
        int y0 = Math.Clamp((int)Math.Floor(Math.Min(p0.Y, p1.Y) * scale), 0, a.Height);
        int y1 = Math.Clamp((int)Math.Ceiling(Math.Max(p0.Y, p1.Y) * scale), 0, a.Height);
        int changed = 0;
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                int i = (y * a.Width + x) * 4;
                if (Math.Abs(a.Pixels[i] - b.Pixels[i]) > 32 || Math.Abs(a.Pixels[i + 1] - b.Pixels[i + 1]) > 32 ||
                    Math.Abs(a.Pixels[i + 2] - b.Pixels[i + 2]) > 32)
                {
                    changed++;
                }
            }
        }
        return changed;
    }

    async Task HandleResizesAsync()
    {
        ResetCanvas();
        if (Star() is not { } star) return;
        var model = Model;
        model.Selection = new HashSet<Guid> { star.Id };
        var corner = EditorCanvas!.Controller.HandlePoint(Handle.BottomRight) ?? new PointD(star.Frame.MaxX, star.Frame.MaxY);
        Drag(corner, new PointD(corner.X + 60, corner.Y + 30));
        var resized = E(star.Id);
        _log.Check("handle resizes", resized is not null && Math.Abs(resized.Frame.Width - (star.Frame.Width + 60)) < 0.5 &&
                                     resized.Frame.Origin == star.Frame.Origin,
                   () => $"{resized?.Frame} from {star.Frame}");
        _log.Check("resize undo name", Undo.UndoActionName == "Resize", () => $"“{Undo.UndoActionName}”");
        model.Undo();
        await Pause(0.3);
    }

    async Task RotateKnobAsync()
    {
        ResetCanvas();
        if (Star() is not { } star) return;
        var model = Model;
        var controller = EditorCanvas!.Controller;
        model.Selection = new HashSet<Guid> { star.Id };
        var knob = controller.RotateKnobPoint ??
                   new PointD(star.Frame.MidX, star.Frame.MinY - HandleMetrics.Mouse.RotateDistance / controller.Viewport.Zoom);
        // Straight out to the right of the centre is 90°; kept inside the view so the canvas doesn't scroll.
        var target = InsideView(controller.DesignToView(new PointD(star.Frame.MaxX + 200, star.Frame.MidY)));
        DragView(controller.DesignToView(knob), target);
        var rotated = E(star.Id);
        _log.Check("rotate handle rotates", rotated is not null && Math.Abs(rotated.Rotation - 90) < 1, () => $"rotation {rotated?.Rotation}");
        model.Undo();
        await Pause(0.3);
    }

    async Task MarqueeSelectsAsync()
    {
        ResetCanvas();
        if (Star() is not { } star) return;
        var model = Model;
        var controller = EditorCanvas!.Controller;
        model.DeselectAll();
        // From the empty pasteboard beyond the artboard's bottom-right corner.
        var start = InsideView(controller.DesignToView(new PointD(model.Design.Size.Width + 40, model.Design.Size.Height + 40)));
        if (controller.ElementAt(controller.ViewToDesign(start)) is { } blocker)
        {
            _log.Step($"marquee start point is on “{blocker.Name}”");
        }
        DragView(start, controller.DesignToView(star.Center));
        _log.Check("marquee selects", model.Selection.Contains(star.Id), () => $"{model.Selection.Count} selected, not the star");
        await Pause(0.3);
    }

    async Task ControlDragDuplicatesAsync()
    {
        ResetCanvas();
        if (Star() is not { } star) return;
        var model = Model;
        model.DeselectAll();
        int count = model.Design.Elements.Count;
        Drag(star.Center, new PointD(star.Center.X - 150, star.Center.Y - 150), CanvasModifiers.Control);
        var copy = model.SingleSelection;
        _log.Check("ctrl-drag duplicates", model.Design.Elements.Count == count + 1 && copy is not null && copy.Id != star.Id,
                   () => $"{model.Design.Elements.Count} elements (was {count}), selection {Describe(model.Selection)}");
        _log.Check("ctrl-drag leaves the original", E(star.Id)?.Frame == star.Frame, () => $"{E(star.Id)?.Frame} vs {star.Frame}");
        _log.Check("ctrl-drag moves the copy", copy is not null && Math.Abs(copy.Frame.MinX - (star.Frame.MinX - 150)) < 0.5 &&
                                               Math.Abs(copy.Frame.MinY - (star.Frame.MinY - 150)) < 0.5,
                   () => $"{copy?.Frame}");
        _log.Check("ctrl-drag undo name", Undo.UndoActionName == "Duplicate", () => $"“{Undo.UndoActionName}”");
        model.Undo();
        _log.Check("undo duplicate", model.Design.Elements.Count == count, () => $"{model.Design.Elements.Count} elements");
        await Pause(0.3);
    }

    async Task KeyboardNudgeAsync()
    {
        ResetCanvas();
        if (Star() is not { } star) return;
        var model = Model;
        model.Selection = new HashSet<Guid> { star.Id };
        EditorCanvas!.FocusCanvas();
        bool handled = EditorCanvas.Controller.KeyDown(CanvasKey.Right, CanvasModifiers.Shift);
        _log.Check("shift-arrow nudges 10", handled && Math.Abs((E(star.Id)?.Frame.MinX ?? double.NaN) - star.Frame.MinX - 10) < 0.01,
                   () => $"handled {handled}, x {E(star.Id)?.Frame.MinX} from {star.Frame.MinX}");
        model.Undo();
        await Pause(0.3);
    }

    async Task TextEditingAsync()
    {
        ResetCanvas();
        var model = Model;
        var canvas = EditorCanvas!;
        if (TextElement() is not { } text || text.Content is not TextContent original)
        {
            _log.Fail("double-click edits text", "the demo design has no text");
            return;
        }
        var point = HitPoint(text);
        Click(point);
        Click(point, clicks: 2);
        await Pause(0.6); // the text box loads and takes focus
        var editor = canvas.ActiveTextEditor;
        _log.Check("double-click edits text", model.EditingTextId == text.Id && editor is not null,
                   () => $"editing {model.EditingTextId?.ToString() ?? "nothing"}, text box {(editor is null ? "missing" : "shown")}");
        if (editor is not null)
        {
            for (int i = 0; i < 30 && !editor.IsLoaded; i++) await Task.Delay(100);
            editor.Focus();
            editor.SelectAll();
            TypeInto(editor, TypedText);
            await Pause(0.3);
            if (editor.Text != TypedText)
            {
                _log.Step($"typed text didn't arrive (“{editor.Text}”); replacing the text box's selection instead");
                editor.SelectAll();
                editor.SelectedText = TypedText;
                await Pause(0.2);
            }
        }
        bool stillEditing = model.EditingTextId == text.Id;
        model.EndTextEditing(commit: true);
        await Pause(0.3);
        var edited = (E(text.Id)?.Content as TextContent)?.Text;
        _log.Check("typing updates text", edited == TypedText,
                   () => $"“{edited ?? "nil"}” (editing {(stillEditing ? "was still on" : "had already ended")} after typing)");
        _log.Check("text edit undo name", Undo.UndoActionName == "Edit Text", () => $"“{Undo.UndoActionName}”");
        model.Undo();
        _log.Check("undo text edit", (E(text.Id)?.Content as TextContent)?.Text == original.Text,
                   () => (E(text.Id)?.Content as TextContent)?.Text ?? "nil");
        await Pause(0.3);
    }

    async Task CopyPasteAsync()
    {
        ResetCanvas();
        if (Star() is not { } star) return;
        var model = Model;
        int count = model.Design.Elements.Count;
        var contents = ElementClipboard.Copy([star], model.Design, model.Preferences);
        _log.Check("copy makes clipboard contents", contents is not null, () => "nothing to copy");
        if (contents is null) return;
        // Through the real Windows clipboard; a private pasteboard if another app is holding it.
        IPasteboard? board = WindowsClipboard.Copy(contents) ? WindowsClipboard.Current() : null;
        if (board is not { HasElements: true })
        {
            _log.Step("Windows clipboard unavailable; pasting from a private pasteboard");
            board = new PrivatePasteboard(contents);
        }
        bool pasted = ElementClipboard.Paste(model, board);
        _log.Check("paste adds element", pasted && model.Design.Elements.Count == count + 1,
                   () => $"pasted {pasted}, {model.Design.Elements.Count} elements (was {count})");
        _log.Check("pasted is selected", model.Selection.Count == 1 && !model.Selection.Contains(star.Id), () => Describe(model.Selection));
        model.Undo();
        _log.Check("undo paste", model.Design.Elements.Count == count, () => $"{model.Design.Elements.Count} elements");
        await Pause(0.3);
    }

    // MARK: - Cut-out Studio, files

    async Task CutoutSessionAsync()
    {
        ResetCanvas();
        var model = Model;
        if (ImageElement() is not { } image)
        {
            _log.Fail("studio opens existing cut-out", "the demo design has no photo");
            return;
        }
        using var session = new CutoutSession(model, image.Id);
        _log.Check("studio opens existing cut-out", session.Mode == CutoutMode.Current, () => $"mode {session.Mode}");
        if (session.IsSubjectDetectionAvailable)
        {
            session.Mode = CutoutMode.Subject;
            await Within(session.WhenIdleAsync(), TimeSpan.FromSeconds(120));
            _log.Check("studio finds subject", session.Analysis is { IsEmpty: false }, () => session.Message ?? "no analysis");
        }
        else
        {
            _log.Fail("studio finds subject", $"subject detection unavailable (no model at {BackgroundRemover.ResolvedModelPath})");
        }

        double keptBefore = session.KeptFraction;
        session.Brush = CutoutBrush.Erase;
        double midY = session.WorkingHeight / 2.0;
        session.Paint(new PointD(0, midY), new PointD(session.WorkingWidth, midY), 60);
        session.FinishStroke();
        _log.Check("erase brush removes pixels", session.KeptFraction < keptBefore, () => $"{session.KeptFraction} vs {keptBefore}");

        session.Mode = CutoutMode.ColorKey;
        await Within(session.WhenIdleAsync(), TimeSpan.FromSeconds(60));
        _log.Check("colour key keeps subject", session.KeptFraction is > 0.05 and < 0.95, () => $"{session.KeptFraction}");

        var oldMask = MaskOf(image.Id);
        var apply = session.ApplyAsync();
        bool applied = await Within(apply, TimeSpan.FromSeconds(120)) && apply.Result;
        var newMask = MaskOf(image.Id);
        _log.Check("apply sets new mask", applied && newMask is not null && newMask != oldMask, () => $"applied {applied}, mask {newMask}");
        _log.Check("cut-out undo name", Undo.UndoActionName == CutoutSession.ApplyActionName, () => $"“{Undo.UndoActionName}”");
        model.Undo();
        _log.Check("undo cut-out", MaskOf(image.Id) == oldMask, () => $"{MaskOf(image.Id)}");
    }

    /// The first element that differs between two designs, as JSON, for the log.
    static string FirstDifference(Design a, Design b)
    {
        for (int i = 0; i < Math.Min(a.Elements.Count, b.Elements.Count); i++)
        {
            if (a.Elements[i].Equals(b.Elements[i])) continue;
            var ja = DesignJson.WriteElement(a.Elements[i]).ToJsonString();
            var jb = DesignJson.WriteElement(b.Elements[i]).ToJsonString();
            if (ja == jb) return $"element {i} “{a.Elements[i].Name}” differs in memory but writes the same JSON";
            int at = 0;
            while (at < Math.Min(ja.Length, jb.Length) && ja[at] == jb[at]) at++;
            int from = Math.Max(0, at - 60);
            return $"element {i} “{a.Elements[i].Name}”: …{ja[from..Math.Min(ja.Length, at + 60)]}… vs …{jb[from..Math.Min(jb.Length, at + 60)]}…";
        }
        return "elements match one by one";
    }

    Task SaveAndReloadAsync()
    {
        var model = Model;
        var document = _window!.ViewModel.Document;
        var temp = Path.Combine(Path.GetTempPath(), $"Wheelhouse walkthrough {Guid.NewGuid():N}{DesignDocument.FileExtension}");
        try
        {
            AtomicFile.Write(temp, document.DataForSaving());
            var reopened = DesignDocument.Open(temp, model.Services);
            var reloaded = reopened.Model.Design;
            _log.Check("save/reload round trip", reloaded.Elements.Equals(model.Design.Elements) && reloaded.Size == model.Design.Size,
                       () => $"{reloaded.Elements.Count} elements {reloaded.Size} vs {model.Design.Elements.Count} {model.Design.Size}; {FirstDifference(reloaded, model.Design)}");
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Only a temporary file.
            }
        }
        return Task.CompletedTask;
    }

    Task SvgExportAsync()
    {
        var svg = SvgExporter.ExportData(Model.Design);
        var imported = SvgImporter.ImportSvg(svg);
        _log.Check("SVG export re-imports", imported.Elements.Count >= 1, () => $"{imported.Elements.Count} elements");
        return Task.CompletedTask;
    }

    /// design.svg, design.png and design.wheelhouse, for looking at.
    Task ExportFilesAsync()
    {
        var design = Model.Design;
        File.WriteAllBytes(Path.Combine(_out, "design.svg"), SvgExporter.ExportData(design));
        using (var image = Renderer.MakeImage(design, scale: 1))
        using (var png = image?.Encode(SKEncodedImageFormat.Png, 100))
        {
            _log.Check("design renders to PNG", png is not null, () => "Renderer.MakeImage returned nothing");
            if (png is not null) File.WriteAllBytes(Path.Combine(_out, "design.png"), png.ToArray());
        }
        File.WriteAllBytes(Path.Combine(_out, "design.wheelhouse"), design.Encode());
        return Task.CompletedTask;
    }

    async Task SettingsWindowAsync()
    {
        _documents.ShowSettings();
        var settings = await WaitForWindow<SettingsWindow>(TimeSpan.FromSeconds(15));
        _log.Check("Settings window opens", settings is not null, () => "no Settings window after 15 s");
        if (settings is null) return;
        await Pause(1);
        await Snapshot(settings, "10-settings.png");
        settings.Close();
        await Pause(0.3);
    }

    async Task DarkThemeAsync()
    {
        if (App.Options.Theme != ThemeOverride.Dark)
        {
            _log.Step("dark theme screenshot skipped (start with --theme dark for it)");
            return;
        }
        Model.SidebarTab = SidebarTab.Brand;
        Model.DeselectAll();
        await Pause(0.8);
        await Snapshot(_window, "11-dark-theme.png");
    }

    // MARK: - Finishing

    /// Writes the last line, closes every window without asking to save and exits.
    void Finish()
    {
        int code;
        try
        {
            if (_snappingBefore is { } snapping && _window is not null) Model.SnappingEnabled = snapping;
            ResetIfOpen();
            _guard?.Sweep();
        }
        catch (Exception e)
        {
            _log.Fail("clean-up", e);
        }
        finally
        {
            _guard?.Dispose();
            _log.Done(_window is null ? 0 : Model.Design.Elements.Count);
            code = _log.Failures == 0 ? 0 : 1;
            s_watchdog?.Dispose();
            // If something keeps the app from closing, end the process anyway.
            s_exitBackstop = new Timer(_ => ExitNow(code), null, TimeSpan.FromSeconds(30), Timeout.InfiniteTimeSpan);
        }

        var app = Application.Current;
        Environment.ExitCode = code;
        app.Exit += (_, e) => e.ApplicationExitCode = code;
        foreach (var window in app.Windows.OfType<Window>().Where(w => w is not EditorWindow).ToList())
        {
            TryClose(window.Close);
        }
        foreach (var window in _documents.Windows.ToList())
        {
            TryClose(window.CloseDiscardingChanges);
        }
        // Closing the last design window shuts the app down; this covers the case where none were open.
        if (_documents.Windows.Count == 0) TryClose(() => app.Shutdown(code));

        static void TryClose(Action close)
        {
            try
            {
                close();
            }
            catch (Exception e)
            {
                // The log is complete by now; the backstop timer still ends the process.
                ErrorLog.Write("Closing a window after the walkthrough", e);
            }
        }
    }

    void ResetIfOpen()
    {
        if (_window is null) return;
        EditorCanvas?.Controller.CancelDrag();
        Model.EndTextEditing(commit: true);
        Model.EndCropping();
    }

    /// The watchdog fired: the walkthrough is stuck somewhere. Logs it and ends the process.
    void GiveUp()
    {
        _log.Fail("walkthrough", $"didn't finish within {Deadline.TotalMinutes:0} minutes");
        _log.Done(_elementCount);
        ExitNow(1);
    }

    static void ExitNow(int code)
    {
        // Environment.Exit can wait on a stuck UI thread; a hard kill follows if it does.
        var killer = new Thread(() =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(10));
            Process.GetCurrentProcess().Kill();
        }) { IsBackground = true };
        killer.Start();
        Environment.Exit(code);
    }

    // MARK: - Steps, pauses and checks

    /// Runs one part of the walkthrough; an exception or a timeout is logged and the walkthrough goes on.
    async Task Step(string name, Func<Task> body, int timeoutSeconds = 60)
    {
        if (_log.IsDone) return;
        _log.Step(name);
        _guard?.Sweep();
        Task task;
        try
        {
            task = body();
        }
        catch (Exception e)
        {
            _log.Fail(name, e);
            return;
        }
        if (!await Within(task, TimeSpan.FromSeconds(timeoutSeconds)))
        {
            _log.Fail(name, $"timed out after {timeoutSeconds} s");
            return;
        }
        try
        {
            await task;
        }
        catch (Exception e)
        {
            _log.Fail(name, e);
        }
        if (_window is not null) _elementCount = Model.Design.Elements.Count;
    }

    /// Waits for <paramref name="task"/> for at most <paramref name="timeout"/>. True if it finished.
    static async Task<bool> Within(Task task, TimeSpan timeout)
    {
        if (task.IsCompleted) return true;
        using var cancel = new CancellationTokenSource();
        var finished = await Task.WhenAny(task, Task.Delay(timeout, cancel.Token));
        cancel.Cancel();
        return finished == task;
    }

    /// Waits a while, then until WPF has finished layout and rendering.
    async Task Pause(double seconds)
    {
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        await Settle();
    }

    async Task Settle() =>
        await Within(_dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task, TimeSpan.FromSeconds(5));

    async Task Snapshot(Window? window, string name)
    {
        if (window is not { IsVisible: true })
        {
            _log.Fail($"screenshot {name}", "the window isn't open");
            return;
        }
        bool wasTopmost = window.Topmost;
        try
        {
            // In front of anything else on the desktop while it's captured.
            window.Topmost = true;
            await Pause(0.35);
            var (width, height) = WindowCapture.Save(window, Path.Combine(_out, name));
            _log.Step($"screenshot {name} {width}×{height} ({WindowCapture.LastMethod})");
        }
        catch (Exception e)
        {
            _log.Fail($"screenshot {name}", e);
        }
        finally
        {
            if (window.IsVisible) window.Topmost = wasTopmost;
        }
    }

    async Task<T?> WaitForWindow<T>(TimeSpan timeout) where T : Window
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (Application.Current.Windows.OfType<T>().FirstOrDefault(w => w.IsLoaded && w.IsVisible) is { } window) return window;
            await Task.Delay(100);
        }
        return null;
    }

    /// Waits for a dialog the model was told to dismiss to close; closes it directly if it doesn't.
    async Task CloseWindow<T>(string title) where T : Window
    {
        for (int i = 0; i < 100 && Application.Current.Windows.OfType<T>().Any(); i++) await Task.Delay(100);
        var stuck = Application.Current.Windows.OfType<T>().ToList();
        _log.Check($"{title} window closes", stuck.Count == 0, () => "still open after 10 s; closing it directly");
        foreach (var window in stuck) window.Close();
        await Pause(0.5);
    }

    // MARK: - Canvas input

    /// Presses and releases at a design point, as the canvas does for a mouse click.
    void Click(PointD design, CanvasModifiers modifiers = CanvasModifiers.None, int clicks = 1)
    {
        var controller = EditorCanvas!.Controller;
        var view = controller.DesignToView(design);
        controller.PointerDown(view, modifiers, clicks, PointerKind.Mouse);
        controller.PointerUp(view, modifiers, PointerKind.Mouse);
    }

    void Drag(PointD from, PointD to, CanvasModifiers modifiers = CanvasModifiers.None)
    {
        var controller = EditorCanvas!.Controller;
        DragView(controller.DesignToView(from), controller.DesignToView(to), modifiers);
    }

    /// Presses at <paramref name="from"/>, moves to <paramref name="to"/> in 12 steps and releases
    /// (view coordinates, like the mouse).
    void DragView(PointD from, PointD to, CanvasModifiers modifiers = CanvasModifiers.None)
    {
        var controller = EditorCanvas!.Controller;
        controller.PointerDown(from, modifiers, 1, PointerKind.Mouse);
        for (int i = 1; i <= 12; i++)
        {
            double t = i / 12.0;
            controller.PointerMove(new PointD(from.X + (to.X - from.X) * t, from.Y + (to.Y - from.Y) * t), modifiers, PointerKind.Mouse);
        }
        controller.PointerUp(to, modifiers, PointerKind.Mouse);
    }

    /// A view point moved inside the canvas (so dragging there doesn't scroll it).
    PointD InsideView(PointD view)
    {
        var size = EditorCanvas!.Controller.Viewport.ViewSize;
        return new PointD(Math.Clamp(view.X, 4, Math.Max(4, size.Width - 4)), Math.Clamp(view.Y, 4, Math.Max(4, size.Height - 4)));
    }

    /// A point on <paramref name="element"/> that hits it (not something on top of it): its centre if possible.
    PointD HitPoint(Element element)
    {
        var controller = EditorCanvas!.Controller;
        if (controller.ElementAt(element.Center)?.Id == element.Id) return element.Center;
        var frame = element.Frame;
        foreach (double fy in new[] { 0.5, 0.3, 0.7 })
        {
            foreach (double fx in new[] { 0.5, 0.65, 0.35, 0.8, 0.2, 0.9, 0.1 })
            {
                var point = new PointD(frame.MinX + frame.Width * fx, frame.MinY + frame.Height * fy);
                if (controller.ElementAt(point)?.Id == element.Id) return point;
            }
        }
        _log.Step($"“{element.Name}” is covered by “{controller.ElementAt(element.Center)?.Name}”");
        return element.Center;
    }

    /// Sends text to the text box the way typing does (text input events), falling back silently.
    static void TypeInto(TextBox box, string text)
    {
        try
        {
            TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, box, text));
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            // The caller checks the result and sets the text directly.
        }
    }

    // MARK: - Lookups

    Element? E(Guid id) => Model.Design.FindElement(id);
    Element? Star() => Model.Design.Elements.FirstOrDefault(e => e.Kind == ElementKind.Shape);
    Element? TextElement() => Model.Design.Elements.FirstOrDefault(e => e.Kind == ElementKind.Text);
    Element? ImageElement() => Model.Design.Elements.FirstOrDefault(e => e.Kind == ElementKind.Image);
    Guid? MaskOf(Guid id) => (E(id)?.Content as ImageContent)?.MaskAssetId;

    string Describe(IReadOnlySet<Guid> selection) =>
        selection.Count == 0 ? "nothing selected"
            : string.Join(", ", selection.Select(id => E(id) is { } e ? $"“{e.Name}”" : id.ToString()));

    /// Copied elements kept in memory, for when the Windows clipboard can't be used.
    sealed class PrivatePasteboard(ElementClipboard.Contents contents) : IPasteboard
    {
        public byte[]? ElementsData() => contents.Elements;
        public IReadOnlyList<string> FilePaths() => [];
        public byte[]? SvgData() => contents.Svg;
        public byte[]? ImageData() => contents.Png;
        public string? Text() => contents.Text;
        public bool HasElements => true;
        public bool HasFiles => false;
        public bool HasSvg => contents.Svg is not null;
        public bool HasImage => contents.Png is not null;
        public bool HasText => contents.Text is not null;
    }
}

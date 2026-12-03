using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Wheelhouse.Shell;

/// Every editor action as a WPF command, so menus, the toolbar, keyboard shortcuts and screen
/// readers all reach the same code, and items enable or disable themselves. Shortcuts follow the
/// Mac version with Ctrl for ⌘ and Alt for ⌥. Standard actions (New, Open, Save, Print, Undo,
/// Redo, Cut, Copy, Paste, Delete, Select All) use WPF's ApplicationCommands.
///
/// Ctrl+Alt shortcuts give way while typing (see <see cref="TypingSafeKeyGesture"/>): on many
/// keyboard layouts Ctrl+Alt is AltGr, which types characters such as @, € or {.
public static class EditorCommands
{
    static RoutedUICommand Command(string text, string name, params InputGesture[] gestures) =>
        new(text, name, typeof(EditorCommands), new InputGestureCollection(gestures));

    static KeyGesture Gesture(Key key, ModifierKeys modifiers, string? display = null)
    {
        bool altGr = modifiers.HasFlag(ModifierKeys.Control) && modifiers.HasFlag(ModifierKeys.Alt);
        if (altGr) return display is null ? new TypingSafeKeyGesture(key, modifiers) : new TypingSafeKeyGesture(key, modifiers, display);
        return display is null ? new KeyGesture(key, modifiers) : new KeyGesture(key, modifiers, display);
    }

    const ModifierKeys Ctrl = ModifierKeys.Control;
    const ModifierKeys CtrlShift = ModifierKeys.Control | ModifierKeys.Shift;
    const ModifierKeys CtrlAlt = ModifierKeys.Control | ModifierKeys.Alt;
    const ModifierKeys AltShift = ModifierKeys.Alt | ModifierKeys.Shift;

    // MARK: File

    public static readonly RoutedUICommand NewFromFile = Command("New Design from SVG or Image…", nameof(NewFromFile), Gesture(Key.N, CtrlAlt));
    public static readonly RoutedUICommand CloseWindow = Command("Close", nameof(CloseWindow), Gesture(Key.W, Ctrl), Gesture(Key.F4, Ctrl));
    public static readonly RoutedUICommand SaveAs = Command("Save As…", nameof(SaveAs), Gesture(Key.S, CtrlShift));
    /// Renames the saved file in place (the Mac's File ▸ Rename…).
    public static readonly RoutedUICommand Rename = Command("Rename…", nameof(Rename));
    public static readonly RoutedUICommand RevertToSaved = Command("Revert to Saved", nameof(RevertToSaved));
    public static readonly RoutedUICommand BrowseVersions = Command("Browse Versions…", nameof(BrowseVersions));
    public static readonly RoutedUICommand Import = Command("Add Image or SVG…", nameof(Import), Gesture(Key.I, CtrlShift));
    public static readonly RoutedUICommand Export = Command("Export…", nameof(Export), Gesture(Key.E, Ctrl));
    public static readonly RoutedUICommand SaveSelectionToLogoLibrary = Command("Save Selection to Logo Library…", nameof(SaveSelectionToLogoLibrary));
    /// Paper, orientation, margins and scaling for printing this design (Shell/PageSetupWindow).
    public static readonly RoutedUICommand PageSetup = Command("Page Setup…", nameof(PageSetup), Gesture(Key.P, CtrlShift));
    public static readonly RoutedUICommand Settings = Command("Settings…", nameof(Settings), Gesture(Key.OemComma, Ctrl, "Ctrl+,"));
    public static readonly RoutedUICommand Exit = Command("Exit", nameof(Exit));
    /// Opens a recent file (parameter: path), or clears the list (no parameter).
    public static readonly RoutedUICommand OpenRecent = Command("Open Recent", nameof(OpenRecent));
    public static readonly RoutedUICommand ClearRecent = Command("Clear Recently Opened", nameof(ClearRecent));

    // MARK: Edit

    public static readonly RoutedUICommand CopyAsPng = Command("Copy as PNG", nameof(CopyAsPng), Gesture(Key.C, CtrlAlt));
    public static readonly RoutedUICommand Duplicate = Command("Duplicate", nameof(Duplicate), Gesture(Key.D, Ctrl));
    public static readonly RoutedUICommand DeselectAll = Command("Deselect All", nameof(DeselectAll), Gesture(Key.A, CtrlShift));
    public static readonly RoutedUICommand EditText = Command("Edit Text", nameof(EditText));

    // MARK: Insert

    public static readonly RoutedUICommand InsertHeading = Command("Heading", nameof(InsertHeading), Gesture(Key.T, CtrlAlt));
    public static readonly RoutedUICommand InsertSubheading = Command("Subheading", nameof(InsertSubheading));
    public static readonly RoutedUICommand InsertBody = Command("Body Text", nameof(InsertBody));
    /// Parameter: the ShapeKind to add.
    public static readonly RoutedUICommand InsertShape = Command("Shape", nameof(InsertShape));
    /// Parameter: the LogoFile to place.
    public static readonly RoutedUICommand PlaceLogo = Command("Logo", nameof(PlaceLogo));

    // MARK: Arrange

    public static readonly RoutedUICommand BringToFront = Command("Bring to Front", nameof(BringToFront), Gesture(Key.OemCloseBrackets, CtrlShift, "Ctrl+Shift+]"));
    public static readonly RoutedUICommand BringForward = Command("Bring Forward", nameof(BringForward), Gesture(Key.OemCloseBrackets, Ctrl, "Ctrl+]"));
    public static readonly RoutedUICommand SendBackward = Command("Send Backward", nameof(SendBackward), Gesture(Key.OemOpenBrackets, Ctrl, "Ctrl+["));
    public static readonly RoutedUICommand SendToBack = Command("Send to Back", nameof(SendToBack), Gesture(Key.OemOpenBrackets, CtrlShift, "Ctrl+Shift+["));
    /// Parameter: the AlignEdge.
    public static readonly RoutedUICommand Align = Command("Align", nameof(Align));
    public static readonly RoutedUICommand DistributeHorizontally = Command("Distribute Horizontally", nameof(DistributeHorizontally));
    public static readonly RoutedUICommand DistributeVertically = Command("Distribute Vertically", nameof(DistributeVertically));
    public static readonly RoutedUICommand FlipHorizontal = Command("Flip Horizontally", nameof(FlipHorizontal), Gesture(Key.H, CtrlShift));
    public static readonly RoutedUICommand FlipVertical = Command("Flip Vertically", nameof(FlipVertical), Gesture(Key.V, CtrlShift | ModifierKeys.Alt));
    public static readonly RoutedUICommand RotateLeft = Command("Rotate 90° Left", nameof(RotateLeft), Gesture(Key.R, CtrlShift));
    public static readonly RoutedUICommand RotateRight = Command("Rotate 90° Right", nameof(RotateRight), Gesture(Key.R, Ctrl));
    public static readonly RoutedUICommand ToggleLock = Command("Lock", nameof(ToggleLock), Gesture(Key.L, Ctrl));
    /// Moves the selection by a few pixels (parameter: a Nudge). Bound to the arrow keys on the canvas.
    public static readonly RoutedUICommand Nudge = Command("Nudge", nameof(Nudge));

    // MARK: Text
    // The Mac's Text menu. Its ⇧⌘X (strikethrough) and ⇧⌘R (align right) are Crop and Rotate 90° Left
    // here, so strikethrough and the four alignments use Alt+Shift instead (Alt+Shift+5 strikes
    // through in Google Docs too). The rest are the Mac's with Ctrl for ⌘ and Ctrl+Alt for ⌥⌘.

    public static readonly RoutedUICommand TextBold = Command("Bold", nameof(TextBold), Gesture(Key.B, Ctrl));
    public static readonly RoutedUICommand TextItalic = Command("Italic", nameof(TextItalic), Gesture(Key.I, Ctrl));
    public static readonly RoutedUICommand TextUnderline = Command("Underline", nameof(TextUnderline), Gesture(Key.U, Ctrl));
    public static readonly RoutedUICommand TextStrikethrough = Command("Strikethrough", nameof(TextStrikethrough), Gesture(Key.D5, AltShift, "Alt+Shift+5"));
    public static readonly RoutedUICommand TextAllCaps = Command("All Caps", nameof(TextAllCaps), Gesture(Key.K, CtrlShift));
    public static readonly RoutedUICommand AlignTextLeft = Command("Align Left", nameof(AlignTextLeft), Gesture(Key.L, AltShift));
    public static readonly RoutedUICommand AlignTextCenter = Command("Align Centre", nameof(AlignTextCenter), Gesture(Key.C, AltShift));
    public static readonly RoutedUICommand AlignTextRight = Command("Align Right", nameof(AlignTextRight), Gesture(Key.R, AltShift));
    public static readonly RoutedUICommand JustifyText = Command("Justify", nameof(JustifyText), Gesture(Key.J, AltShift));
    public static readonly RoutedUICommand TextBigger = Command("Bigger", nameof(TextBigger), Gesture(Key.OemPeriod, CtrlShift, "Ctrl+Shift+>"));
    public static readonly RoutedUICommand TextSmaller = Command("Smaller", nameof(TextSmaller), Gesture(Key.OemComma, CtrlShift, "Ctrl+Shift+<"));
    public static readonly RoutedUICommand TextWiderSpacing = Command("Wider Letter Spacing", nameof(TextWiderSpacing), Gesture(Key.OemPeriod, CtrlAlt, "Ctrl+Alt+."));
    public static readonly RoutedUICommand TextTighterSpacing = Command("Tighter Letter Spacing", nameof(TextTighterSpacing), Gesture(Key.OemComma, CtrlAlt, "Ctrl+Alt+,"));
    public static readonly RoutedUICommand TextMoreLineSpacing = Command("More Line Spacing", nameof(TextMoreLineSpacing), Gesture(Key.Up, CtrlAlt, "Ctrl+Alt+Up"));
    public static readonly RoutedUICommand TextLessLineSpacing = Command("Less Line Spacing", nameof(TextLessLineSpacing), Gesture(Key.Down, CtrlAlt, "Ctrl+Alt+Down"));
    /// Curve Text, or Straighten Text when the text is curved.
    public static readonly RoutedUICommand TextCurve = Command("Curve Text", nameof(TextCurve));
    public static readonly RoutedUICommand TextRemoveEffect = Command("Remove Effect", nameof(TextRemoveEffect));

    /// The Text menu's commands with shortcuts: the in-place text editor runs these itself, so a
    /// text box never swallows them while text is being typed.
    public static IReadOnlyList<RoutedUICommand> TextFormatting { get; } =
    [
        TextBold, TextItalic, TextUnderline, TextStrikethrough, TextAllCaps, AlignTextLeft, AlignTextCenter, AlignTextRight,
        JustifyText, TextBigger, TextSmaller, TextWiderSpacing, TextTighterSpacing, TextMoreLineSpacing, TextLessLineSpacing,
    ];

    // MARK: Image

    /// Crops the selected image on the canvas, moves and zooms the photo in the selected frame, or
    /// finishes either (the Mac's ⌘K).
    public static readonly RoutedUICommand Crop = Command("Crop", nameof(Crop), Gesture(Key.X, CtrlShift));
    public static readonly RoutedUICommand RemoveBackground = Command("Remove Background", nameof(RemoveBackground), Gesture(Key.B, CtrlShift));
    public static readonly RoutedUICommand CutoutStudio = Command("Cut-out Studio…", nameof(CutoutStudio), Gesture(Key.B, CtrlAlt));
    public static readonly RoutedUICommand RestoreOriginalBackground = Command("Restore Original Background", nameof(RestoreOriginalBackground));
    public static readonly RoutedUICommand ReplaceImage = Command("Replace Image…", nameof(ReplaceImage));

    // MARK: Frame

    /// Puts the selected photo into the frame selected with it (the Mac's ⌥⌘P).
    public static readonly RoutedUICommand PutPhotoInFrame = Command("Put Photo in Frame", nameof(PutPhotoInFrame), Gesture(Key.P, CtrlAlt));
    public static readonly RoutedUICommand ChoosePhotoForFrame = Command("Choose Photo for Frame…", nameof(ChoosePhotoForFrame));
    /// Takes the selected frame's photo out as its own image.
    public static readonly RoutedUICommand DetachPhoto = Command("Detach Photo", nameof(DetachPhoto));
    /// Turns the selected shape, logo, text or photo into a frame of the same outline.
    public static readonly RoutedUICommand TurnIntoFrame = Command("Turn into Frame", nameof(TurnIntoFrame));
    /// Adds a thin red outline of the selected frame on top, for cutters.
    public static readonly RoutedUICommand AddCutLine = Command("Add Cut Line", nameof(AddCutLine));

    // MARK: View

    public static readonly RoutedUICommand ZoomIn = Command("Zoom In", nameof(ZoomIn),
        Gesture(Key.OemPlus, Ctrl, "Ctrl+="), Gesture(Key.Add, Ctrl, "Ctrl+Plus"));
    public static readonly RoutedUICommand ZoomOut = Command("Zoom Out", nameof(ZoomOut),
        Gesture(Key.OemMinus, Ctrl, "Ctrl+-"), Gesture(Key.Subtract, Ctrl, "Ctrl+Minus"));
    public static readonly RoutedUICommand ActualSize = Command("Actual Size", nameof(ActualSize), Gesture(Key.D0, Ctrl), Gesture(Key.NumPad0, Ctrl));
    public static readonly RoutedUICommand ZoomToFit = Command("Zoom to Fit", nameof(ZoomToFit), Gesture(Key.D9, Ctrl), Gesture(Key.NumPad9, Ctrl));
    /// Parameter: the zoom level (1 = 100%).
    public static readonly RoutedUICommand ZoomTo = Command("Zoom", nameof(ZoomTo));
    public static readonly RoutedUICommand ToggleSnapping = Command("Snap to Guides", nameof(ToggleSnapping), Gesture(Key.Oem1, Ctrl, "Ctrl+;"));
    /// Parameter: the SidebarTab. Ctrl+1…5 are bound on the window.
    public static readonly RoutedUICommand ShowSidebarTab = Command("Show Panel", nameof(ShowSidebarTab));
    public static readonly RoutedUICommand ToggleSidebar = Command("Show Sidebar", nameof(ToggleSidebar), Gesture(Key.S, CtrlAlt));
    public static readonly RoutedUICommand ToggleInspector = Command("Show Inspector", nameof(ToggleInspector), Gesture(Key.I, CtrlAlt));
    public static readonly RoutedUICommand ToggleFullScreen = Command("Full Screen", nameof(ToggleFullScreen), Gesture(Key.F11, ModifierKeys.None));

    // MARK: Window and Help

    public static readonly RoutedUICommand Minimize = Command("Minimize", nameof(Minimize));
    public static readonly RoutedUICommand Maximize = Command("Maximize", nameof(Maximize));
    /// Parameter: the EditorWindow to bring forward.
    public static readonly RoutedUICommand ActivateWindow = Command("Window", nameof(ActivateWindow));
    public static readonly RoutedUICommand ShowLogoFolder = Command("Show Logo Folder", nameof(ShowLogoFolder));
    public static readonly RoutedUICommand ChooseLogoFolder = Command("Choose Logo Folder…", nameof(ChooseLogoFolder));
    public static readonly RoutedUICommand ReloadLogos = Command("Reload Logos", nameof(ReloadLogos));
    public static readonly RoutedUICommand ShowTips = Command("Wheelhouse Tips", nameof(ShowTips), Gesture(Key.F1, ModifierKeys.None));
    public static readonly RoutedUICommand About = Command("About Wheelhouse", nameof(About));
}

/// A nudge on the canvas: a direction and whether it is the large (Shift) step.
public sealed record Nudge(int Dx, int Dy, bool Large = false);

/// A Ctrl+Alt shortcut that doesn't match while the keyboard is in a text field (a text box, an
/// editable combo box, or the text being edited on the canvas). On layouts such as German, French,
/// Polish or Spanish, Ctrl+Alt is AltGr, which types characters (@, €, {, ł…): matching would run
/// the command and swallow the key, so the character never arrived. Not matching leaves the key
/// alone, and the text field types the character. Menus and buttons still run the command.
public sealed class TypingSafeKeyGesture : KeyGesture
{
    public TypingSafeKeyGesture(Key key, ModifierKeys modifiers) : base(key, modifiers) { }

    public TypingSafeKeyGesture(Key key, ModifierKeys modifiers, string displayString) : base(key, modifiers, displayString) { }

    public override bool Matches(object targetElement, InputEventArgs inputEventArgs) =>
        base.Matches(targetElement, inputEventArgs) && !IsTyping(Keyboard.FocusedElement);

    /// Whether <paramref name="focused"/> (the element with keyboard focus) takes typed text. An
    /// editable combo box's focus is on the text box inside it.
    public static bool IsTyping(object? focused) =>
        focused is TextBoxBase { IsReadOnly: false } or PasswordBox or ComboBox { IsEditable: true, IsReadOnly: false };
}

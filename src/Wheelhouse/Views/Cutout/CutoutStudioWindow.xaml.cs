using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Wheelhouse.Core;
using Wheelhouse.Editor;

namespace Wheelhouse.Views.Cutout;

/// Refines an image's cut-out: subject picking, colour key, erase/keep brushes and edge
/// softening. Applies its result with <see cref="EditorModel.ApplyMask"/> as one undo step.
///
/// The work happens in <see cref="CutoutSession"/>; this window lays out its controls (the Mac's
/// CutoutStudioView) and adds the keyboard shortcuts: S, E and K choose the tool, [ and ] change
/// the brush size, I picks a colour, O shows the original, Ctrl+Z undoes a brush stroke, Ctrl+Plus,
/// Ctrl+Minus, Ctrl+0 and Ctrl+1 zoom, Enter applies and Escape cancels.
public partial class CutoutStudioWindow : Window
{
    readonly CutoutPreview _preview;

    public CutoutStudioWindow(EditorModel model, Guid elementId)
    {
        Model = model;
        ElementId = elementId;
        Session = new CutoutSession(model, elementId);
        InitializeComponent();
        DataContext = Session;

        _preview = new CutoutPreview(Session);
        PreviewHost.Child = _preview;
        _preview.ZoomChanged += (_, _) => UpdateZoom();

        CurrentModeButton.Visibility = Session.HasExistingMask ? Visibility.Visible : Visibility.Collapsed;
        if (!Session.IsSubjectDetectionAvailable)
        {
            SubjectModeButton.ToolTip = BackgroundRemovalException.Describe(BackgroundRemovalError.ModelUnavailable);
        }
        foreach (var backdrop in CutoutBackdropExtensions.All)
        {
            BackdropPicker.Items.Add(new ComboBoxItem { Content = backdrop.Title(), Tag = backdrop, MinHeight = 36 });
        }
        BackdropPicker.SelectedIndex = Array.IndexOf(CutoutBackdropExtensions.All, Session.Backdrop);
        KeySwatches.ItemsSource = new List<ColorSwatch>
        {
            new("Detected background colour", Session.KeyColor),
            new("White", RGBAColor.White),
            new("Black", RGBAColor.Black),
            new("Brand blue", RGBAColor.BrandBlue),
            new("Brand orange", RGBAColor.BrandOrange),
        };
        ShowKeyHex();
        Session.PropertyChanged += SessionChanged;
        PreviewKeyDown += Shortcut;
        Loaded += (_, _) =>
        {
            UpdateZoom();
            _preview.Focus();
        };
    }

    public EditorModel Model { get; }
    public Guid ElementId { get; }
    public CutoutSession Session { get; }

    void SessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CutoutSession.KeyColor) when !KeyHexBox.IsKeyboardFocused:
                ShowKeyHex();
                break;
            case nameof(CutoutSession.Message) when Session.Message is not null:
                // After the binding has shown the new text.
                Dispatcher.BeginInvoke(() => Narrator.Announce(MessageText), DispatcherPriority.Background);
                break;
        }
    }

    // MARK: - Buttons

    async void Apply(object sender, RoutedEventArgs e)
    {
        if (!Session.CanApply) return;
        // Apply itself is disabled by its binding (CanApply) while the mask is prepared.
        CancelButton.IsEnabled = RestoreButton.IsEnabled = false;
        try
        {
            if (await Session.ApplyAsync()) DialogResult = true;
        }
        finally
        {
            if (IsLoaded) CancelButton.IsEnabled = RestoreButton.IsEnabled = true;
        }
    }

    void Cancel(object sender, RoutedEventArgs e) => Close();

    void RestoreOriginal(object sender, RoutedEventArgs e)
    {
        Session.RestoreOriginal();
        DialogResult = true;
    }

    void DetectAgain(object sender, RoutedEventArgs e) => _ = Session.DetectSubjectsAsync();

    void UndoTouchUp(object sender, RoutedEventArgs e) => Session.UndoTouchUp();

    void ClearTouchUps(object sender, RoutedEventArgs e) => Session.ClearTouchUps();

    void SwatchChosen(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ColorSwatch swatch) Session.KeyColor = swatch.Color;
    }

    void BackdropChosen(object sender, SelectionChangedEventArgs e)
    {
        if (BackdropPicker.SelectedItem is ComboBoxItem { Tag: CutoutBackdrop backdrop }) Session.Backdrop = backdrop;
    }

    // MARK: - Key colour as hex

    void ShowKeyHex() => KeyHexBox.Text = Session.KeyColor.HexString.ToUpperInvariant();

    void KeyHexKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitKeyHex();
        e.Handled = true; // Enter uses the colour rather than applying the cut-out
    }

    void KeyHexLostFocus(object sender, KeyboardFocusChangedEventArgs e) => CommitKeyHex();

    void CommitKeyHex()
    {
        if (RGBAColor.FromHex(KeyHexBox.Text) is { } color) Session.KeyColor = color;
        ShowKeyHex();
        KeyHexBox.SelectAll();
    }

    // MARK: - Zoom

    void ZoomIn(object sender, RoutedEventArgs e) => _preview.ZoomIn();
    void ZoomOut(object sender, RoutedEventArgs e) => _preview.ZoomOut();
    void ZoomToFit(object sender, RoutedEventArgs e) => _preview.ZoomToFit();
    void ZoomToActual(object sender, RoutedEventArgs e) => _preview.ZoomToActualPixels();

    void UpdateZoom()
    {
        ZoomLabel.Text = _preview.ZoomText;
        System.Windows.Automation.AutomationProperties.SetName(ZoomLabel, $"Zoom {_preview.ZoomText}");
        ZoomInButton.IsEnabled = _preview.CanZoomIn;
        ZoomOutButton.IsEnabled = _preview.CanZoomOut;
    }

    // MARK: - Keyboard

    void Shortcut(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        if (key == Key.Escape && Session.IsPickingColor)
        {
            Session.IsPickingColor = false; // Escape stops picking before it cancels the studio
            e.Handled = true;
            return;
        }
        if (modifiers == ModifierKeys.Control)
        {
            switch (key)
            {
                case Key.Z:
                    if (Keyboard.FocusedElement is TextBox) return; // undo typing in the hex field
                    Session.UndoTouchUp();
                    break;
                case Key.OemPlus or Key.Add:
                    _preview.ZoomIn();
                    break;
                case Key.OemMinus or Key.Subtract:
                    _preview.ZoomOut();
                    break;
                case Key.D0 or Key.NumPad0:
                    _preview.ZoomToFit();
                    break;
                case Key.D1 or Key.NumPad1:
                    _preview.ZoomToActualPixels();
                    break;
                default:
                    return;
            }
            e.Handled = true;
            return;
        }
        // Single-key tool shortcuts, except while typing or choosing from a list by its first letter.
        if (modifiers != ModifierKeys.None || Keyboard.FocusedElement is TextBox or ComboBox or ComboBoxItem) return;
        switch (key)
        {
            case Key.OemOpenBrackets:
                Session.StepBrushSize(-1);
                break;
            case Key.OemCloseBrackets:
                Session.StepBrushSize(1);
                break;
            case Key.S:
                Session.Brush = CutoutBrush.Off;
                break;
            case Key.E:
                Session.Brush = CutoutBrush.Erase;
                break;
            case Key.K or Key.B:
                Session.Brush = CutoutBrush.Keep;
                break;
            case Key.I:
                Session.IsPickingColor = !Session.IsPickingColor; // the pick switches to the colour key
                break;
            case Key.O:
                Session.ShowOriginal = !Session.ShowOriginal;
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    // MARK: - Closing

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (Session.IsApplying) e.Cancel = true; // finishes in a moment, then closes
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        Session.PropertyChanged -= SessionChanged;
        _preview.Detach();
        Session.Dispose();
    }
}

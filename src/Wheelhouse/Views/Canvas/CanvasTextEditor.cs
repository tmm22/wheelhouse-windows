using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Wheelhouse.Controls;
using Wheelhouse.Core;
using Wheelhouse.Editor;
using Wheelhouse.Shell;
using WpfTextAlignment = System.Windows.TextAlignment;

namespace Wheelhouse.Views.Canvas;

/// The text box laid over a text element while it is edited in place (the Mac's CanvasTextView).
/// It sits exactly on the element, scaled with the zoom and turned with the element, in the
/// element's font, size, weight, colour and alignment; the canvas skips drawing the element
/// meanwhile. Every keystroke goes into the design through the session. Escape, Ctrl+Enter and
/// moving focus elsewhere finish editing and keep the text, as on the Mac.
///
/// Lines are spaced and placed where Core's TextLayout puts them (<see cref="TextLayout.LineSpacing"/>):
/// WPF gives every line the same fixed height and puts its baseline at that height × the font's
/// baseline ÷ its line spacing, while Core Text puts all extra height above the baseline, so the
/// box is shifted by the difference. Text that only fits on the canvas with a fallback font
/// (emoji, other scripts) can still sit a little differently while editing.
///
/// What WPF's text box can't show, and why (these appear again when editing ends):
/// • Letter spacing: no WPF text element (TextBox, RichTextBox, TextBlock, FlowDocument) has a
///   tracking or character-spacing setting. TextEffects can move glyphs on a RichTextBox, but only
///   where they're drawn: the caret, selection, hit testing and line wrapping ignore them, so the
///   caret would sit between the wrong letters. Doing it properly means a text editor of our own
///   (caret, selection, IME, Narrator's text pattern), which would put typing at risk.
/// • Outlines: the text box can only fill glyphs, not stroke them.
/// • Text effects and gradients: the text is shown in its text colour (a gradient's first colour).
/// • Curves: curved text is typed straight on natural-width lines centred on the element
///   (<see cref="CanvasTextSession.EditorFrame"/>), as on the Mac.
/// • All caps: shown as typed so the caret matches the characters (the Mac's editor does the same).
sealed class CanvasTextEditor
{
    readonly CanvasView _owner;
    readonly Panel _layer;
    bool _closing;

    public CanvasTextEditor(CanvasView owner, CanvasTextSession session, Panel layer)
    {
        _owner = owner;
        _layer = layer;
        Session = session;
        Box = new TextBox
        {
            AcceptsReturn = true,
            AcceptsTab = false,
            TextWrapping = TextWrapping.Wrap,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            MinWidth = 0,
            MinHeight = 0,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            Template = (ControlTemplate)owner.FindResource("BareTextBox"),
            FocusVisualStyle = null,
            RenderTransformOrigin = new Point(0, 0),
            Text = session.Text,
        };
        TextOptions.SetTextFormattingMode(Box, TextFormattingMode.Ideal);
        AutomationProperties.SetName(Box, "Text being edited");
        AutomationProperties.SetHelpText(Box, "Press Escape or Ctrl+Enter to finish editing.");
        Box.TextChanged += (_, _) =>
        {
            if (!_closing) Session.SetText(Box.Text);
        };
        Box.PreviewKeyDown += PreviewKeyDown;
        Box.LostKeyboardFocus += LostFocus;
        session.CommitRequested += (_, _) =>
        {
            if (!_closing) Session.SetText(Box.Text);
        };
        System.Windows.Controls.Canvas.SetLeft(Box, 0);
        System.Windows.Controls.Canvas.SetTop(Box, 0);
        layer.Children.Add(Box);
        Sync();
    }

    public CanvasTextSession Session { get; }

    public TextBox Box { get; }

    /// Places and styles the box from the element and the viewport (after any change to either).
    public void Sync()
    {
        if (_closing || Session.Element is not { } element || Session.Content is not { } content || Session.EditorFrame is not { } box) return;
        var viewport = _owner.Controller.Viewport;
        // Curved text is typed straight, centred on the element (it curves again when editing ends).
        double width = Math.Max(1, box.Width), height = Math.Max(1, box.Height);
        // The box can grow below the element if WPF wraps the text a little differently.
        Box.Width = width;
        Box.MinHeight = height;
        var typeface = FontResolver.Typeface(content);
        var family = FontFamilies.For(typeface.FamilyName);
        if (!Equals(Box.FontFamily, family)) Box.FontFamily = family;
        var (advance, firstBaseline) = TextLayout.LineSpacing(content);
        double lineHeight = Math.Max(1, advance);
        double wpfBaseline = family.LineSpacing > 0 ? lineHeight * family.Baseline / family.LineSpacing : lineHeight * 0.8;

        var center = viewport.ToView(new PointD(box.MidX, box.MidY));
        var matrix = Matrix.Identity;
        matrix.Translate(-width / 2, -height / 2 + (firstBaseline - wpfBaseline));
        matrix.Scale(viewport.Zoom, viewport.Zoom);
        matrix.Rotate(element.Rotation);
        matrix.Translate(center.X, center.Y);
        Box.RenderTransform = new MatrixTransform(matrix);
        Box.Opacity = Math.Clamp(element.Opacity, 0.2, 1);

        Box.FontWeight = FontWeight.FromOpenTypeWeight(FontResolver.CssWeight(typeface));
        Box.FontStyle = FontResolver.IsItalic(typeface) ? FontStyles.Italic : FontStyles.Normal;
        Box.FontStretch = FontStretch.FromOpenTypeStretch(Math.Clamp(typeface.FontWidth, 1, 9));
        Box.FontSize = Math.Max(1, content.FontSize);
        var c = content.Color;
        Box.Foreground = new SolidColorBrush(Color.FromArgb(Byte(c.Alpha), Byte(c.Red), Byte(c.Green), Byte(c.Blue)));
        Box.TextAlignment = content.Alignment switch
        {
            Core.TextAlignment.Center => WpfTextAlignment.Center,
            Core.TextAlignment.Right => WpfTextAlignment.Right,
            Core.TextAlignment.Justified => WpfTextAlignment.Justify,
            _ => WpfTextAlignment.Left,
        };
        TextBlock.SetLineStackingStrategy(Box, LineStackingStrategy.BlockLineHeight);
        TextBlock.SetLineHeight(Box, lineHeight);
        var decorations = new TextDecorationCollection();
        if (content.Underline) decorations.Add(TextDecorations.Underline);
        if (content.Strikethrough) decorations.Add(TextDecorations.Strikethrough);
        Box.TextDecorations = decorations;
        var accent = _owner.Theme.Accent;
        Box.CaretBrush = new SolidColorBrush(Color.FromArgb(accent.Alpha, accent.Red, accent.Green, accent.Blue));
        Box.SelectionBrush = Box.CaretBrush;
        Box.SelectionOpacity = 0.35;
    }

    static byte Byte(double component) => (byte)RGBAColor.Byte(component);

    /// Gives the box keyboard focus now, or as soon as it is in the visual tree.
    public void FocusWhenReady(bool selectAll = false)
    {
        if (_closing) return;
        if (Box.IsLoaded && Box.Focus())
        {
            if (selectAll) Box.SelectAll();
            return;
        }
        void Loaded(object sender, RoutedEventArgs e)
        {
            Box.Loaded -= Loaded;
            if (_closing) return;
            Box.Focus();
            if (selectAll) Box.SelectAll();
        }
        Box.Loaded += Loaded;
    }

    void PreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool finish = e.Key == Key.Escape || (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
        if (finish)
        {
            e.Handled = true;
            Session.Finish();
            return;
        }
        if (TextFormattingCommand(e) is { } command)
        {
            e.Handled = true;
            command.Execute(null, Box);
        }
    }

    /// The Text menu command <paramref name="e"/> is the shortcut for, if any. The text box would
    /// otherwise keep Ctrl+B, Ctrl+I and Ctrl+U for itself (and do nothing with them in plain text).
    /// Ctrl+Alt shortcuts don't match while typing (<see cref="TypingSafeKeyGesture"/>): they are
    /// AltGr characters on many keyboards.
    RoutedUICommand? TextFormattingCommand(KeyEventArgs e)
    {
        foreach (var command in EditorCommands.TextFormatting)
        {
            foreach (var gesture in command.InputGestures.OfType<KeyGesture>())
            {
                if (gesture.Matches(Box, e)) return command.CanExecute(null, Box) ? command : null;
            }
        }
        return null;
    }

    /// Focus moving elsewhere finishes editing, except when the window is merely deactivated or
    /// the text box's own context menu (Cut, Copy, Paste) opened.
    void LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_closing || e.NewFocus is not DependencyObject next) return;
        if (IsWithinBox(next)) return;
        Session.Finish();
    }

    bool IsWithinBox(DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = Parent(current))
        {
            if (ReferenceEquals(current, Box)) return true;
            if (current is ContextMenu menu && ReferenceEquals(menu.PlacementTarget, Box)) return true;
        }
        return false;
    }

    static DependencyObject? Parent(DependencyObject element) =>
        (element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : null)
        ?? LogicalTreeHelper.GetParent(element);

    /// Removes the box (editing has ended).
    public void Close()
    {
        if (_closing) return;
        _closing = true;
        Box.LostKeyboardFocus -= LostFocus;
        _layer.Children.Remove(Box);
    }
}

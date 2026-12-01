using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Wheelhouse.Controls;

/// Builds the inside of the panels' buttons: an icon (a Segoe Fluent Icons character or a vector
/// icon) and/or a title.
static class IconContent
{
    public static UIElement? Create(string? glyph, Geometry? icon, string? title, double iconSize = 16)
    {
        UIElement? image = null;
        if (icon is not null)
        {
            var path = new Path { Data = icon, Width = iconSize, Height = iconSize, Stretch = Stretch.Uniform, SnapsToDevicePixels = true };
            path.SetBinding(Shape.FillProperty, new Binding { Path = new PropertyPath(TextElement.ForegroundProperty), RelativeSource = RelativeSource.Self });
            image = path;
        }
        else if (!string.IsNullOrEmpty(glyph))
        {
            image = new GlyphText { Text = glyph, FontSize = iconSize, HorizontalAlignment = HorizontalAlignment.Center };
        }
        if (string.IsNullOrEmpty(title)) return image;
        var label = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        if (image is null) return label;
        if (image is FrameworkElement element) element.Margin = new Thickness(0, 0, 8, 0);
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(image);
        panel.Children.Add(label);
        return panel;
    }
}

/// An icon character from Segoe Fluent Icons. Narrator skips it: the control around it carries the
/// name, and the character itself would be read as an unknown symbol.
public class GlyphText : TextBlock
{
    public GlyphText()
    {
        SetResourceReference(FontFamilyProperty, "IconFont");
        VerticalAlignment = VerticalAlignment.Center;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new HiddenPeer(this);

    sealed class HiddenPeer(TextBlock owner) : TextBlockAutomationPeer(owner)
    {
        protected override bool IsControlElementCore() => false;
        protected override bool IsContentElementCore() => false;
    }
}

/// Square icon-only button with a tooltip and a Narrator name (the Mac's IconButton). At least
/// 36 × 36 pixels, so it is easy to hit.
public class IconButton : Button
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(IconButton), new PropertyMetadata(null, (d, _) => ((IconButton)d).UpdateContent()));

    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(Geometry), typeof(IconButton), new PropertyMetadata(null, (d, _) => ((IconButton)d).UpdateContent()));

    public static readonly DependencyProperty HelpProperty = DependencyProperty.Register(
        nameof(Help), typeof(string), typeof(IconButton), new PropertyMetadata(null, (d, e) => ((IconButton)d).UpdateHelp((string?)e.NewValue)));

    public static readonly DependencyProperty IconSizeProperty = DependencyProperty.Register(
        nameof(IconSize), typeof(double), typeof(IconButton), new PropertyMetadata(16.0, (d, _) => ((IconButton)d).UpdateContent()));

    public IconButton()
    {
        SetResourceReference(StyleProperty, typeof(Button));
        MinWidth = 36;
        MinHeight = 36;
        Padding = new Thickness(6);
        ToolTipService.SetShowOnDisabled(this, true);
    }

    /// Icon character from Segoe Fluent Icons.
    public string? Glyph
    {
        get => (string?)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    /// Vector icon (used instead of <see cref="Glyph"/> when set).
    public Geometry? Icon
    {
        get => (Geometry?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    /// What the button does: its tooltip and Narrator name ("Align left").
    public string? Help
    {
        get => (string?)GetValue(HelpProperty);
        set => SetValue(HelpProperty, value);
    }

    public double IconSize
    {
        get => (double)GetValue(IconSizeProperty);
        set => SetValue(IconSizeProperty, value);
    }

    void UpdateContent() => Content = IconContent.Create(Glyph, Icon, null, IconSize);

    void UpdateHelp(string? help)
    {
        ToolTip = help;
        AutomationProperties.SetName(this, help ?? "");
    }
}

/// Large, clearly labelled button with an icon, as wide as its panel (the Mac's ToolButton).
public class ToolButton : Button
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(ToolButton), new PropertyMetadata(null, (d, _) => ((ToolButton)d).UpdateContent()));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(ToolButton), new PropertyMetadata(null, (d, _) => ((ToolButton)d).UpdateContent()));

    public static readonly DependencyProperty IsAccentProperty = DependencyProperty.Register(
        nameof(IsAccent), typeof(bool), typeof(ToolButton), new PropertyMetadata(false, (d, _) => ((ToolButton)d).UpdateStyle()));

    public ToolButton()
    {
        UpdateStyle();
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Center;
        MinHeight = 40;
        ToolTipService.SetShowOnDisabled(this, true);
    }

    public string? Glyph
    {
        get => (string?)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public string? Title
    {
        get => (string?)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// Uses the accent colour (the Mac's prominent buttons).
    public bool IsAccent
    {
        get => (bool)GetValue(IsAccentProperty);
        set => SetValue(IsAccentProperty, value);
    }

    void UpdateStyle()
    {
        if (IsAccent) SetResourceReference(StyleProperty, "AccentButtonStyle");
        else SetResourceReference(StyleProperty, typeof(Button));
    }

    void UpdateContent()
    {
        Content = IconContent.Create(Glyph, null, Title);
        AutomationProperties.SetName(this, Title ?? "");
    }
}

/// An on/off or one-of-several button (Bold, Align left, Dashed…). Its checked state always comes
/// from its binding — clicking runs <see cref="ButtonBase.Command"/> and the model decides — so
/// it can never disagree with the selection. Narrator's Toggle action runs the command too.
public class ChoiceToggle : ToggleButton
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(ChoiceToggle), new PropertyMetadata(null, (d, _) => ((ChoiceToggle)d).UpdateContent()));

    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon), typeof(Geometry), typeof(ChoiceToggle), new PropertyMetadata(null, (d, _) => ((ChoiceToggle)d).UpdateContent()));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(ChoiceToggle), new PropertyMetadata(null, (d, _) => ((ChoiceToggle)d).UpdateContent()));

    public static readonly DependencyProperty HelpProperty = DependencyProperty.Register(
        nameof(Help), typeof(string), typeof(ChoiceToggle), new PropertyMetadata(null, (d, e) => ((ChoiceToggle)d).UpdateHelp((string?)e.NewValue)));

    public ChoiceToggle()
    {
        SetResourceReference(StyleProperty, typeof(ToggleButton));
        MinWidth = 36;
        MinHeight = 36;
        Padding = new Thickness(6);
        ToolTipService.SetShowOnDisabled(this, true);
    }

    public string? Glyph
    {
        get => (string?)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public Geometry? Icon
    {
        get => (Geometry?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    /// Text shown on the button ("Solid"); icon-only buttons leave it empty.
    public string? Title
    {
        get => (string?)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// Tooltip and Narrator name ("Bold").
    public string? Help
    {
        get => (string?)GetValue(HelpProperty);
        set => SetValue(HelpProperty, value);
    }

    /// The state comes from the binding, never from the click itself.
    protected override void OnToggle() { }

    protected override AutomationPeer OnCreateAutomationPeer() => new ChoiceTogglePeer(this);

    void UpdateContent()
    {
        Content = IconContent.Create(Glyph, Icon, Title);
        if (Help is null) AutomationProperties.SetName(this, Title ?? "");
    }

    void UpdateHelp(string? help)
    {
        ToolTip = help;
        AutomationProperties.SetName(this, help ?? Title ?? "");
    }

    /// Narrator's Toggle runs the button's command, like a click.
    sealed class ChoiceTogglePeer(ChoiceToggle owner) : ToggleButtonAutomationPeer(owner), IToggleProvider
    {
        void IToggleProvider.Toggle()
        {
            if (!IsEnabled()) throw new ElementNotEnabledException();
            owner.OnClick();
        }

        ToggleState IToggleProvider.ToggleState => owner.IsChecked switch
        {
            true => ToggleState.On,
            false => ToggleState.Off,
            _ => ToggleState.Indeterminate,
        };
    }
}

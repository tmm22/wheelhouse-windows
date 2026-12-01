using System.Collections;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Wheelhouse.Core;
using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Controls;

/// Settings that colour controls pick up from the panel they are in (inherited down the tree).
public static class ColorPicking
{
    /// Brand colours, the design's palette and recent colours for swatches and the colour picker.
    public static readonly DependencyProperty SourcesProperty = DependencyProperty.RegisterAttached(
        "Sources", typeof(ColorSources), typeof(ColorPicking), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

    public static ColorSources? GetSources(DependencyObject element) => (ColorSources?)element.GetValue(SourcesProperty);
    public static void SetSources(DependencyObject element, ColorSources? value) => element.SetValue(SourcesProperty, value);

    /// Which side of its button the colour picker opens on (Left in the inspector, Right in the sidebar).
    public static readonly DependencyProperty PlacementProperty = DependencyProperty.RegisterAttached(
        "Placement", typeof(PlacementMode), typeof(ColorPicking), new FrameworkPropertyMetadata(PlacementMode.Left, FrameworkPropertyMetadataOptions.Inherits));

    public static PlacementMode GetPlacement(DependencyObject element) => (PlacementMode)element.GetValue(PlacementProperty);
    public static void SetPlacement(DependencyObject element, PlacementMode value) => element.SetValue(PlacementProperty, value);
}

/// A round colour swatch button (the Mac's SwatchButton), 32 × 32 pixels to hit. Narrator reads
/// "Colour #4E88CA, brand blue"; the tooltip shows the hex code.
public class SwatchButton : Button
{
    public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(
        nameof(Color), typeof(RGBAColor), typeof(SwatchButton), new PropertyMetadata(RGBAColor.Black, (d, _) => ((SwatchButton)d).Update()));

    public static readonly DependencyProperty IsCurrentProperty = DependencyProperty.Register(
        nameof(IsCurrent), typeof(bool), typeof(SwatchButton), new PropertyMetadata(false, (d, _) => ((SwatchButton)d).Update()));

    public static readonly DependencyProperty SwatchSizeProperty = DependencyProperty.Register(
        nameof(SwatchSize), typeof(double), typeof(SwatchButton), new PropertyMetadata(22.0, (d, _) => ((SwatchButton)d).Update()));

    readonly Ellipse _checker = new();
    readonly Ellipse _fill = new();
    readonly Ellipse _ring = new() { StrokeThickness = 2.5, Margin = new Thickness(-4) };
    readonly Grid _visual = new();

    public SwatchButton()
    {
        SetResourceReference(StyleProperty, typeof(Button));
        Background = Brushes.Transparent;
        BorderBrush = Brushes.Transparent;
        Padding = new Thickness(5);
        MinWidth = 32;
        MinHeight = 32;
        _checker.Fill = Checkerboard.CreateBrush(4);
        _fill.SetResourceReference(Shape.StrokeProperty, "ControlStrongStrokeColorDefaultBrush");
        _fill.StrokeThickness = 1;
        _ring.SetResourceReference(Shape.StrokeProperty, "AccentFillColorDefaultBrush");
        _visual.Children.Add(_checker);
        _visual.Children.Add(_fill);
        _visual.Children.Add(_ring);
        Content = _visual;
        Update();
    }

    public RGBAColor Color
    {
        get => (RGBAColor)GetValue(ColorProperty);
        set => SetValue(ColorProperty, value);
    }

    /// Shows a ring: this is the colour currently in use.
    public bool IsCurrent
    {
        get => (bool)GetValue(IsCurrentProperty);
        set => SetValue(IsCurrentProperty, value);
    }

    public double SwatchSize
    {
        get => (double)GetValue(SwatchSizeProperty);
        set => SetValue(SwatchSizeProperty, value);
    }

    /// Shows the swatch circle as the button's content.
    internal void ShowSwatch()
    {
        ContentTemplate = null;
        Content = _visual;
    }

    void Update()
    {
        var color = Color;
        foreach (var ellipse in new[] { _checker, _fill, _ring })
        {
            ellipse.Width = SwatchSize;
            ellipse.Height = SwatchSize;
        }
        _ring.Width = SwatchSize + 8;
        _ring.Height = SwatchSize + 8;
        _fill.Fill = ColorBridge.Brush(color);
        _checker.Visibility = color.Alpha < 1 ? Visibility.Visible : Visibility.Collapsed;
        _ring.Visibility = IsCurrent ? Visibility.Visible : Visibility.Collapsed;
        ToolTip = ColorText.HexWithAlpha(color);
        AutomationProperties.SetName(this, ColorText.AccessibleName(color));
        AutomationProperties.SetItemStatus(this, IsCurrent ? "current colour" : "");
    }
}

/// What a swatch's context menu offers besides "Copy #HEX".
public enum SwatchMenu { None, Pin, Remove }

/// A wrapping row of swatches (the Mac's SwatchStrip and swatch grids). Tab enters the row once;
/// the arrow keys move between swatches; Enter or Space applies one.
public class SwatchStrip : ItemsControl
{
    public static readonly DependencyProperty ColorsProperty = DependencyProperty.Register(
        nameof(Colors), typeof(IEnumerable), typeof(SwatchStrip), new PropertyMetadata(null, (d, e) => ((SwatchStrip)d).ShowColors((IEnumerable?)e.NewValue)));

    public static readonly DependencyProperty SelectedProperty = DependencyProperty.Register(
        nameof(Selected), typeof(RGBAColor?), typeof(SwatchStrip), new PropertyMetadata(null, (d, _) => ((SwatchStrip)d).UpdateSelection()));

    public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(
        nameof(Command), typeof(ICommand), typeof(SwatchStrip));

    public static readonly DependencyProperty MenuProperty = DependencyProperty.Register(
        nameof(Menu), typeof(SwatchMenu), typeof(SwatchStrip), new PropertyMetadata(SwatchMenu.None));

    public static readonly DependencyProperty MenuCommandProperty = DependencyProperty.Register(
        nameof(MenuCommand), typeof(ICommand), typeof(SwatchStrip));

    public static readonly DependencyProperty SwatchSizeProperty = DependencyProperty.Register(
        nameof(SwatchSize), typeof(double), typeof(SwatchStrip), new PropertyMetadata(22.0));

    public SwatchStrip()
    {
        Focusable = false;
        var panel = new FrameworkElementFactory(typeof(WrapPanel));
        ItemsPanel = new ItemsPanelTemplate(panel);
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Once);
        KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.Cycle);
    }

    /// The colours to show (RGBAColor items).
    public IEnumerable? Colors
    {
        get => (IEnumerable?)GetValue(ColorsProperty);
        set => SetValue(ColorsProperty, value);
    }

    /// The colour in use (its swatch gets a ring).
    public RGBAColor? Selected
    {
        get => (RGBAColor?)GetValue(SelectedProperty);
        set => SetValue(SelectedProperty, value);
    }

    /// Run with the clicked colour.
    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public SwatchMenu Menu
    {
        get => (SwatchMenu)GetValue(MenuProperty);
        set => SetValue(MenuProperty, value);
    }

    /// Run with the colour by the context menu's Pin or Remove item.
    public ICommand? MenuCommand
    {
        get => (ICommand?)GetValue(MenuCommandProperty);
        set => SetValue(MenuCommandProperty, value);
    }

    public double SwatchSize
    {
        get => (double)GetValue(SwatchSizeProperty);
        set => SetValue(SwatchSizeProperty, value);
    }

    /// Raised with the clicked colour (as well as running <see cref="Command"/>).
    public event Action<RGBAColor>? ColorPicked;

    /// Replaces the swatches only when the colours really changed (the lists are rebuilt after
    /// every edit), so keyboard focus stays on the swatch it was on.
    void ShowColors(IEnumerable? colors)
    {
        if (colors is not null && ItemsSource is { } current && current.Cast<object>().SequenceEqual(colors.Cast<object>())) return;
        ItemsSource = colors;
    }

    protected override bool IsItemItsOwnContainerOverride(object item) => item is SwatchButton;

    protected override DependencyObject GetContainerForItemOverride() => new SwatchButton();

    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        base.PrepareContainerForItemOverride(element, item);
        if (element is not SwatchButton button || item is not RGBAColor color) return;
        button.ShowSwatch(); // the base class put the colour value itself in as content
        button.Color = color;
        button.SwatchSize = SwatchSize;
        button.IsCurrent = Selected is { } selected && selected.WithAlpha(1).SwatchKey == color.WithAlpha(1).SwatchKey;
        button.Click -= SwatchClicked;
        button.Click += SwatchClicked;
        button.ContextMenu = BuildMenu(color);
    }

    void SwatchClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not SwatchButton button) return;
        var color = button.Color;
        if (Command is { } command && command.CanExecute(color)) command.Execute(color);
        ColorPicked?.Invoke(color);
    }

    ContextMenu BuildMenu(RGBAColor color)
    {
        var menu = new ContextMenu();
        var hex = ColorText.Hex(color);
        var copy = new MenuItem { Header = $"Copy {hex}" };
        copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(hex);
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                // The clipboard is busy; nothing to copy into this time.
            }
        };
        menu.Items.Add(copy);
        if (Menu != SwatchMenu.None)
        {
            var item = new MenuItem { Header = Menu == SwatchMenu.Pin ? "Pin to Design Palette" : "Remove from Design Palette" };
            item.Click += (_, _) => MenuCommand?.Execute(color);
            menu.Items.Add(item);
        }
        return menu;
    }

    void UpdateSelection()
    {
        foreach (var item in Items)
        {
            if (ItemContainerGenerator.ContainerFromItem(item) is SwatchButton button && item is RGBAColor color)
            {
                button.IsCurrent = Selected is { } selected && selected.WithAlpha(1).SwatchKey == color.WithAlpha(1).SwatchKey;
            }
        }
    }
}

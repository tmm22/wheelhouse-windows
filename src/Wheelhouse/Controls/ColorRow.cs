using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Wheelhouse.Core;
using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Controls;

/// A labelled colour control with one-click brand swatches (the Mac's ColorRow): the label, the
/// hex code (type a new one and press Enter), a colour well that opens the colour picker, and
/// the brand colours and neutrals underneath.
public class ColorRow : UserControl
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(ColorRow), new PropertyMetadata("", (d, _) => ((ColorRow)d).UpdateLabels()));

    public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(
        nameof(Color), typeof(RGBAColor), typeof(ColorRow),
        new FrameworkPropertyMetadata(RGBAColor.Black, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((ColorRow)d).ShowColor())
        {
            DefaultUpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
        });

    public static readonly DependencyProperty AllowsOpacityProperty = DependencyProperty.Register(
        nameof(AllowsOpacity), typeof(bool), typeof(ColorRow), new PropertyMetadata(true, (d, _) => ((ColorRow)d).ShowColor()));

    public static readonly DependencyProperty ShowsSwatchesProperty = DependencyProperty.Register(
        nameof(ShowsSwatches), typeof(bool), typeof(ColorRow), new PropertyMetadata(true, (d, e) =>
            ((ColorRow)d)._strip.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed));

    readonly TextBlock _label = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBox _hex = new() { Width = 96, MinHeight = 36, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 6, 0) };
    readonly ColorWell _well = new();
    readonly SwatchStrip _strip = new() { Margin = new Thickness(-5, 4, 0, 0) };
    ColorSources? _sources;
    bool _hexDirty;
    bool _showing;
    bool _changedWhileTyping;

    public ColorRow()
    {
        IsTabStop = false;
        Focusable = false;
        _hex.SetResourceReference(StyleProperty, typeof(TextBox));
        _hex.FontFamily = new System.Windows.Media.FontFamily("Consolas, Segoe UI");
        _hex.TextChanged += (_, _) => { if (!_showing) _hexDirty = true; };
        _hex.PreviewKeyDown += HexKeyDown;
        _hex.LostKeyboardFocus += (_, _) =>
        {
            // Typing about a colour that has since changed (another element selected) is dropped.
            if (_changedWhileTyping)
            {
                _hexDirty = false;
                ShowColor();
            }
            else
            {
                CommitHex();
            }
        };
        _hex.GotKeyboardFocus += (_, _) => _hex.SelectAll();
        _well.SetBinding(ColorWell.ColorProperty, new Binding(nameof(Color)) { Source = this, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        _well.SetBinding(ColorWell.AllowsOpacityProperty, new Binding(nameof(AllowsOpacity)) { Source = this });
        _strip.ColorPicked += PickSwatch;
        AutomationProperties.SetName(_strip, "Brand colours");

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(_label);
        Grid.SetColumn(_hex, 1);
        top.Children.Add(_hex);
        Grid.SetColumn(_well, 2);
        top.Children.Add(_well);

        var stack = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
        stack.Children.Add(top);
        stack.Children.Add(_strip);
        Content = stack;
        Loaded += (_, _) => UpdateSwatches();
        UpdateLabels();
        ShowColor();
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public RGBAColor Color
    {
        get => (RGBAColor)GetValue(ColorProperty);
        set => SetValue(ColorProperty, value);
    }

    /// Whether the picker offers opacity (backgrounds are always opaque).
    public bool AllowsOpacity
    {
        get => (bool)GetValue(AllowsOpacityProperty);
        set => SetValue(AllowsOpacityProperty, value);
    }

    /// Shows the brand swatches under the row.
    public bool ShowsSwatches
    {
        get => (bool)GetValue(ShowsSwatchesProperty);
        set => SetValue(ShowsSwatchesProperty, value);
    }

    /// Opens the colour picker (for keyboard shortcuts and voice commands).
    public void OpenPicker() => _well.OpenPicker();

    /// Swatches keep the current colour's opacity (fully transparent colours become opaque), as on the Mac.
    void PickSwatch(RGBAColor swatch)
    {
        var alpha = AllowsOpacity ? (Color.Alpha == 0 ? 1 : Color.Alpha) : 1;
        SetCurrentValue(ColorProperty, swatch.WithAlpha(alpha));
    }

    void UpdateSwatches()
    {
        if (ColorPicking.GetSources(this) is not { } sources) return;
        _strip.Colors = sources.SwatchStrip;
        if (_sources is not null) _sources.PropertyChanged -= SourcesChanged;
        _sources = sources;
        sources.PropertyChanged += SourcesChanged;
        Unloaded -= Detach;
        Unloaded += Detach;
    }

    void SourcesChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ColorSources.SwatchStrip) && sender is ColorSources sources) _strip.Colors = sources.SwatchStrip;
    }

    void Detach(object sender, RoutedEventArgs e)
    {
        // The inherited sources are already gone when Unloaded fires, so use the ones subscribed to.
        if (_sources is not null) _sources.PropertyChanged -= SourcesChanged;
        _sources = null;
    }

    void ShowColor()
    {
        _strip.Selected = Color;
        if (_hexDirty)
        {
            _changedWhileTyping = true;
            return;
        }
        _changedWhileTyping = false;
        _showing = true;
        _hex.Text = AllowsOpacity ? ColorText.HexWithAlpha(Color) : ColorText.Hex(Color);
        _showing = false;
    }

    void UpdateLabels()
    {
        _label.Text = Label;
        _well.Title = Label;
        AutomationProperties.SetName(_hex, $"{Label} hex code");
    }

    void HexKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                CommitHex();
                _hex.SelectAll();
                e.Handled = true;
                break;
            case Key.Escape when _hexDirty:
                _hexDirty = false;
                ShowColor();
                e.Handled = true;
                break;
        }
    }

    void CommitHex()
    {
        if (!_hexDirty) return;
        _hexDirty = false;
        if (ColorText.ParseHex(_hex.Text, Color.Alpha) is { } color)
        {
            SetCurrentValue(ColorProperty, AllowsOpacity ? color : color.WithAlpha(1));
        }
        else
        {
            System.Media.SystemSounds.Beep.Play();
        }
        ShowColor();
    }
}

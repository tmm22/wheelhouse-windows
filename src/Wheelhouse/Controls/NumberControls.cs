using System.Media;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Controls;

/// A text box holding a number. Enter (or leaving the field) commits what was typed, Esc puts back
/// the current value, Up/Down step by <see cref="Step"/> (Shift: ten steps). Typed values are read
/// forgivingly (see <see cref="NumberDisplay.Parse"/>) and kept within <see cref="Minimum"/>…<see cref="Maximum"/>.
/// While the user is typing, changes from elsewhere don't overwrite the text.
public class NumberBox : TextBox
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(NumberBox),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((NumberBox)d).ValueChanged())
        {
            DefaultUpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
        });

    public static readonly DependencyProperty DisplayProperty = DependencyProperty.Register(
        nameof(Display), typeof(NumberDisplay), typeof(NumberBox), new PropertyMetadata(NumberDisplay.Number, (d, _) => ((NumberBox)d).ShowValue()));

    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(NumberBox), new PropertyMetadata(-1_000_000.0));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(NumberBox), new PropertyMetadata(1_000_000.0));

    public static readonly DependencyProperty StepProperty = DependencyProperty.Register(
        nameof(Step), typeof(double), typeof(NumberBox), new PropertyMetadata(1.0));

    public static readonly DependencyProperty ShowsSuffixProperty = DependencyProperty.Register(
        nameof(ShowsSuffix), typeof(bool), typeof(NumberBox), new PropertyMetadata(false, (d, _) => ((NumberBox)d).ShowValue()));

    bool _showing;
    bool _dirty;
    bool _changedWhileTyping;

    public NumberBox()
    {
        SetResourceReference(StyleProperty, typeof(TextBox));
        TextAlignment = TextAlignment.Right;
        MinWidth = 64;
        MinHeight = 36;
        VerticalContentAlignment = VerticalAlignment.Center;
        ShowValue();
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// Decimals, suffix, scale and unit used to show and read the number.
    public NumberDisplay Display
    {
        get => (NumberDisplay)GetValue(DisplayProperty);
        set => SetValue(DisplayProperty, value);
    }

    public double Minimum
    {
        get => (double)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    /// How much Up/Down (and the ± buttons) change the value.
    public double Step
    {
        get => (double)GetValue(StepProperty);
        set => SetValue(StepProperty, value);
    }

    /// Shows the suffix inside the box ("85%") rather than beside it.
    public bool ShowsSuffix
    {
        get => (bool)GetValue(ShowsSuffixProperty);
        set => SetValue(ShowsSuffixProperty, value);
    }

    /// Steps the value up (+1) or down (-1) and commits it straight away.
    public void StepBy(int direction, bool large)
    {
        var current = _dirty ? Display.Parse(Text) ?? Value : Value;
        Commit(NumberDisplay.Stepped(current, Step, direction, large));
        if (IsKeyboardFocused) SelectAll();
    }

    /// Commits typed text. Returns false (after a beep) if it isn't a number.
    public bool CommitText()
    {
        if (!_dirty) return true;
        if (Display.Parse(Text) is not { } value)
        {
            SystemSounds.Beep.Play();
            ShowValue();
            return false;
        }
        Commit(value);
        return true;
    }

    /// Puts the current value back, dropping what was typed.
    public void Revert() => ShowValue();

    void Commit(double value)
    {
        double clamped = Math.Clamp(value, Math.Min(Minimum, Maximum), Math.Max(Minimum, Maximum));
        SetCurrentValue(ValueProperty, clamped);
        ShowValue();
    }

    void ValueChanged()
    {
        if (!_dirty) ShowValue();
        else _changedWhileTyping = true;
    }

    void ShowValue()
    {
        _showing = true;
        Text = ShowsSuffix ? Display.FormatWithSuffix(Value) : Display.Format(Value);
        _showing = false;
        _dirty = false;
        _changedWhileTyping = false;
    }

    protected override void OnTextChanged(TextChangedEventArgs e)
    {
        base.OnTextChanged(e);
        if (!_showing) _dirty = true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        switch (e.Key)
        {
            case Key.Enter:
                CommitText();
                SelectAll();
                e.Handled = true;
                break;
            case Key.Escape when _dirty:
                Revert();
                SelectAll();
                e.Handled = true;
                break;
            case Key.Up:
                StepBy(+1, shift);
                e.Handled = true;
                break;
            case Key.Down:
                StepBy(-1, shift);
                e.Handled = true;
                break;
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        // Tabbing in selects the number so it can simply be typed over.
        if (e.KeyboardDevice.IsKeyDown(Key.Tab) || Mouse.LeftButton != MouseButtonState.Pressed) SelectAll();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        // If the value changed while this was being typed (another element was selected, or
        // Undo), the typing was about something else: drop it rather than apply it there.
        if (_changedWhileTyping) Revert();
        else CommitText();
    }
}

/// A labelled number field with − and + buttons (the Mac's NumberField with its stepper). The
/// buttons are full-size targets, so values can be changed without typing or dragging.
public class NumberField : UserControl
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(NumberField), new PropertyMetadata("", (d, _) => ((NumberField)d).UpdateLabels()));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(NumberField),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault) { DefaultUpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });

    public static readonly DependencyProperty DisplayProperty = DependencyProperty.Register(
        nameof(Display), typeof(NumberDisplay), typeof(NumberField), new PropertyMetadata(NumberDisplay.Number, (d, _) => ((NumberField)d).UpdateLabels()));

    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(NumberField), new PropertyMetadata(-1_000_000.0));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(NumberField), new PropertyMetadata(1_000_000.0));

    public static readonly DependencyProperty StepProperty = DependencyProperty.Register(
        nameof(Step), typeof(double), typeof(NumberField), new PropertyMetadata(1.0, (d, _) => ((NumberField)d).UpdateLabels()));

    public static readonly DependencyProperty SpokenLabelProperty = DependencyProperty.Register(
        nameof(SpokenLabel), typeof(string), typeof(NumberField), new PropertyMetadata(null, (d, _) => ((NumberField)d).UpdateLabels()));

    public static readonly DependencyProperty LabelWidthProperty = DependencyProperty.Register(
        nameof(LabelWidth), typeof(double), typeof(NumberField), new PropertyMetadata(double.NaN, (d, e) => ((NumberField)d)._label.Width = (double)e.NewValue));

    readonly TextBlock _label = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    readonly NumberBox _box = new();
    readonly TextBlock _suffix = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
    readonly IconButton _decrease = new() { Glyph = PanelGlyphs.Remove, Margin = new Thickness(6, 0, 0, 0), IconSize = 14 };
    readonly IconButton _increase = new() { Glyph = PanelGlyphs.Add, Margin = new Thickness(4, 0, 0, 0), IconSize = 14 };

    public NumberField()
    {
        IsTabStop = false;
        Focusable = false;
        _suffix.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        Bind(NumberBox.ValueProperty, nameof(Value), BindingMode.TwoWay);
        Bind(NumberBox.DisplayProperty, nameof(Display));
        Bind(NumberBox.MinimumProperty, nameof(Minimum));
        Bind(NumberBox.MaximumProperty, nameof(Maximum));
        Bind(NumberBox.StepProperty, nameof(Step));
        _decrease.Click += (_, _) => _box.StepBy(-1, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        _increase.Click += (_, _) => _box.StepBy(+1, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        // The ± buttons duplicate Up/Down in the box, so keyboard users skip them.
        _decrease.IsTabStop = false;
        _increase.IsTabStop = false;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Add(grid, _label, 0);
        Add(grid, _box, 1);
        Add(grid, _suffix, 2);
        Add(grid, _decrease, 3);
        Add(grid, _increase, 4);
        Content = grid;
        Margin = new Thickness(0, 2, 0, 2);
        UpdateLabels();
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public NumberDisplay Display
    {
        get => (NumberDisplay)GetValue(DisplayProperty);
        set => SetValue(DisplayProperty, value);
    }

    public double Minimum
    {
        get => (double)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public double Step
    {
        get => (double)GetValue(StepProperty);
        set => SetValue(StepProperty, value);
    }

    /// What Narrator and voice control call the field when the visible label is an abbreviation
    /// ("Width" for "W"). Defaults to <see cref="Label"/>.
    public string? SpokenLabel
    {
        get => (string?)GetValue(SpokenLabelProperty);
        set => SetValue(SpokenLabelProperty, value);
    }

    /// Width of the label column, so fields stacked in a section line up.
    public double LabelWidth
    {
        get => (double)GetValue(LabelWidthProperty);
        set => SetValue(LabelWidthProperty, value);
    }

    void Bind(DependencyProperty target, string source, BindingMode mode = BindingMode.OneWay) =>
        _box.SetBinding(target, new Binding(source) { Source = this, Mode = mode, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });

    static void Add(Grid grid, UIElement child, int column)
    {
        Grid.SetColumn(child, column);
        grid.Children.Add(child);
    }

    void UpdateLabels()
    {
        _label.Text = Label;
        _label.Visibility = string.IsNullOrEmpty(Label) ? Visibility.Collapsed : Visibility.Visible;
        _suffix.Text = Display.Suffix;
        _suffix.Visibility = Display.Suffix.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var unit = Display.Unit is { } u ? $", in {Wheelhouse.Core.MeasurementUnitExtensions.Label(u).ToLowerInvariant()}" : "";
        var spoken = string.IsNullOrEmpty(SpokenLabel) ? Label : SpokenLabel;
        AutomationProperties.SetName(_box, spoken);
        AutomationProperties.SetHelpText(_box, $"Up and Down arrows change it by {NumberDisplay.Number.Format(Step)}{unit}");
        _decrease.Help = $"Decrease {spoken}";
        _increase.Help = $"Increase {spoken}";
    }
}

/// A slider with its value in an editable box beside the label (the Mac's ValueSlider, whose
/// readout can be typed into here). Clicking the track jumps to that point; the arrow keys step.
public class ValueSlider : UserControl
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(ValueSlider), new PropertyMetadata("", (d, _) => ((ValueSlider)d).UpdateLabels()));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(ValueSlider),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((ValueSlider)d).SyncSlider())
        {
            DefaultUpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
        });

    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(ValueSlider), new PropertyMetadata(0.0, (d, _) => ((ValueSlider)d).SyncSlider()));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(ValueSlider), new PropertyMetadata(1.0, (d, _) => ((ValueSlider)d).SyncSlider()));

    public static readonly DependencyProperty StepProperty = DependencyProperty.Register(
        nameof(Step), typeof(double), typeof(ValueSlider), new PropertyMetadata(0.0, (d, _) => ((ValueSlider)d).SyncSlider()));

    public static readonly DependencyProperty DisplayProperty = DependencyProperty.Register(
        nameof(Display), typeof(NumberDisplay), typeof(ValueSlider), new PropertyMetadata(NumberDisplay.Number, (d, _) => ((ValueSlider)d).UpdateLabels()));

    readonly TextBlock _label = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly NumberBox _readout = new() { ShowsSuffix = true, Width = 84, MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Right };
    readonly Slider _slider = new() { IsMoveToPointEnabled = true, Margin = new Thickness(0, 4, 0, 0), MinHeight = 32 };
    bool _syncing;

    public ValueSlider()
    {
        IsTabStop = false;
        Focusable = false;
        _slider.SetResourceReference(StyleProperty, typeof(Slider));
        _readout.SetBinding(NumberBox.ValueProperty, new Binding(nameof(Value)) { Source = this, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        _readout.SetBinding(NumberBox.DisplayProperty, new Binding(nameof(Display)) { Source = this });
        _readout.SetBinding(NumberBox.MinimumProperty, new Binding(nameof(Minimum)) { Source = this });
        _readout.SetBinding(NumberBox.MaximumProperty, new Binding(nameof(Maximum)) { Source = this });
        _slider.ValueChanged += SliderMoved;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(_label);
        Grid.SetColumn(_readout, 1);
        grid.Children.Add(_readout);
        Grid.SetRow(_slider, 1);
        Grid.SetColumnSpan(_slider, 2);
        grid.Children.Add(_slider);
        Content = grid;
        Margin = new Thickness(0, 4, 0, 4);
        SyncSlider();
        UpdateLabels();
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double Minimum
    {
        get => (double)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    /// Snap interval (0 = continuous, like most of the Mac's sliders).
    public double Step
    {
        get => (double)GetValue(StepProperty);
        set => SetValue(StepProperty, value);
    }

    public NumberDisplay Display
    {
        get => (NumberDisplay)GetValue(DisplayProperty);
        set => SetValue(DisplayProperty, value);
    }

    /// Copies the value and range to the slider without reporting it as a change by the user
    /// (a shrinking range clamps the slider, which must not edit the design).
    void SyncSlider()
    {
        _syncing = true;
        try
        {
            double min = Minimum, max = Math.Max(Minimum, Maximum);
            _slider.Minimum = min;
            _slider.Maximum = max;
            double range = max - min;
            _slider.SmallChange = Step > 0 ? Step : range / 100;
            _slider.LargeChange = Step > 0 ? Math.Max(Step, range / 10) : range / 10;
            _slider.TickFrequency = Step > 0 ? Step : range / 100;
            _slider.IsSnapToTickEnabled = Step > 0;
            _readout.Step = _slider.SmallChange; // Up/Down in the box move as far as the arrow keys on the slider
            _slider.Value = Math.Clamp(Value, min, max);
            AutomationProperties.SetItemStatus(_slider, Display.FormatWithSuffix(Value));
        }
        finally
        {
            _syncing = false;
        }
    }

    void SliderMoved(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing) return;
        SetCurrentValue(ValueProperty, e.NewValue);
    }

    void UpdateLabels()
    {
        _label.Text = Label;
        AutomationProperties.SetName(_slider, Label);
        AutomationProperties.SetName(_readout, $"{Label} value");
        AutomationProperties.SetItemStatus(_slider, Display.FormatWithSuffix(Value));
    }
}

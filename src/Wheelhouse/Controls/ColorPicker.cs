using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Wheelhouse.Core;
using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Controls;

/// The colour picker's square: saturation left to right, brightness bottom to top, for the current
/// hue. Click or drag to choose; with the keyboard, Left/Right change saturation and Up/Down
/// brightness by 1% (Shift: 10%).
public sealed class SaturationValueArea : FrameworkElement
{
    public static readonly DependencyProperty HueProperty = DependencyProperty.Register(
        nameof(Hue), typeof(double), typeof(SaturationValueArea), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SaturationProperty = DependencyProperty.Register(
        nameof(Saturation), typeof(double), typeof(SaturationValueArea), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BrightnessProperty = DependencyProperty.Register(
        nameof(Brightness), typeof(double), typeof(SaturationValueArea), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    static readonly Brush WhiteToClear = Frozen(new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0));
    static readonly Brush ClearToBlack = Frozen(new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90));

    public SaturationValueArea()
    {
        Focusable = true;
        Cursor = Cursors.Cross;
        SetResourceReference(FocusVisualStyleProperty, "DefaultControlFocusVisualStyle");
        AutomationProperties.SetName(this, "Saturation and brightness");
        AutomationProperties.SetHelpText(this, "Left and Right change saturation, Up and Down change brightness");
    }

    public double Hue { get => (double)GetValue(HueProperty); set => SetValue(HueProperty, value); }
    public double Saturation { get => (double)GetValue(SaturationProperty); set => SetValue(SaturationProperty, value); }
    public double Brightness { get => (double)GetValue(BrightnessProperty); set => SetValue(BrightnessProperty, value); }

    /// Raised when the user picks a new saturation or brightness.
    public event Action<double, double>? Picked;

    /// "Saturation 64%, brightness 79%".
    public string Description =>
        string.Create(CultureInfo.CurrentCulture, $"Saturation {Math.Round(Saturation * 100)}%, brightness {Math.Round(Brightness * 100)}%");

    static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var rect = new Rect(RenderSize);
        var pure = new HsvColor(Hue, 1, 1).ToRgb().ToMediaColor();
        dc.DrawRoundedRectangle(new SolidColorBrush(pure), null, rect, 6, 6);
        dc.DrawRoundedRectangle(WhiteToClear, null, rect, 6, 6);
        dc.DrawRoundedRectangle(ClearToBlack, null, rect, 6, 6);
        var thumb = new Point(Saturation * rect.Width, (1 - Brightness) * rect.Height);
        dc.DrawEllipse(null, new Pen(Brushes.Black, 3), thumb, 8, 8);
        dc.DrawEllipse(null, new Pen(Brushes.White, 1.5), thumb, 8, 8);
    }

    protected override Size MeasureOverride(Size availableSize) => new(220, 150);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        CaptureMouse();
        PickAt(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured) PickAt(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleaseMouseCapture();
    }

    void PickAt(Point point)
    {
        double s = Math.Clamp(point.X / Math.Max(1, ActualWidth), 0, 1);
        double v = 1 - Math.Clamp(point.Y / Math.Max(1, ActualHeight), 0, 1);
        Pick(s, v);
    }

    void Pick(double s, double v)
    {
        Saturation = Math.Clamp(s, 0, 1);
        Brightness = Math.Clamp(v, 0, 1);
        Picked?.Invoke(Saturation, Brightness);
        (UIElementAutomationPeer.FromElement(this) as AreaPeer)?.RaiseValueChanged(Description);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.1 : 0.01;
        switch (e.Key)
        {
            case Key.Left: Pick(Saturation - step, Brightness); break;
            case Key.Right: Pick(Saturation + step, Brightness); break;
            case Key.Up: Pick(Saturation, Brightness + step); break;
            case Key.Down: Pick(Saturation, Brightness - step); break;
            default: return;
        }
        e.Handled = true;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new AreaPeer(this);

    /// Reports the square to Narrator as a control whose value is its saturation and brightness.
    sealed class AreaPeer(SaturationValueArea owner) : FrameworkElementAutomationPeer(owner), IValueProvider
    {
        string _last = owner.Description;

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Custom;
        protected override string GetLocalizedControlTypeCore() => "colour area";
        protected override bool IsKeyboardFocusableCore() => true;

        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.Value ? this : base.GetPattern(patternInterface);

        public string Value => owner.Description;
        public bool IsReadOnly => true;
        public void SetValue(string value) => throw new InvalidOperationException("Use the arrow keys to change the colour.");

        public void RaiseValueChanged(string value)
        {
            RaisePropertyChangedEvent(ValuePatternIdentifiers.ValueProperty, _last, value);
            _last = value;
        }
    }
}

/// What a <see cref="ColorChannelSlider"/> draws behind its thumb.
public enum ColorChannel { Hue, Opacity }

/// A colour channel slider (hue rainbow or opacity over a checkerboard). Arrow keys step by 1
/// (Shift: 10), Page Up/Down by a tenth, Home/End go to the ends; Narrator sees a normal slider.
public sealed class ColorChannelSlider : FrameworkElement
{
    public static readonly DependencyProperty ChannelProperty = DependencyProperty.Register(
        nameof(Channel), typeof(ColorChannel), typeof(ColorChannelSlider), new FrameworkPropertyMetadata(ColorChannel.Hue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(ColorChannelSlider), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(ColorChannelSlider), new FrameworkPropertyMetadata(360.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BaseColorProperty = DependencyProperty.Register(
        nameof(BaseColor), typeof(Color), typeof(ColorChannelSlider), new FrameworkPropertyMetadata(Colors.Black, FrameworkPropertyMetadataOptions.AffectsRender));

    static readonly Brush Rainbow = CreateRainbow();

    public ColorChannelSlider()
    {
        Focusable = true;
        SetResourceReference(FocusVisualStyleProperty, "DefaultControlFocusVisualStyle");
    }

    public ColorChannel Channel { get => (ColorChannel)GetValue(ChannelProperty); set => SetValue(ChannelProperty, value); }
    /// 0…<see cref="Maximum"/> (degrees of hue, or percent opacity).
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    /// The colour the opacity track fades to.
    public Color BaseColor { get => (Color)GetValue(BaseColorProperty); set => SetValue(BaseColorProperty, value); }

    public event Action<double>? Picked;

    static Brush CreateRainbow()
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        for (int i = 0; i <= 6; i++) brush.GradientStops.Add(new GradientStop(new HsvColor(i * 60, 1, 1).ToRgb().ToMediaColor(), i / 6.0));
        brush.Freeze();
        return brush;
    }

    protected override Size MeasureOverride(Size availableSize) => new(220, 28);

    protected override void OnRender(DrawingContext dc)
    {
        double inset = 10;
        var track = new Rect(inset, 6, Math.Max(0, ActualWidth - inset * 2), Math.Max(0, ActualHeight - 12));
        if (Channel == ColorChannel.Hue)
        {
            dc.DrawRoundedRectangle(Rainbow, null, track, 4, 4);
        }
        else
        {
            dc.DrawRoundedRectangle(Checkerboard.CreateBrush(4), null, track, 4, 4);
            var fade = new LinearGradientBrush(Color.FromArgb(0, BaseColor.R, BaseColor.G, BaseColor.B),
                                               Color.FromArgb(255, BaseColor.R, BaseColor.G, BaseColor.B), 0);
            dc.DrawRoundedRectangle(fade, null, track, 4, 4);
        }
        double x = track.Left + track.Width * Math.Clamp(Value / Math.Max(Maximum, 1e-9), 0, 1);
        var center = new Point(x, ActualHeight / 2);
        dc.DrawEllipse(Brushes.White, new Pen(Brushes.Black, 1.5), center, 9, 9);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        CaptureMouse();
        PickAt(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured) PickAt(e.GetPosition(this).X);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleaseMouseCapture();
    }

    void PickAt(double x)
    {
        double inset = 10;
        double fraction = Math.Clamp((x - inset) / Math.Max(1, ActualWidth - inset * 2), 0, 1);
        Pick(fraction * Maximum);
    }

    internal void Pick(double value)
    {
        double old = Value;
        Value = Math.Clamp(value, 0, Maximum);
        Picked?.Invoke(Value);
        (UIElementAutomationPeer.FromElement(this) as ChannelPeer)?.RaiseValueChanged(old, Value);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        double small = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        switch (e.Key)
        {
            case Key.Left or Key.Down: Pick(Value - small); break;
            case Key.Right or Key.Up: Pick(Value + small); break;
            case Key.PageDown: Pick(Value - Maximum / 10); break;
            case Key.PageUp: Pick(Value + Maximum / 10); break;
            case Key.Home: Pick(0); break;
            case Key.End: Pick(Maximum); break;
            default: return;
        }
        e.Handled = true;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ChannelPeer(this);

    sealed class ChannelPeer(ColorChannelSlider owner) : FrameworkElementAutomationPeer(owner), IRangeValueProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
        protected override bool IsKeyboardFocusableCore() => true;

        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.RangeValue ? this : base.GetPattern(patternInterface);

        public double Value => owner.Value;
        public double Minimum => 0;
        public double Maximum => owner.Maximum;
        public double SmallChange => 1;
        public double LargeChange => owner.Maximum / 10;
        public bool IsReadOnly => !owner.IsEnabled;
        public void SetValue(double value) => owner.Pick(value);

        public void RaiseValueChanged(double old, double value) =>
            RaisePropertyChangedEvent(RangeValuePatternIdentifiers.ValueProperty, old, value);
    }
}

/// The colour picker (Windows has none built in that matches the Mac's colour panel): a
/// saturation/brightness square, hue and opacity sliders, a hex code, "Pick colour from screen"
/// (the Mac panel's magnifier; shortcut I), the brand colours, the design's palette and recent
/// colours, and a button to pin the colour to the design's palette. Every part works from the
/// keyboard; changes apply as they are made.
public sealed class ColorPickerPanel : UserControl
{
    readonly SaturationValueArea _area = new() { Margin = new Thickness(0, 8, 0, 8) };
    readonly ColorChannelSlider _hue = new() { Channel = ColorChannel.Hue, Maximum = 360 };
    readonly ColorChannelSlider _alpha = new() { Channel = ColorChannel.Opacity, Maximum = 100 };
    readonly TextBox _hex = new() { Width = 110, MinHeight = 36, VerticalContentAlignment = VerticalAlignment.Center };
    readonly Border _before = new() { Width = 28, Height = 28, CornerRadius = new CornerRadius(6, 0, 0, 6) };
    readonly Border _after = new() { Width = 28, Height = 28, CornerRadius = new CornerRadius(0, 6, 6, 0) };
    readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel _swatches = new();
    readonly Button _pin = new() { Margin = new Thickness(0, 0, 8, 0), MinHeight = 36 };
    readonly Button _done = new() { Content = "Done", MinHeight = 36, MinWidth = 80 };
    readonly Button _sample = new() { MinHeight = 40, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
    readonly bool _allowsOpacity;
    readonly ColorSources? _sources;
    HsvColor _hsv;
    RGBAColor _color;
    bool _hexDirty;
    bool _showingHex;

    public ColorPickerPanel(string title, RGBAColor color, bool allowsOpacity, ColorSources? sources)
    {
        _allowsOpacity = allowsOpacity;
        _sources = sources;
        Original = color;
        _color = color;
        _hsv = HsvColor.FromRgb(color);
        _title.Text = title;
        Width = 260;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        AutomationProperties.SetName(this, $"{title} picker");

        _hue.Picked += h => SetHsv(_hsv.WithHue(h));
        _area.Picked += (s, v) => SetHsv(_hsv.WithSaturationValue(s, v));
        _alpha.Picked += a => SetHsv(_hsv.WithAlpha(a / 100));
        AutomationProperties.SetName(_hue, "Hue");
        AutomationProperties.SetName(_alpha, "Opacity");
        AutomationProperties.SetName(_hex, "Hex code");
        _hex.SetResourceReference(StyleProperty, typeof(TextBox));
        _hex.TextChanged += (_, _) => { if (!_showingHex) _hexDirty = true; };
        _hex.PreviewKeyDown += HexKeyDown;
        _hex.LostKeyboardFocus += (_, _) => CommitHex();
        _hex.GotKeyboardFocus += (_, _) => _hex.SelectAll();
        _pin.SetResourceReference(StyleProperty, typeof(Button));
        _done.SetResourceReference(StyleProperty, "AccentButtonStyle");
        _pin.Click += (_, _) =>
        {
            _done.Focus(); // the button is about to disable itself
            _sources?.AddToPalette(_color);
            UpdatePin();
        };
        _done.Click += (_, _) => Close?.Invoke();
        _sample.SetResourceReference(StyleProperty, typeof(Button));
        var sampleLabel = new StackPanel { Orientation = Orientation.Horizontal };
        sampleLabel.Children.Add(new GlyphText { Text = Wheelhouse.Views.Cutout.StudioGlyphs.Pick, FontSize = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
        sampleLabel.Children.Add(new AccessText { Text = "_Pick colour from screen", VerticalAlignment = VerticalAlignment.Center });
        _sample.Content = sampleLabel;
        _sample.ToolTip = "Pick a colour from anywhere on the screen (I). Arrow keys move the pointer by one pixel, Enter picks.";
        AutomationProperties.SetName(_sample, "Pick colour from screen");
        AutomationProperties.SetHelpText(_sample, "Shortcut I. Then move the pointer or use the arrow keys, and click or press Enter to pick. Esc cancels.");
        _sample.Click += (_, _) => _ = SampleScreenAsync();
        _before.Background = ColorBridge.Brush(color);
        var original = new Button
        {
            Content = Layered(_before),
            Padding = new Thickness(0),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            MinWidth = 36,
            MinHeight = 36,
            ToolTip = "Original colour (click to go back to it)",
        };
        original.SetResourceReference(StyleProperty, typeof(Button));
        AutomationProperties.SetName(original, $"Go back to the original colour, {ColorText.AccessibleName(color)}");
        original.Click += (_, _) => Pick(Original);

        var header = new DockPanel { LastChildFill = true };
        var close = new IconButton { Glyph = PanelGlyphs.Close, Help = "Close", IconSize = 12 };
        close.Click += (_, _) => Close?.Invoke();
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(_title);

        var preview = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        preview.Children.Add(original);
        preview.Children.Add(Layered(_after));
        var hexRow = new DockPanel { Margin = new Thickness(0, 8, 0, 4) };
        DockPanel.SetDock(preview, Dock.Left);
        hexRow.Children.Add(preview);
        var hexLabel = new TextBlock { Text = "Hex", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) };
        DockPanel.SetDock(hexLabel, Dock.Left);
        hexRow.Children.Add(hexLabel);
        hexRow.Children.Add(_hex);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        if (_sources is not null) buttons.Children.Add(_pin);
        buttons.Children.Add(_done);

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(_area);
        stack.Children.Add(Labelled("Hue", _hue));
        if (allowsOpacity) stack.Children.Add(Labelled("Opacity", _alpha));
        stack.Children.Add(hexRow);
        stack.Children.Add(_sample);
        stack.Children.Add(_swatches);
        stack.Children.Add(buttons);
        Content = stack;
        BuildSwatches();
        Show();
    }

    /// The colour when the picker opened.
    public RGBAColor Original { get; }

    public RGBAColor Color => _color;

    /// Raised for every change, so the design updates live.
    public event Action<RGBAColor>? ColorChanged;

    /// Raised by Done, Close and Esc.
    public event Action? Close;

    /// Raised with true while "Pick colour from screen" is running (the picker must stay open while
    /// another window has the focus) and false once it has finished.
    public event Action<bool>? SamplingChanged;

    /// "Pick colour from screen": lets the user pick any pixel on screen and applies it.
    public async Task SampleScreenAsync()
    {
        SamplingChanged?.Invoke(true);
        try
        {
            if (await ScreenColorSampler.PickAsync() is { } picked) Pick(_allowsOpacity ? picked.WithAlpha(_color.Alpha == 0 ? 1 : _color.Alpha) : picked);
        }
        finally
        {
            SamplingChanged?.Invoke(false);
            _sample.Focus();
        }
    }

    /// Puts keyboard focus on the square.
    public void FocusFirst() => _area.Focus();

    /// Shows a colour changed elsewhere (undo, another control) without reporting it back.
    public void ShowExternal(RGBAColor color)
    {
        if (color == _color) return;
        _color = color;
        _hsv = HsvColor.FromRgb(color, _hsv.Hue);
        Show();
    }

    static FrameworkElement Layered(Border swatch)
    {
        var grid = new Grid();
        grid.Children.Add(new Border { CornerRadius = swatch.CornerRadius, Background = Checkerboard.CreateBrush(4), Width = swatch.Width, Height = swatch.Height });
        grid.Children.Add(swatch);
        return grid;
    }

    static FrameworkElement Labelled(string label, FrameworkElement control)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
        var text = new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 2) };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        panel.Children.Add(text);
        panel.Children.Add(control);
        return panel;
    }

    void BuildSwatches()
    {
        _swatches.Children.Clear();
        if (_sources is null) return;
        void Section(string title, IReadOnlyList<RGBAColor> colors)
        {
            if (colors.Count == 0) return;
            var label = new TextBlock { Text = title, Margin = new Thickness(0, 8, 0, 2) };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            var strip = new SwatchStrip { Colors = colors, Selected = _color };
            AutomationProperties.SetName(strip, title);
            strip.ColorPicked += c => Pick(_allowsOpacity ? c.WithAlpha(_color.Alpha == 0 ? 1 : _color.Alpha) : c.WithAlpha(1));
            _swatches.Children.Add(label);
            _swatches.Children.Add(strip);
        }
        Section("Brand colours", _sources.SwatchStrip);
        Section("This design", _sources.DocumentPalette);
        Section("Recent", _sources.Recent);
    }

    void Pick(RGBAColor color)
    {
        _hsv = HsvColor.FromRgb(color, _hsv.Hue);
        Apply(color);
    }

    void SetHsv(HsvColor hsv)
    {
        _hsv = hsv;
        var color = hsv.ToRgb();
        Apply(_allowsOpacity ? color : color.WithAlpha(1));
    }

    void Apply(RGBAColor color)
    {
        _color = color;
        Show();
        ColorChanged?.Invoke(color);
    }

    /// Updates every part from the current colour.
    void Show()
    {
        _area.Hue = _hsv.Hue;
        _area.Saturation = _hsv.Saturation;
        _area.Brightness = _hsv.Value;
        _hue.Value = _hsv.Hue;
        _alpha.Value = Math.Round(_color.Alpha * 100);
        _alpha.BaseColor = _color.WithAlpha(1).ToMediaColor();
        if (!_hexDirty)
        {
            _showingHex = true;
            _hex.Text = _allowsOpacity ? ColorText.HexWithAlpha(_color) : ColorText.Hex(_color);
            _showingHex = false;
        }
        _after.Background = ColorBridge.Brush(_color);
        AutomationProperties.SetItemStatus(_hex, ColorText.AccessibleName(_color));
        foreach (var strip in _swatches.Children.OfType<SwatchStrip>()) strip.Selected = _color;
        UpdatePin();
    }

    void UpdatePin()
    {
        if (_sources is null) return;
        bool pinned = _sources.IsInPalette(_color);
        _pin.Content = pinned ? "In Design Palette" : "Add to Design Palette";
        _pin.IsEnabled = !pinned;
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
                Show();
                e.Handled = true;
                break;
        }
    }

    void CommitHex()
    {
        if (!_hexDirty) return;
        _hexDirty = false;
        if (ColorText.ParseHex(_hex.Text, _color.Alpha) is { } color)
        {
            Pick(_allowsOpacity ? color : color.WithAlpha(1));
        }
        else
        {
            System.Media.SystemSounds.Beep.Play();
            Show();
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        // Esc first undoes typing in the hex box (its own handler); otherwise it closes the picker.
        if (e.Key == Key.Escape && !e.Handled && !(_hexDirty && _hex.IsKeyboardFocused))
        {
            Close?.Invoke();
            e.Handled = true;
        }
        // I (the usual eyedropper key) picks from the screen, except while typing a hex code.
        else if (e.Key == Key.I && Keyboard.Modifiers == ModifierKeys.None && !_hex.IsKeyboardFocusWithin && !e.Handled)
        {
            _ = SampleScreenAsync();
            e.Handled = true;
        }
    }
}

/// A button showing a colour; clicking it opens the colour picker beside it (the Mac's
/// ColorPicker well). Changes apply as they are made; the picked colour joins Recent.
public class ColorWell : Button
{
    public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(
        nameof(Color), typeof(RGBAColor), typeof(ColorWell),
        new FrameworkPropertyMetadata(RGBAColor.Black, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((ColorWell)d).ColorChangedExternally()));

    public static readonly DependencyProperty AllowsOpacityProperty = DependencyProperty.Register(
        nameof(AllowsOpacity), typeof(bool), typeof(ColorWell), new PropertyMetadata(true));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(ColorWell), new PropertyMetadata("Colour", (d, _) => ((ColorWell)d).UpdateName()));

    readonly Border _swatch = new() { Width = 40, Height = 24, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1) };
    Popup? _popup;
    ColorPickerPanel? _panel;
    bool _applying;

    public ColorWell()
    {
        SetResourceReference(StyleProperty, typeof(Button));
        MinHeight = 36;
        MinWidth = 56;
        Padding = new Thickness(6);
        _swatch.SetResourceReference(Border.BorderBrushProperty, "ControlStrongStrokeColorDefaultBrush");
        var layered = new Grid();
        layered.Children.Add(new Border { Width = 40, Height = 24, CornerRadius = new CornerRadius(4), Background = Checkerboard.CreateBrush(4) });
        layered.Children.Add(_swatch);
        Content = layered;
        AutomationProperties.SetHelpText(this, "Opens the colour picker");
        Update();
    }

    public RGBAColor Color
    {
        get => (RGBAColor)GetValue(ColorProperty);
        set => SetValue(ColorProperty, value);
    }

    public bool AllowsOpacity
    {
        get => (bool)GetValue(AllowsOpacityProperty);
        set => SetValue(AllowsOpacityProperty, value);
    }

    /// What the colour is for ("Text colour"); names the button and the picker.
    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public bool IsPickerOpen => _popup?.IsOpen == true;

    /// The open picker, or null (the automated walkthrough looks at it).
    internal ColorPickerPanel? OpenPanel => _panel;

    /// Closes the picker if it is open (as Done does).
    public void ClosePicker()
    {
        if (_popup is { } popup) popup.IsOpen = false;
    }

    protected override void OnClick()
    {
        base.OnClick();
        OpenPicker();
    }

    /// Opens the picker next to the button and moves the keyboard into it.
    public void OpenPicker()
    {
        if (IsPickerOpen) return;
        var sources = ColorPicking.GetSources(this);
        _panel = new ColorPickerPanel(Title, Color, AllowsOpacity, sources);
        _panel.ColorChanged += color =>
        {
            _applying = true;
            try
            {
                SetCurrentValue(ColorProperty, color);
            }
            finally
            {
                _applying = false;
            }
        };
        _panel.Close += () => { if (_popup is not null) _popup.IsOpen = false; };
        _panel.SamplingChanged += sampling =>
        {
            if (_popup is not { } popup) return;
            if (!sampling) Window.GetWindow(this)?.Activate();
            // The screen picker's magnifier takes the focus; the picker stays open meanwhile.
            popup.StaysOpen = sampling;
        };
        var chrome = new Border
        {
            Child = _panel,
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(8),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = 0.25 },
        };
        chrome.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        chrome.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorDefaultBrush");
        chrome.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
        _popup = new Popup
        {
            Child = chrome,
            PlacementTarget = this,
            Placement = ColorPicking.GetPlacement(this),
            StaysOpen = false,
            AllowsTransparency = true,
            Focusable = false,
        };
        _popup.Opened += (_, _) => _panel?.FocusFirst();
        _popup.Closed += PickerClosed;
        _popup.IsOpen = true;
    }

    void PickerClosed(object? sender, EventArgs e)
    {
        if (_panel is { } panel && panel.Color != panel.Original) ColorPicking.GetSources(this)?.NoteUsed(panel.Color);
        _popup = null;
        _panel = null;
        Focus();
    }

    void ColorChangedExternally()
    {
        Update();
        if (!_applying) _panel?.ShowExternal(Color);
    }

    void Update()
    {
        _swatch.Background = ColorBridge.Brush(Color);
        UpdateName();
    }

    void UpdateName()
    {
        AutomationProperties.SetName(this, $"{Title}: {ColorText.AccessibleName(Color)}");
        ToolTip = $"{Title}: {ColorText.HexWithAlpha(Color)}";
    }
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Controls;

/// Shows the current font in its own typeface; opens a searchable list of installed fonts, each
/// shown in its own typeface, with recent fonts first (the Mac's FontPickerButton and FontList).
///
/// Keyboard: type to search, Down moves into the list, Enter picks, Esc closes. The list is
/// virtualised, so hundreds of fonts open instantly.
public class FontPickerButton : Button
{
    public static readonly DependencyProperty FamilyProperty = DependencyProperty.Register(
        nameof(Family), typeof(string), typeof(FontPickerButton), new PropertyMetadata("", (d, _) => ((FontPickerButton)d).UpdateFace()));

    public static readonly DependencyProperty FaceWeightProperty = DependencyProperty.Register(
        nameof(FaceWeight), typeof(int), typeof(FontPickerButton), new PropertyMetadata(400, (d, _) => ((FontPickerButton)d).UpdateFace()));

    public static readonly DependencyProperty FaceItalicProperty = DependencyProperty.Register(
        nameof(FaceItalic), typeof(bool), typeof(FontPickerButton), new PropertyMetadata(false, (d, _) => ((FontPickerButton)d).UpdateFace()));

    public static readonly DependencyProperty PickerProperty = DependencyProperty.Register(
        nameof(Picker), typeof(FontPickerViewModel), typeof(FontPickerButton));

    readonly TextBlock _name = new() { FontSize = 15, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    Popup? _popup;
    TextBox? _search;
    ListBox? _list;

    public FontPickerButton()
    {
        SetResourceReference(StyleProperty, typeof(Button));
        HorizontalAlignment = HorizontalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        MinHeight = 40;
        ToolTip = "Choose a font";
        var chevron = new GlyphText { Text = PanelGlyphs.ChevronDown, FontSize = 12, Margin = new Thickness(8, 0, 0, 0) };
        chevron.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var dock = new DockPanel();
        DockPanel.SetDock(chevron, Dock.Right);
        dock.Children.Add(chevron);
        dock.Children.Add(_name);
        Content = dock;
        AutomationProperties.SetHelpText(this, "Opens the list of fonts");
    }

    public string Family
    {
        get => (string)GetValue(FamilyProperty);
        set => SetValue(FamilyProperty, value);
    }

    /// CSS weight of the face in use (the button shows the family in that weight).
    public int FaceWeight
    {
        get => (int)GetValue(FaceWeightProperty);
        set => SetValue(FaceWeightProperty, value);
    }

    public bool FaceItalic
    {
        get => (bool)GetValue(FaceItalicProperty);
        set => SetValue(FaceItalicProperty, value);
    }

    /// The list's search, rows and pick action.
    public FontPickerViewModel? Picker
    {
        get => (FontPickerViewModel?)GetValue(PickerProperty);
        set => SetValue(PickerProperty, value);
    }

    void UpdateFace()
    {
        _name.Text = Family;
        bool symbol = Family.Length > 0 && FontFamilies.IsSymbolFont(Family);
        if (Family.Length > 0 && !symbol) _name.FontFamily = FontFamilies.For(Family);
        else _name.ClearValue(TextBlock.FontFamilyProperty);
        _name.FontWeight = FontWeight.FromOpenTypeWeight(Math.Clamp(FaceWeight, 1, 999));
        _name.FontStyle = FaceItalic ? FontStyles.Italic : FontStyles.Normal;
    }

    protected override void OnClick()
    {
        base.OnClick();
        Open();
    }

    /// Opens the font list beside the button with the keyboard in the search field.
    public void Open()
    {
        if (_popup?.IsOpen == true || Picker is not { } picker) return;
        picker.Reset(Family);

        _search = new TextBox { MinHeight = 36, Margin = new Thickness(0, 0, 0, 8) };
        _search.SetResourceReference(StyleProperty, typeof(TextBox));
        _search.SetBinding(TextBox.TextProperty, new Binding(nameof(FontPickerViewModel.SearchText)) { Source = picker, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        AutomationProperties.SetName(_search, "Search fonts");
        _search.PreviewKeyDown += SearchKeyDown;

        _list = new ListBox
        {
            Height = 400,
            ItemTemplate = TryFindResource("FontRowTemplate") as DataTemplate,
            ItemContainerStyle = TryFindResource("FontRowContainerStyle") as Style,
            SelectionMode = SelectionMode.Single,
        };
        _list.SetResourceReference(StyleProperty, typeof(ListBox));
        _list.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(FontPickerViewModel.Rows)) { Source = picker });
        VirtualizingPanel.SetIsVirtualizing(_list, true);
        VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        TextSearch.SetTextPath(_list, nameof(FontListRow.Text));
        AutomationProperties.SetName(_list, "Fonts");
        _list.PreviewKeyDown += ListKeyDown;
        _list.PreviewMouseLeftButtonUp += ListClicked;

        var searchLabel = new TextBlock { Text = "Search fonts", Margin = new Thickness(0, 0, 0, 4) };
        searchLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var stack = new StackPanel { Width = 300 };
        stack.Children.Add(searchLabel);
        stack.Children.Add(_search);
        stack.Children.Add(_list);
        KeyboardNavigation.SetTabNavigation(stack, KeyboardNavigationMode.Cycle);

        var chrome = new Border
        {
            Child = stack,
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(8),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = 0.25 },
        };
        chrome.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        chrome.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorDefaultBrush");
        chrome.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
        chrome.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            Close();
            e.Handled = true;
        };

        _popup = new Popup
        {
            Child = chrome,
            PlacementTarget = this,
            Placement = PlacementMode.Left,
            StaysOpen = false,
            AllowsTransparency = true,
        };
        _popup.Opened += (_, _) =>
        {
            _search?.Focus();
            ScrollToCurrent();
        };
        _popup.Closed += (_, _) =>
        {
            _popup = null;
            _search = null;
            _list = null;
            Focus();
        };
        _popup.IsOpen = true;
    }

    void Close()
    {
        if (_popup is not null) _popup.IsOpen = false;
    }

    void ScrollToCurrent()
    {
        if (_list is null || Picker is null) return;
        var current = Picker.Rows.LastOrDefault(r => r.IsCurrent);
        if (current is null) return;
        _list.SelectedItem = current;
        _list.ScrollIntoView(current);
    }

    void Pick(FontListRow? row)
    {
        if (row is not { Kind: FontListRowKind.Family } || Picker is not { } picker) return;
        Close();
        picker.Pick(row.Text);
    }

    void SearchKeyDown(object sender, KeyEventArgs e)
    {
        if (_list is null || Picker is null) return;
        switch (e.Key)
        {
            case Key.Down:
                var first = Picker.Rows.FirstOrDefault(r => r.Kind == FontListRowKind.Family);
                if (first is null) return;
                _list.SelectedItem = first;
                _list.ScrollIntoView(first);
                _list.UpdateLayout();
                (_list.ItemContainerGenerator.ContainerFromItem(first) as ListBoxItem)?.Focus();
                e.Handled = true;
                break;
            case Key.Enter:
                // While searching, Enter takes the first result; otherwise the highlighted font.
                Pick(string.IsNullOrWhiteSpace(Picker.SearchText)
                    ? _list.SelectedItem as FontListRow
                    : Picker.Rows.FirstOrDefault(r => r.Kind == FontListRowKind.Family));
                e.Handled = true;
                break;
        }
    }

    void ListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter && e.Key != Key.Space) return;
        Pick(_list?.SelectedItem as FontListRow);
        e.Handled = true;
    }

    void ListClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source) return;
        var item = ItemsControl.ContainerFromElement(_list, source) as ListBoxItem;
        if (item?.DataContext is FontListRow row) Pick(row);
    }
}

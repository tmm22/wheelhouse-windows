using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Wheelhouse.Controls;

/// Turns a toolbar button into a drop-down: clicking it (or pressing Enter, Space or Alt+Down
/// while it has focus) opens its ContextMenu below it, like the Mac toolbar's menu items.
public static class DropDown
{
    public static readonly DependencyProperty OpensMenuProperty = DependencyProperty.RegisterAttached(
        "OpensMenu", typeof(bool), typeof(DropDown), new PropertyMetadata(false, OnOpensMenuChanged));

    public static bool GetOpensMenu(DependencyObject element) => (bool)element.GetValue(OpensMenuProperty);
    public static void SetOpensMenu(DependencyObject element, bool value) => element.SetValue(OpensMenuProperty, value);

    static void OnOpensMenuChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ButtonBase button) return;
        if ((bool)e.NewValue)
        {
            button.Click += Open;
            button.PreviewKeyDown += OpenWithKeyboard;
            AutomationProperties.SetHelpText(button, "Opens a menu");
        }
        else
        {
            button.Click -= Open;
            button.PreviewKeyDown -= OpenWithKeyboard;
        }
    }

    static void OpenWithKeyboard(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.System && e.SystemKey == Key.Down)
        {
            Open(sender, e);
            e.Handled = true;
        }
    }

    static void Open(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.Opened += FocusFirstItem;
        menu.IsOpen = true;
    }

    /// Puts keyboard focus on the first item so the menu can be used straight away with the arrow keys.
    static void FocusFirstItem(object sender, RoutedEventArgs e)
    {
        var menu = (ContextMenu)sender;
        menu.Opened -= FocusFirstItem;
        var first = menu.Items.OfType<object>()
            .Select(item => menu.ItemContainerGenerator.ContainerFromItem(item) as MenuItem ?? item as MenuItem)
            .FirstOrDefault(item => item is { IsEnabled: true });
        first?.Focus();
    }
}

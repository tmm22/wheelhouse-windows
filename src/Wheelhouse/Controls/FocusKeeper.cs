using System.Windows;
using System.Windows.Input;

namespace Wheelhouse.Controls;

/// Keeps keyboard users in place when the control they just used disables or hides itself
/// (Remove Background while it runs, Reset Crop once the crop is reset…). Without this, WPF
/// puts keyboard focus on the window and the user has to find their way back.
public static class FocusKeeper
{
    public static readonly DependencyProperty MovesFocusOnProperty = DependencyProperty.RegisterAttached(
        "MovesFocusOn", typeof(bool), typeof(FocusKeeper), new PropertyMetadata(false, Changed));

    public static bool GetMovesFocusOn(DependencyObject element) => (bool)element.GetValue(MovesFocusOnProperty);
    public static void SetMovesFocusOn(DependencyObject element, bool value) => element.SetValue(MovesFocusOnProperty, value);

    static void Changed(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element) return;
        element.IsEnabledChanged -= Lost;
        element.IsVisibleChanged -= Lost;
        if (e.NewValue is not true) return;
        element.IsEnabledChanged += Lost;
        element.IsVisibleChanged += Lost;
    }

    /// Moves focus to the next control (or the previous one) when this one can't keep it.
    static void Lost(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not UIElement element || e.NewValue is not false || !element.IsKeyboardFocusWithin) return;
        if (!element.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)))
        {
            element.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous));
        }
    }
}

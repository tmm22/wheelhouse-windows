using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace Wheelhouse.Controls;

/// Makes Narrator (and other screen readers) read a TextBlock out whenever its text changes, the
/// Windows counterpart of the Mac's VoiceOver announcements for the status toast.
public static class LiveRegion
{
    public static readonly DependencyProperty AnnouncesChangesProperty = DependencyProperty.RegisterAttached(
        "AnnouncesChanges", typeof(bool), typeof(LiveRegion), new PropertyMetadata(false, OnAnnouncesChangesChanged));

    public static bool GetAnnouncesChanges(DependencyObject element) => (bool)element.GetValue(AnnouncesChangesProperty);
    public static void SetAnnouncesChanges(DependencyObject element, bool value) => element.SetValue(AnnouncesChangesProperty, value);

    static readonly DependencyPropertyDescriptor TextProperty =
        DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));

    static void OnAnnouncesChangesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock text) return;
        if ((bool)e.NewValue)
        {
            AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
            text.Loaded += StartListening;
            text.Unloaded += StopListening;
            if (text.IsLoaded) StartListening(text, EventArgs.Empty);
        }
        else
        {
            text.Loaded -= StartListening;
            text.Unloaded -= StopListening;
            StopListening(text, EventArgs.Empty);
        }
    }

    // DependencyPropertyDescriptor.AddValueChanged keeps the TextBlock (and so its window) alive
    // until it is removed, so only listen while the text is on screen.
    static void StartListening(object sender, EventArgs e)
    {
        if (sender is not TextBlock text) return;
        TextProperty.RemoveValueChanged(text, Announce); // never twice
        TextProperty.AddValueChanged(text, Announce);
    }

    static void StopListening(object sender, EventArgs e)
    {
        if (sender is TextBlock text) TextProperty.RemoveValueChanged(text, Announce);
    }

    static void Announce(object? sender, EventArgs e)
    {
        if (sender is not TextBlock { Text.Length: > 0 } text) return;
        var peer = UIElementAutomationPeer.FromElement(text) ?? UIElementAutomationPeer.CreatePeerForElement(text);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}

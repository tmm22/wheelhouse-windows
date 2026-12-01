using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;

namespace Wheelhouse.Views.Cutout;

/// Asks Narrator (and other screen readers) to read an element out now, as the Mac's VoiceOver
/// announcements do. The windows call it from their own change handlers, which they unhook when
/// they close, so nothing outlives the window.
public static class Narrator
{
    /// Reads out <paramref name="element"/>'s name (or text) politely, after anything being read.
    public static void Announce(UIElement element)
    {
        AutomationProperties.SetLiveSetting(element, AutomationLiveSetting.Polite);
        var peer = UIElementAutomationPeer.FromElement(element) ?? UIElementAutomationPeer.CreatePeerForElement(element);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
}

using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using Wheelhouse.Editor;

namespace Wheelhouse.Shell;

/// Shows the editor's alerts: a plain message box, or, when the alert offers help pages (such as
/// the Microsoft Store page of the HEIF extension), a dialog with a clearly named button for each.
public static class Alerts
{
    public static void Show(Window? owner, EditorAlert alert)
    {
        var links = alert.Links;
        if (links.Count == 0)
        {
            var text = alert.Details is { } details ? $"{alert.Message}\n\n{details}" : alert.Message;
            if (owner is { IsVisible: true }) MessageBox.Show(owner, text, AppIdentity.ProductName, MessageBoxButton.OK, MessageBoxImage.Warning);
            else MessageBox.Show(text, AppIdentity.ProductName, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var answers = links.Select(link => link.Title).Append("OK").ToList();
        int choice = PromptDialog.Ask(owner, AppIdentity.ProductName, alert.Message, alert.Details, answers,
                                      defaultAnswer: 0, cancelAnswer: answers.Count - 1);
        if (choice < links.Count) OpenLink(links[choice].Uri);
    }

    /// Opens a web or Microsoft Store link with the app Windows uses for it.
    public static void OpenLink(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            ErrorLog.Write($"Opening {uri}", e);
            MessageBox.Show($"Windows couldn't open {uri}.\n\nOpen the Microsoft Store and search for the name instead.", AppIdentity.ProductName,
                            MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}

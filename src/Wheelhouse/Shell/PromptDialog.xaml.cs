using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Wheelhouse.Shell;

/// A small modal question with named answers. Returns the index of the chosen answer.
public partial class PromptDialog : Window
{
    int _choice;

    PromptDialog(string title, string message, string? details, IReadOnlyList<string> answers, int defaultAnswer, int cancelAnswer)
    {
        InitializeComponent();
        Title = title;
        MessageText.Text = message;
        DetailsText.Text = details ?? "";
        DetailsText.Visibility = string.IsNullOrEmpty(details) ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(this, message);
        _choice = cancelAnswer;
        for (int i = 0; i < answers.Count; i++)
        {
            int index = i;
            var button = new Button
            {
                // AccessText so "_Save" becomes an access key in every button style (the Fluent
                // accent template doesn't recognise access keys on plain string content).
                Content = new AccessText { Text = answers[i] },
                MinWidth = 110,
                MinHeight = 40,
                Margin = new Thickness(8, 0, 0, 0),
                IsDefault = i == defaultAnswer,
                IsCancel = i == cancelAnswer,
            };
            if (i == defaultAnswer && TryFindResource("AccentButtonStyle") is Style accent) button.Style = accent;
            button.Click += (_, _) =>
            {
                _choice = index;
                DialogResult = true;
            };
            ButtonPanel.Children.Add(button);
        }
    }

    /// Asks a question. <paramref name="cancelAnswer"/> is returned when the dialog is closed with Esc or the close box.
    public static int Ask(Window? owner, string title, string message, string? details, IReadOnlyList<string> answers,
                          int defaultAnswer = 0, int cancelAnswer = -1)
    {
        var dialog = new PromptDialog(title, message, details, answers, defaultAnswer, cancelAnswer < 0 ? answers.Count - 1 : cancelAnswer);
        if (owner is { IsVisible: true }) dialog.Owner = owner;
        else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dialog.ShowDialog();
        return dialog._choice;
    }
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Wheelhouse.Views.Cutout;

namespace Wheelhouse.Shell;

/// A small modal question with named answers. Returns the index of the chosen answer.
public partial class PromptDialog : Window
{
    int _choice;
    Func<string, string?>? _validate;
    int _acceptAnswer = -1;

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
                if (index == _acceptAnswer && !Accepts()) return;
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
        Present(dialog, owner);
        return dialog._choice;
    }

    /// Asks for a line of text, starting from <paramref name="initial"/> (selected). The answer is
    /// accepted only once <paramref name="validate"/> has no complaint (its message is shown under
    /// the box and read out). Returns the text, or null if cancelled.
    public static string? AskText(Window? owner, string title, string message, string? details, string initial, string acceptTitle,
                                  Func<string, string?> validate)
    {
        var dialog = new PromptDialog(title, message, details, [acceptTitle, "Cancel"], 0, 1) { _validate = validate, _acceptAnswer = 0 };
        dialog.AnswerBox.Text = initial;
        dialog.AnswerBox.Visibility = Visibility.Visible;
        AutomationProperties.SetName(dialog.AnswerBox, message);
        dialog.AnswerBox.TextChanged += (_, _) => dialog.ProblemText.Visibility = Visibility.Collapsed;
        dialog.Loaded += (_, _) =>
        {
            dialog.AnswerBox.Focus();
            dialog.AnswerBox.SelectAll();
        };
        Present(dialog, owner);
        return dialog._choice == 0 ? dialog.AnswerBox.Text.Trim() : null;
    }

    static void Present(PromptDialog dialog, Window? owner)
    {
        if (owner is { IsVisible: true }) dialog.Owner = owner;
        else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dialog.ShowDialog();
    }

    /// Checks the typed text; shows (and announces) the problem if there is one.
    bool Accepts()
    {
        if (_validate?.Invoke(AnswerBox.Text) is not { } problem) return true;
        ProblemText.Text = problem;
        ProblemText.Visibility = Visibility.Visible;
        AutomationProperties.SetHelpText(AnswerBox, problem);
        Dispatcher.BeginInvoke(() => Narrator.Announce(ProblemText), DispatcherPriority.Background);
        AnswerBox.Focus();
        AnswerBox.SelectAll();
        return false;
    }
}

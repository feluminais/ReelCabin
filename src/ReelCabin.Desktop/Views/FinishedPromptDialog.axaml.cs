using Avalonia.Controls;
using ReelCabin.Desktop.Controls;

namespace ReelCabin.Desktop.Views;

/// <summary>
/// Asked when a player that reports no progress closes. Closes with true (Yes) or false (No). Closing the window
/// any other way answers nothing, and the app records nothing.
/// </summary>
public partial class FinishedPromptDialog : Window
{
    public FinishedPromptDialog()
        : this("")
    {
    }

    public FinishedPromptDialog(string title)
    {
        InitializeComponent();
        DialogFrame.Apply(this, Title ?? "ReelCabin");
        Question.Text = $"Did you finish {title}?";
        YesButton.Click += (_, _) => Close(true);
        NoButton.Click += (_, _) => Close(false);
    }
}

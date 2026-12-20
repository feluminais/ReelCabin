using Avalonia.Controls;
using ReelCabin.Core.Library;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

public partial class ConfirmUnmatchedDialog : Window
{
    public ConfirmUnmatchedDialog()
    {
        InitializeComponent();
        DialogFrame.Apply(this, Title ?? "ReelCabin");
        CancelButton.Click += (_, _) => Close(null);
        OwnButton.Click += (_, _) => Close(new UnmatchedChoice(false, Remember.IsChecked == true));
        AllButton.Click += (_, _) => Close(new UnmatchedChoice(true, Remember.IsChecked == true));
    }

    public ConfirmUnmatchedDialog(ReviewItem item, int count) : this()
    {
        FileName.Text = item.FileName;
        var name = string.IsNullOrWhiteSpace(item.ParsedTitle) ? Path.GetFileNameWithoutExtension(item.FileName) : item.ParsedTitle;
        Explanation.Text = item.KnownShow is { } show
            ? $"These files will stay in Other files under “{show}”."
            : $"Unmatched files stay in Shows under “{name}”.";
        AllButton.Content = $"All {count} files";
    }
}

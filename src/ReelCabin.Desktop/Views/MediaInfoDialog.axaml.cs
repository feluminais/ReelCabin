using Avalonia.Controls;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

public partial class MediaInfoDialog : Window
{
    public MediaInfoDialog()
    {
        InitializeComponent();
        Title = "Media info";
        DialogFrame.Apply(this, Title);
        CloseButton.Click += (_, _) => Close();
        Opened += (_, _) => CloseButton.Focus();
    }

    public MediaInfoDialog(MediaInfoViewModel model) : this()
    {
        DataContext = model;
    }
}

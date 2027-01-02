using Avalonia.Controls;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>"Not a movie or show" for one video or many. Closes with a <see cref="SetAsideAnswer"/>, or null.</summary>
public partial class SetAsideDialog : Window
{
    public SetAsideDialog()
    {
        InitializeComponent();
        DialogFrame.Apply(this, Title ?? "ReelCabin");
        CancelButton.Click += (_, _) => Close(null);
        GoButton.Click += (_, _) => Close((DataContext as SetAsideViewModel)?.Answer());
    }
}

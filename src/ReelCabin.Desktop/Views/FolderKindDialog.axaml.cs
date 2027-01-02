using Avalonia.Controls;
using ReelCabin.Core.Library;
using ReelCabin.Desktop.Controls;

namespace ReelCabin.Desktop.Views;

/// <summary>Asks what a folder holds that is being added. Closes with a <see cref="FolderContents"/>, or null.</summary>
public partial class FolderKindDialog : Window
{
    public FolderKindDialog()
        : this("")
    {
    }

    public FolderKindDialog(string path)
    {
        InitializeComponent();
        DialogFrame.Apply(this, Title ?? "ReelCabin");
        PathText.Text = path;
        CancelButton.Click += (_, _) => Close(null);
        AddButton.Click += (_, _) => Close(OtherChoice.IsChecked == true ? FolderContents.Other : FolderContents.Titles);
        Opened += (_, _) => TitlesChoice.Focus();
    }
}

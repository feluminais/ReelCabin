using Avalonia.Controls;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>"Folder colour" previews the chosen colour on a copy of the collection tile. Closes with true on Save.</summary>
public partial class CollectionLookDialog : Window
{
    public CollectionLookDialog()
    {
        InitializeComponent();
        DialogFrame.Apply(this, Title ?? "ReelCabin");
    }

    public CollectionLookDialog(CollectionLookViewModel model)
        : this()
    {
        DataContext = model;
        ResetButton.Click += (_, _) => model.Editor.Reset();
        SaveButton.Click += (_, _) => Close(true);
        CancelButton.Click += (_, _) => Close(false);
        Opened += (_, _) => CancelButton.Focus();
    }
}

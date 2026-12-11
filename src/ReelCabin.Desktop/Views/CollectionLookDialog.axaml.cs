using Avalonia.Controls;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>"Folder look": the colour and blur of one collection's tile, tried on a copy of it. Closes with true on Save.</summary>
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

using Avalonia.Controls;
using ReelCabin.Core.Library;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>
/// What choosing a show would do to the files around one, before it happens. Closes with the proposal to apply, or null
/// for Cancel and a closed window.
/// </summary>
public partial class ConfirmFolderMatchDialog : Window
{
    public ConfirmFolderMatchDialog()
        : this(new FolderMatchProposal(0, 0, "", null, "", [new FolderMatchFile(0, "", [], null)], []))
    {
    }

    public ConfirmFolderMatchDialog(FolderMatchProposal proposal)
    {
        InitializeComponent();
        DialogFrame.Apply(this, Title ?? "ReelCabin");
        var model = new ConfirmFolderMatchViewModel(proposal);
        DataContext = model;
        ApplyButton.Click += (_, _) => Close(model.Ticked());
        OwnButton.Click += (_, _) => Close(model.OwnOnly());
        CancelButton.Click += (_, _) => Close(null);
    }
}

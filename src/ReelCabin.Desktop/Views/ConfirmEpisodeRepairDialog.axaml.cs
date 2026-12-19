using Avalonia.Controls;
using ReelCabin.Core.Library;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>
/// What "Check episodes" would change on a show, before it happens. Closes with the dialog's model once the viewer
/// chose to apply, or null for Cancel and a closed window.
/// </summary>
public partial class ConfirmEpisodeRepairDialog : Window
{
    public ConfirmEpisodeRepairDialog()
        : this(new ConfirmEpisodeRepairViewModel(new EpisodeRepairProposal(0, "", [], [], 0)))
    {
    }

    public ConfirmEpisodeRepairDialog(ConfirmEpisodeRepairViewModel model)
    {
        InitializeComponent();
        DialogFrame.Apply(this, Title ?? "ReelCabin");
        DataContext = model;
        ApplyButton.Click += (_, _) => Close(model);
        CancelButton.Click += (_, _) => Close(null);
    }
}

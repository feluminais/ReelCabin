using Avalonia.Controls;
using ReelCabin.Core.Players;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>Result of <see cref="TitleTracksDialog"/>: null when cancelled; <see cref="Tracks"/> is null when reset to default.</summary>
public sealed record TitleTracksDialogResult(PlaybackTracks? Tracks);

public partial class TitleTracksDialog : Window
{
    public TitleTracksDialog()
    {
        InitializeComponent();
        Title = "Set audio & subtitles";
        DialogFrame.Apply(this, Title);
        CancelButton.Click += (_, _) => Close();
        Opened += (_, _) => AudioBox.Focus();
    }

    public TitleTracksDialog(TitleTracksViewModel model) : this()
    {
        DataContext = model;
        ResetButton.Click += (_, _) => model.ResetToDefaults();
        SaveButton.Click += (_, _) => Close(new TitleTracksDialogResult(model.ResultToSave()));
    }
}

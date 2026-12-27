using Avalonia.Controls;
using Avalonia.Layout;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>"Choose poster from collection": a click on a poster makes it the collection's photo.</summary>
public partial class CollectionPosterDialog : Window
{
    public CollectionPosterDialog()
    {
        InitializeComponent();
        DialogFrame.Apply(this, Title ?? "ReelCabin");
    }

    public CollectionPosterDialog(CollectionPosterPickerViewModel picker)
        : this()
    {
        DataContext = picker;
        var posters = picker.Choices.Count;
        var fit = PosterRepeater.FitDialog(this, posters);
        if (Width < MinWidth) Posters.HorizontalAlignment = HorizontalAlignment.Center; // one poster in the narrowest window
        if (posters <= fit) SizeToContent = SizeToContent.Height; // a single row takes its own height

        // As on the grid: a poster scrolled out of the repeater stops loading.
        Posters.ElementClearing += (_, e) => (e.Element as PosterHost)?.Park();
        Posters.ElementPrepared += (_, e) => (e.Element as PosterHost)?.Unpark();
        picker.CloseRequested += Close;
        Closed += (_, _) => picker.CloseRequested -= Close;
        Opened += (_, _) => CancelButton.Focus();
    }
}

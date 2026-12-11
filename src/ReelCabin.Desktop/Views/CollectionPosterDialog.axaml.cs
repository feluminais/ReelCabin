using Avalonia.Controls;
using Avalonia.Layout;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>"Choose poster from collection": a click on a poster makes it the collection's photo.</summary>
public partial class CollectionPosterDialog : Window
{
    private const double WidestWindow = 800;
    private const double SideMargins = 48;

    public CollectionPosterDialog()
    {
        InitializeComponent();
        DialogFrame.Apply(this, Title ?? "ReelCabin");
    }

    public CollectionPosterDialog(CollectionPosterPickerViewModel picker)
        : this()
    {
        DataContext = picker;
        FitColumns(picker.Choices.Count);

        // As on the grid: a poster scrolled out of the repeater stops loading.
        Posters.ElementClearing += (_, e) => (e.Element as PosterHost)?.Park();
        Posters.ElementPrepared += (_, e) => (e.Element as PosterHost)?.Unpark();
        picker.CloseRequested += Close;
        Closed += (_, _) => picker.CloseRequested -= Close;
        Opened += (_, _) => CancelButton.Focus();
    }

    // As wide as the columns that fit, or as the posters there are. A single row takes its own height.
    private void FitColumns(int posters)
    {
        var (width, gap) = (Size("PosterWidth", 176), Size("PosterGap", 16));
        var fit = Math.Max(1, (int)((WidestWindow - SideMargins + gap) / (width + gap)));
        var columns = Math.Clamp(posters, 1, fit);
        Width = SideMargins + columns * (width + gap) - gap;
        if (Width < MinWidth) Posters.HorizontalAlignment = HorizontalAlignment.Center; // one poster in the narrowest window
        if (posters <= fit) SizeToContent = SizeToContent.Height;
    }

    private double Size(string key, double fallback) => this.TryFindResource(key, out var found) && found is double size ? size : fallback;
}

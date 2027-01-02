using Avalonia.Controls;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

public partial class SimilarTitlesView : UserControl
{
    public SimilarTitlesView()
    {
        InitializeComponent();
        _ = new RowPager(Row, Items, Previous, Next, Edges, EdgePrevious, EdgeNext);
        _ = new CardGestures(this, Locate);
    }

    // Where the focus goes after an edit: the card with the key, else the one at its place in the row. With no card left
    // there is no row either, and it goes to the page around it.
    private Control? Locate(string? key, int place)
    {
        var cards = this.GetVisualDescendants().OfType<PosterCard>().Where(c => c.IsEffectivelyVisible).ToList();
        return cards.FirstOrDefault(c => (c.DataContext as PosterCardViewModel)?.Key == key)
               ?? (Control?)cards.ElementAtOrDefault(Math.Clamp(place, 0, Math.Max(0, cards.Count - 1)))
               ?? this.FindAncestorOfType<TitleView>();
    }
}

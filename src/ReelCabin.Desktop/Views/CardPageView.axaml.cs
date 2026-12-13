using Avalonia.Controls;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>A page that is one grid of poster cards: the Watchlist, and the results of a genre, person or decade.</summary>
public partial class CardPageView : UserControl
{
    public CardPageView()
    {
        InitializeComponent();

        _ = new PosterRepeater(this, Cards, Scroller);
        _ = new PosterRepeater(this, WatchlistCards, Scroller);
        _ = new PosterRepeater(this, MoreCards, Scroller);
        _ = new ScrollMemory(this, Scroller);
        _ = new CardGestures(this, Locate);
    }

    // Where the focus goes after an edit: the card with the key, else the one now at its place, else this page.
    private Control? Locate(string? key, int place)
    {
        if (DataContext is not CardPageViewModel page) return null;
        if (page.Items.Count == 0) return page.CanGoBack ? BackButton : this;

        var at = -1;
        for (var i = 0; i < page.Items.Count && at < 0; i++)
        {
            if (page.Items[i].Key == key) at = i;
        }

        var element = Cards.GetOrCreateElement(at >= 0 ? at : Math.Clamp(place, 0, page.Items.Count - 1));
        UpdateLayout();
        return element;
    }
}

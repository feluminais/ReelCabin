using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>The Other media page: the groups and the videos in none, or the videos of the open group.</summary>
public partial class OtherMediaView : UserControl
{
    private OtherMediaViewModel? _page;

    public OtherMediaView()
    {
        InitializeComponent();
        _ = new PosterRepeater(this, GroupTiles, Scroller, wide: true);
        _ = new PosterRepeater(this, VideoTiles, Scroller, wide: true);
        _ = new ScrollMemory(this, Scroller);
        _ = new CardGestures(this, Locate);

        // Filled as it opens, so it offers what applies now.
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        menu.Opening += (_, _) => menu.ItemsSource = MenuViews.Items(_page?.OpenGroupEntries() ?? []);
        MoreButton.Flyout = menu;

        DataContextChanged += (_, _) => Follow(this.IsAttachedToVisualTree() ? DataContext as OtherMediaViewModel : null);
        AttachedToVisualTree += (_, _) => Follow(DataContext as OtherMediaViewModel);
        DetachedFromVisualTree += (_, _) => Follow(null);
    }

    private void Follow(OtherMediaViewModel? page)
    {
        if (ReferenceEquals(_page, page)) return;

        if (_page is not null) _page.ScrollRequested -= ScrollTo;
        _page = page;
        if (_page is not null) _page.ScrollRequested += ScrollTo;
    }

    // The new tiles are laid out first, and all of it before the next frame: they are never drawn at the old place.
    private void ScrollTo(double offset) => BeforeFrame.Post(() =>
    {
        UpdateLayout();
        Scroller.Offset = new Vector(0, offset);
    });

    private void OnFindKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || FindBox.Text is not { Length: > 0 }) return;

        FindBox.Text = "";
        e.Handled = true;
    }

    // Where the focus goes after an edit: the tile with the key, else the one now at its place. With none left, the way
    // back out of a group, else this page.
    private Control? Locate(string? key, int place)
    {
        if (_page is not { } page) return null;

        var (tiles, items) = page.Groups.Any(i => i.Key == key) || page.Videos.Count == 0 ? (GroupTiles, page.Groups) : (VideoTiles, page.Videos);
        if (items.Count == 0) return page.IsOpen ? BackButton : this;

        var at = -1;
        for (var i = 0; i < items.Count && at < 0; i++)
        {
            if (items[i].Key == key) at = i;
        }

        var element = tiles.GetOrCreateElement(at >= 0 ? at : Math.Clamp(place, 0, items.Count - 1));
        UpdateLayout();
        return element;
    }
}

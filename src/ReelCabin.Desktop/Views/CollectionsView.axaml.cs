using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>The Collections page: the collection tiles, or the titles of the open one.</summary>
public partial class CollectionsView : UserControl
{
    private CollectionsViewModel? _page;

    public CollectionsView()
    {
        InitializeComponent();

        var factory = new RecyclingElementFactory
        {
            RecyclePool = new RecyclePool(),
            Templates = new Dictionary<string, IDataTemplate>
            {
                [nameof(PosterCard)] = (IDataTemplate)Resources["Card"]!,
                [nameof(CollectionTile)] = (IDataTemplate)Resources["Collection"]!,
            },
        };
        factory.SelectTemplateKey += (_, e) =>
            e.TemplateKey = e.DataContext is CollectionTileViewModel ? nameof(CollectionTile) : nameof(PosterCard);
        Cards.ItemTemplate = factory;

        _ = new PosterRepeater(this, Cards, Scroller);
        _ = new PosterRepeater(this, SavedCards, Scroller);
        _ = new ScrollMemory(this, Scroller);
        _ = new CardGestures(this, Locate);
        var drag = new CardDrag(this, item => _page?.Carried(item) ?? [], PlaceAt, Scroller);
        drag.DistanceToTargets = at => Overlay.DistanceToStrip(this, at);
        drag.Started += carried =>
        {
            if (_page is { } page) Overlay.Show(page.DropTargets(carried), page.SortHint);
            UpdateLayout();
        };
        drag.Ended += () => Overlay.Hide();
        DataContextChanged += (_, _) => Follow(this.IsAttachedToVisualTree() ? DataContext as CollectionsViewModel : null);
        AttachedToVisualTree += (_, _) => Follow(DataContext as CollectionsViewModel);
        DetachedFromVisualTree += (_, _) => Follow(null);
    }

    private void Follow(CollectionsViewModel? page)
    {
        if (ReferenceEquals(_page, page)) return;

        if (_page is not null)
        {
            _page.ScrollRequested -= ScrollTo;
            _page.AddingStarted -= FocusAddBox;
        }

        _page = page;
        if (_page is not null)
        {
            _page.ScrollRequested += ScrollTo;
            _page.AddingStarted += FocusAddBox;
        }
    }

    // Opening a collection starts at its top. Leaving it goes back to where the tiles were. The new items are laid out
    // first, and all of it before the next frame: the new items are never drawn at the old place.
    private void ScrollTo(double offset) => BeforeFrame.Post(() =>
    {
        UpdateLayout();
        Scroller.Offset = new Vector(0, offset);
    });

    // The box shows with the binding that follows the event.
    private void FocusAddBox() => Dispatcher.UIThread.Post(() => AddBox.Focus(), DispatcherPriority.Loaded);

    // Escape clears what is typed, then ends adding.
    private void OnAddBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _page is not { } page) return;

        if (page.AddText.Length > 0) page.AddText = "";
        else page.StopAdding();
        e.Handled = true;
    }

    // In an open collection a drag lands on the collection whose name the pointer is over. In the custom sort it lands
    // between two cards of the group it started in. Outside the cards' area it lands nowhere.
    private DropPlace? PlaceAt(Point at, IReadOnlyList<PosterItemViewModel> carried)
    {
        if (_page is not { } page) return null;
        if (Overlay.TargetAt(this, at) is var (target, bounds)) return new DropOnto(bounds, () => _ = page.DropOnAsync(target, carried));

        if (!page.CanReorder || this.TranslatePoint(at, Scroller) is not { } inside) return null;
        if (!new Rect(Scroller.Bounds.Size).Contains(inside) || Overlay.StripHas(this, at)) return null;

        var (repeater, items) = page.Saved.Contains(carried[0]) ? (SavedCards, page.Saved) : (Cards, page.Items);
        return CardDrag.InsertionAt(repeater, items, this, at) is { } index
            ? new DropAmong(items, index, to => page.Move(carried, to))
            : null;
    }

    // Where the focus goes after an edit: the card with the key, else the one now at its place. With no card left, the
    // way back out of a collection, else this page.
    private Control? Locate(string? key, int place)
    {
        if (_page is not { } page) return null;

        var (repeater, items) = page.Saved.Any(i => i.Key == key) || page.Items.Count == 0 ? (SavedCards, page.Saved) : (Cards, page.Items);
        if (items.Count == 0) return page.IsOpen && !page.IsAdding ? BackButton : this;

        var at = -1;
        for (var i = 0; i < items.Count && at < 0; i++)
        {
            if (items[i].Key == key) at = i;
        }

        var element = repeater.GetOrCreateElement(at >= 0 ? at : Math.Clamp(place, 0, items.Count - 1));
        UpdateLayout();
        return element;
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>The Movies and Shows poster grid.</summary>
public partial class GridView : UserControl
{
    // The least the heading keeps beside the filter and sort. With less, they go under it.
    private const double HeadingRoom = 220;

    public GridView()
    {
        InitializeComponent();

        _ = new PosterRepeater(this, Cards, Scroller);
        _ = new ScrollMemory(this, Scroller);
        _ = new CardGestures(this, Locate);
        var drag = new CardDrag(this, item => (DataContext as TitleGridViewModel)?.Carried(item) ?? [], PlaceAt, Scroller);
        drag.DistanceToTargets = at => Overlay.DistanceToStrip(this, at);
        drag.Started += carried =>
        {
            if (DataContext is TitleGridViewModel page) Overlay.Show(page.DropTargets(carried), page.SortHint);
            UpdateLayout();
        };
        drag.Ended += () => Overlay.Hide();
        Header.SizeChanged += (_, e) => PlaceHeaderControls(e.NewSize.Width);
    }

    private void PlaceHeaderControls(double width)
    {
        // Their width in one line, whatever they are wrapped to now.
        var inLine = HeaderControls.Children.Where(c => c.IsVisible).Sum(c => c.DesiredSize.Width);
        var below = width < inLine + HeadingRoom;
        DockPanel.SetDock(HeaderControls, below ? Dock.Bottom : Dock.Right);
        HeadingText.Margin = below ? new Thickness(0, 0, 0, 12) : new Thickness(0, 0, 16, 0);
    }

    // A drag lands on the collection whose name the pointer is over. In the custom sort, elsewhere among the cards it
    // lands between two of them.
    private DropPlace? PlaceAt(Point at, IReadOnlyList<PosterItemViewModel> carried)
    {
        if (DataContext is not TitleGridViewModel page) return null;

        if (Overlay.TargetAt(this, at) is var (target, bounds)) return new DropOnto(bounds, () => _ = page.DropOnAsync(target, carried));

        if (!page.CanReorder || this.TranslatePoint(at, Scroller) is not { } inside || !new Rect(Scroller.Bounds.Size).Contains(inside))
            return null;
        if (Overlay.StripHas(this, at)) return null;

        return CardDrag.InsertionAt(Cards, page.Items, this, at) is { } index
            ? new DropAmong(page.Items, index, to => page.Move(carried, to))
            : null;
    }

    // Where the focus goes after an edit: the card with the key, else the one now at its place, else this page.
    private Control? Locate(string? key, int place)
    {
        if (DataContext is not TitleGridViewModel page) return null;
        if (page.Items.Count == 0) return this;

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

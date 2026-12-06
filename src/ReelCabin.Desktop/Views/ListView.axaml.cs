using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

/// <summary>The full list behind a Home row, as poster tiles or as rows.</summary>
public partial class ListView : UserControl
{
    private ListViewModel? _page;

    public ListView()
    {
        InitializeComponent();
        _ = new PosterRepeater(this, Cards, Scroller);
        _ = new ScrollMemory(this, Scroller);
        _ = new CardGestures(this, Locate);
        Heading.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.FontSizeProperty || e.Property == TextBlock.FontFamilyProperty
                || e.Property == TextBlock.FontWeightProperty) CenterSwitchOnCapitals();
        };
        CenterSwitchOnCapitals();
    }

    // A centred switch lines up with the middle of the heading's line box, which sits above the middle of its
    // capitals by the room the font keeps for accents. A top margin of twice that gap moves the switch down by it.
    // Capitals of Segoe UI and Segoe UI Variable stand 0.7 em above the baseline.
    private void CenterSwitchOnCapitals()
    {
        var line = new FormattedText("H", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(Heading.FontFamily, Heading.FontStyle, Heading.FontWeight), Heading.FontSize, null);
        var gap = line.Baseline - 0.35 * Heading.FontSize - line.Height / 2;
        LookSwitch.Margin = new Thickness(0, Math.Max(0, 2 * gap), 0, 0);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_page is not null) _page.PropertyChanged -= OnPageChanged;
        _page = DataContext as ListViewModel;
        if (_page is not null) _page.PropertyChanged += OnPageChanged;
    }

    // The other look starts at the top: a place in the rows is no place among the tiles.
    private void OnPageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ListViewModel.Look))
        {
            Scroller.Offset = new Vector(Scroller.Offset.X, 0);
            QuickSwap.Pulse(Scroller, fromOpacity: 0.65, ms: 100);
        }
    }

    // Where the focus goes after an edit: the card with the key, else the one now at its place.
    private Control? Locate(string? key, int place)
    {
        if (DataContext is not ListViewModel { Items.Count: > 0 } page) return this;

        var at = -1;
        for (var i = 0; i < page.Items.Count && at < 0; i++)
        {
            if (page.Items[i].Key == key) at = i;
        }

        if (at < 0) at = Math.Clamp(place, 0, page.Items.Count - 1);
        if (page.ShowTiles)
        {
            var element = Cards.GetOrCreateElement(at);
            UpdateLayout();
            return element;
        }

        Rows.ScrollIntoView(at);
        UpdateLayout();
        return Rows.ContainerFromIndex(at);
    }
}

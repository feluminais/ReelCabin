using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

public partial class HomeView : UserControl
{
    private readonly RowPager _continuePager;
    private readonly RowPager _recentPager;
    private readonly RowPager _upcomingPager;
    private bool _pulseContinue;
    private bool _pulseRecent;

    public HomeView()
    {
        InitializeComponent();
        _continuePager = new RowPager(ContinueRow, ContinueItems, ContinuePrevious, ContinueNext, ContinueEdges, ContinueEdgePrevious, ContinueEdgeNext);
        _recentPager = new RowPager(RecentRow, RecentItems, RecentPrevious, RecentNext, RecentEdges, RecentEdgePrevious, RecentEdgeNext);
        _upcomingPager = new RowPager(
            UpcomingRow, UpcomingItems, UpcomingPrevious, UpcomingNext, UpcomingEdges, UpcomingEdgePrevious, UpcomingEdgeNext);
        ContinueTypes.SelectionChanged += (_, _) => _pulseContinue = true;
        RecentTypes.SelectionChanged += (_, _) => _pulseRecent = true;
        _ = new ScrollMemory(this, Page);
        _ = new ScrollMemory(this, ContinueRow, isRow: true);
        _ = new ScrollMemory(this, RecentRow, isRow: true);
        _ = new ScrollMemory(this, UpcomingRow, isRow: true);
        _ = new CardGestures(this, Locate);
        AttachedToVisualTree += (_, _) => WatchHome(DataContext as HomeViewModel);
        DetachedFromVisualTree += (_, _) => WatchHome(null);
        DataContextChanged += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not null) WatchHome(DataContext as HomeViewModel);
        };
    }

    /// <summary>
    /// Pages a row: Q and E for Continue watching, A and D for Recently added, Z and C for Upcoming while it shows. False
    /// for any other key.
    /// </summary>
    public bool PageRow(Key key)
    {
        switch (key)
        {
            case Key.Q or Key.E:
                _continuePager.Page(back: key == Key.Q);
                return true;
            case Key.A or Key.D:
                _recentPager.Page(back: key == Key.A);
                return true;
            case Key.Z or Key.C when UpcomingRow.IsEffectivelyVisible:
                _upcomingPager.Page(back: key == Key.Z);
                return true;
            default:
                return false;
        }
    }

    private HomeViewModel? _home;

    private void WatchHome(HomeViewModel? home)
    {
        if (_home is not null) _home.PropertyChanged -= OnHomePropertyChanged;
        _home = home;
        if (home is not null) home.PropertyChanged += OnHomePropertyChanged;
    }

    private void OnHomePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(HomeViewModel.ContinueWatching) && _pulseContinue)
        {
            _pulseContinue = false;
            ContinueRow.Offset = default;
            QuickSwap.Pulse(ContinueShelfHost, fromOpacity: 0.45, ms: 110);
        }
        else if (e.PropertyName == nameof(HomeViewModel.RecentlyAdded) && _pulseRecent)
        {
            _pulseRecent = false;
            RecentRow.Offset = default;
            QuickSwap.Pulse(RecentShelfHost, fromOpacity: 0.45, ms: 110);
        }
    }

    // Where the focus goes after an edit: the card with the key, else the one at its place in a row, else the page.
    private Control? Locate(string? key, int place)
    {
        var cards = this.GetVisualDescendants().OfType<PosterCard>().Where(c => c.IsEffectivelyVisible).ToList();
        return cards.FirstOrDefault(c => (c.DataContext as PosterCardViewModel)?.Key == key)
               ?? (Control?)cards.ElementAtOrDefault(Math.Clamp(place, 0, Math.Max(0, cards.Count - 1)))
               ?? this;
    }
}

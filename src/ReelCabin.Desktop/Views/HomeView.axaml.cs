using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

public partial class HomeView : UserControl
{
    private bool _pulseContinue;
    private bool _pulseRecent;

    public HomeView()
    {
        InitializeComponent();
        _ = new RowPager(ContinueRow, ContinueItems, ContinuePrevious, ContinueNext, ContinueEdges, ContinueEdgePrevious, ContinueEdgeNext);
        _ = new RowPager(RecentRow, RecentItems, RecentPrevious, RecentNext, RecentEdges, RecentEdgePrevious, RecentEdgeNext);
        ContinueTypes.SelectionChanged += (_, _) => _pulseContinue = true;
        RecentTypes.SelectionChanged += (_, _) => _pulseRecent = true;
        _ = new CardGestures(this, Locate);
        AttachedToVisualTree += (_, _) => WatchHome(DataContext as HomeViewModel);
        DetachedFromVisualTree += (_, _) => WatchHome(null);
        DataContextChanged += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not null) WatchHome(DataContext as HomeViewModel);
        };
    }

    private HomeViewModel? _home;

    private void WatchHome(HomeViewModel? home)
    {
        if (_home is not null)
        {
            _home.RoomsChanging -= KeepRoomFocus;
            _home.PropertyChanged -= OnHomePropertyChanged;
        }
        _home = home;
        if (home is not null)
        {
            home.RoomsChanging += KeepRoomFocus;
            home.PropertyChanged += OnHomePropertyChanged;
        }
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

    private void KeepRoomFocus()
    {
        var top = TopLevel.GetTopLevel(this);
        var focus = top?.FocusManager;
        if (_home is not { } home || focus?.GetFocusedElement() is not Button button) return;
        var row = button.DataContext as PartyRow;
        if (row is null && button != RetryRooms) return;
        var place = row is null ? 0 : home.Parties.IndexOf(row);

        Dispatcher.UIThread.Post(() =>
        {
            if (_home != home || !IsEffectivelyVisible || !IsEffectivelyEnabled) return;
            var current = focus.GetFocusedElement();
            if (current is not null && current != button) return;
            if (current == button && button.IsEffectivelyVisible && (row is null || button.DataContext == row)) return;
            if (home.HasParties)
            {
                var index = row is null ? -1 : home.Parties.IndexOf(row);
                if (index < 0) index = Math.Clamp(place, 0, home.Parties.Count - 1);
                Rooms.ScrollIntoView(index);
                Rooms.UpdateLayout();
                if (FocusTargets.First(Rooms.ContainerFromIndex(index))?.Focus() == true) return;
            }

            (FocusTargets.First(this) ?? FocusTargets.First(top))?.Focus();
        }, DispatcherPriority.Loaded);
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

using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ReelCabin.Desktop.Controls;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Views;

public partial class TitleView : UserControl
{
    private TitleViewModel? _page;

    public TitleView()
    {
        InitializeComponent();
        _ = new ScrollMemory(this, PageScroller);
        List.AddHandler(ContextRequestedEvent, OnEpisodeContextRequested, RoutingStrategies.Tunnel);
        PageContent.AddHandler(RequestBringIntoViewEvent, OnBringIntoView);
        DataContextChanged += (_, _) => Listen(DataContext as TitleViewModel);
        DetachedFromVisualTree += (_, _) =>
        {
            Listen(null);
            foreach (var item in _shown.Values) item.SetInView(false);
        };
        AttachedToVisualTree += (_, _) =>
        {
            Listen(DataContext as TitleViewModel);
            foreach (var item in _shown.Values) item.SetInView(true);
        };
        ResourcesChanged += (_, _) => SizeList();
        List.ContainerPrepared += OnRowPrepared;
        List.ContainerClearing += OnRowClearing;
    }

    // The rows the list has built, which are those in view.
    private readonly Dictionary<Control, EpisodeItem> _shown = [];

    private void OnRowPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (List.Items[e.Index] is not EpisodeItem item) return;

        _shown[e.Container] = item;
        item.SetInView(true);
    }

    private void OnRowClearing(object? sender, ContainerClearingEventArgs e)
    {
        if (_shown.Remove(e.Container, out var item) && !_shown.ContainsValue(item)) item.SetInView(false);
    }

    // The list gets its whole height at once, at the size its rows are drawn at (see TitleViewModel.ListHeight).
    private void SizeList() =>
        List.MinHeight = (_page?.ListHeight ?? 0) * (this.TryFindResource("EpisodeRowScale", out var scale) && scale is double factor ? factor : 1);

    // The whole text pops up over a line that is cut short.
    private void OnCutTextPointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is TextBlock text) ToolTip.SetTip(text, text.TextLayout.TextLines.Any(line => line.HasCollapsed) ? text.Text : null);
    }

    private void OnPageScrolled(object? sender, ScrollChangedEventArgs e) =>
        PinnedBar.IsVisible = HeaderName.IsEffectivelyVisible
            && HeaderName.TranslatePoint(new Point(0, HeaderName.Bounds.Height), PageScroller) is { Y: <= 0 };

    // What is brought into view from above stops under the pinned bar, not behind it.
    private void OnBringIntoView(object? sender, RequestBringIntoViewEventArgs e) =>
        e.TargetRect = e.TargetRect.WithY(e.TargetRect.Y - PinnedBar.MinHeight).WithHeight(e.TargetRect.Height + PinnedBar.MinHeight);

    // Fills the menu of the episode row under the pointer. A row with nothing to offer opens none. A text box in the
    // row keeps its own menu.
    private void OnEpisodeContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Source is not Control source || source.FindAncestorOfType<TextBox>(includeSelf: true) is not null
            || source.GetSelfAndVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("episodeRow")) is not { } row
            || row.ContextMenu is not { } menu) return;

        if (row.DataContext is not EpisodeItem { IsEditing: false } item)
        {
            e.Handled = true;
            return;
        }

        var entries = EntriesOf(item);
        if (entries.Count == 0) e.Handled = true;
        else menu.ItemsSource = MenuViews.Items(entries);
    }

    // The row's "⋯" button opens the menu a right-click on the row does. The flyout is made for each click: one that
    // is filled while it opens comes up empty.
    private void OnEpisodeMoreClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: EpisodeItem item } more) return;

        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (var entry in MenuViews.Items(EntriesOf(item))) menu.Items.Add(entry);
        FlyoutBase.SetAttachedFlyout(more, menu);
        FlyoutBase.ShowAttachedFlyout(more);
    }

    private List<MenuEntry> EntriesOf(EpisodeItem item)
    {
        // Playing and progress, an episode's ratings, the file's match, its name and place in the list, then what can be done about a missing file.
        IReadOnlyList<MenuEntry>[] groups =
        [
            item.PlaybackMenu(),
            item.Code is not null ? _page?.Graph?.RatingMenu(item.SeasonNumber, item.Number) ?? [] : [], // an episode's row, not a part's
            item.MatchMenu(),
            item.EditMenu(),
            item.RowMenu(),
        ];
        var entries = new List<MenuEntry>();
        foreach (var group in groups.Where(g => g.Count > 0))
        {
            if (entries.Count > 0) entries.Add(MenuEntry.Separator);
            entries.AddRange(group);
        }

        return entries;
    }

    // The poster's menu. A title with nothing to offer there opens none.
    private void OnPosterContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var entries = _page?.PosterMenu() ?? [];
        if (entries.Count == 0 || Poster.ContextMenu is not { } menu) e.Handled = true;
        else menu.ItemsSource = MenuViews.Items(entries);
    }

    // An actor's photo is fetched when the pointer first rests on their name, before the tooltip opens.
    // Escape empties the box first. With nothing typed it goes on to the page.
    private void OnCastFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || sender is not TextBox { Text.Length: > 0 } box) return;

        box.Text = "";
        e.Handled = true;
    }

    // Each search starts at the top of the list.
    private void OnCastFilterChanged(object? sender, TextChangedEventArgs e) => CastBox.Offset = default;

    private void OnPersonPointerEntered(object? sender, PointerEventArgs e)
    {
        if ((sender as Control)?.DataContext is FactLink { Photo: { } photo }) _ = photo.Load(); // it never throws
    }

    private void OnPersonContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control { DataContext: FactLink { Photo: { } photo }, ContextMenu: { } menu })
        {
            e.Handled = true;
            return;
        }

        menu.ItemsSource = MenuViews.Items(photo.Menu());
    }

    private void Listen(TitleViewModel? page)
    {
        if (ReferenceEquals(page, _page)) return;

        if (_page is not null)
        {
            _page.ScrollRequested -= OnScrollRequested;
            _page.PropertyChanged -= OnPageChanged;
        }
        _page = page;
        if (_page is not null)
        {
            _page.ScrollRequested += OnScrollRequested;
            _page.PropertyChanged += OnPageChanged;
            SizeList();
        }
    }

    private void OnPageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TitleViewModel.ListHeight)) SizeList();
        if (e.PropertyName == nameof(TitleViewModel.ListedSeason))
            QuickSwap.Pulse(List, fromOpacity: 0.65, ms: 100);
    }

    // The viewer pressed an episode in the graph: its season is listed now, so bring its row into view.
    private void OnScrollRequested(EpisodeItem episode)
    {
        var at = _page?.Rows.IndexOf(episode) ?? -1;
        if (at >= 0) List.ScrollIntoView(at);
    }
}

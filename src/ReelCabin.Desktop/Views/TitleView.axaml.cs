using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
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
        List.AddHandler(ContextRequestedEvent, OnEpisodeContextRequested, RoutingStrategies.Tunnel);
        PageContent.AddHandler(RequestBringIntoViewEvent, OnBringIntoView);
        DataContextChanged += (_, _) => Listen(DataContext as TitleViewModel);
        DetachedFromVisualTree += (_, _) => Listen(null);
        AttachedToVisualTree += (_, _) => Listen(DataContext as TitleViewModel);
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

        // Playing and progress, an episode's ratings, the file's match, then what can be done about a missing file.
        IReadOnlyList<MenuEntry>[] groups =
        [
            item.PlaybackMenu(),
            item.Code is not null ? _page?.Graph?.RatingMenu(item.SeasonNumber, item.Number) ?? [] : [], // an episode's row, not a part's
            item.MatchMenu(),
            item.RowMenu(),
        ];
        var entries = new List<MenuEntry>();
        foreach (var group in groups.Where(g => g.Count > 0))
        {
            if (entries.Count > 0) entries.Add(MenuEntry.Separator);
            entries.AddRange(group);
        }

        if (entries.Count == 0) e.Handled = true;
        else menu.ItemsSource = MenuViews.Items(entries);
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
        }
    }

    private void OnPageChanged(object? sender, PropertyChangedEventArgs e)
    {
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

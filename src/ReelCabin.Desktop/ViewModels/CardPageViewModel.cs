using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// A page that is one grid of poster cards under a heading: the Watchlist, the Archive, and the results of a genre, person
/// or decade. A page switches on what it has of a kind switch, a filter bar, a sort list, a way back, a selection and a note.
/// </summary>
public abstract partial class CardPageViewModel : PageViewModel, ICardPage, ISelectionPage
{
    private readonly Action? _back;

    /// <param name="canSelect">Several cards can be selected. The page says what can be done with them.</param>
    /// <param name="back">Returns to the page before this one. Null for a page the sidebar opens.</param>
    protected CardPageViewModel(string title, bool canSelect = false, Action? back = null)
        : base(title)
    {
        _back = back;
        Selection = new CardSelection<PosterCardViewModel>(() => Items!.OfType<PosterCardViewModel>(), canSelect, SelectionEntries);
    }

    /// <summary>What the selection bar offers for the selected cards.</summary>
    protected virtual IReadOnlyList<MenuEntry> SelectionEntries(IReadOnlyList<PosterCardViewModel> cards) => [];

    public BulkObservableCollection<PosterItemViewModel> Items { get; } = new();

    public BulkObservableCollection<PosterItemViewModel> WatchlistItems { get; } = new();

    /// <summary>Cards under the final heading, such as titles the library does not have.</summary>
    public BulkObservableCollection<PosterItemViewModel> MoreItems { get; } = new();

    [ObservableProperty]
    public partial bool IsItemsExpanded { get; set; } = true;

    [ObservableProperty]
    public partial bool IsWatchlistExpanded { get; set; } = true;

    [ObservableProperty]
    public partial bool IsMoreExpanded { get; set; } = true;

    /// <summary>The heading over <see cref="Items"/>. Null for none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowItemsHeader))]
    public partial string? ItemsHeader { get; protected set; }

    /// <summary>The heading over <see cref="MoreItems"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMoreHeader))]
    public partial string? MoreHeader { get; protected set; }

    public bool ShowItemsHeader => ItemsHeader is not null && Items.Count > 0;

    public bool ShowMoreHeader => MoreHeader is not null && MoreItems.Count > 0;

    public bool ShowWatchlistHeader => WatchlistItems.Count > 0;

    public bool ShowOnlineDivider => ShowMoreHeader && (ShowItemsHeader || ShowWatchlistHeader);

    public virtual string? ContextLabel => null;

    public CardSelection<PosterCardViewModel> Selection { get; }

    CardSelection ISelectionPage.Selection => Selection;

    /// <summary>The filter bar, or null.</summary>
    public virtual FilterBarViewModel? Filter => null;

    public bool HasFilter => Filter is not null;

    /// <summary>The All, Movies and Shows buttons beside the heading, or null.</summary>
    public virtual KindSwitchViewModel? Kinds => null;

    public bool HasKinds => Kinds is not null;

    /// <summary>The names of the sort orders. Empty for a page with one order.</summary>
    public virtual IReadOnlyList<string> SortLabels => [];

    public bool HasSort => SortLabels.Count > 0;

    public virtual int SortIndex { get; set; }

    public bool CanGoBack => _back is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmpty))]
    public partial bool IsLoaded { get; protected set; }

    /// <summary>A line above the grid ("Loading from TMDB…"). Null when there is nothing to say.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNote), nameof(ShowEmpty))]
    public partial string? Note { get; protected set; }

    public bool HasNote => Note is not null;

    public bool ShowEmpty => IsLoaded && Items.Count == 0 && WatchlistItems.Count == 0 && MoreItems.Count == 0 && Note is null;

    public virtual string EmptyTitle => "Nothing matches";

    public virtual string EmptyHint => "";

    public bool HasEmptyHint => EmptyHint.Length > 0;

    public event Action<string?, int>? FocusRequested;

    public override void Closed() => Selection.Clear();

    public async Task AfterEditAsync(IReadOnlyList<PosterItemViewModel> items)
    {
        var from = items.Count > 0 ? items[0] : null;
        var place = from is null ? 0 : Items.IndexOf(from);
        Selection.Clear();
        await RefreshAsync();
        FocusRequested?.Invoke(from?.Key, place);
    }

    /// <summary>Updates the grids, keeping unchanged cards in place.</summary>
    protected void Show(IReadOnlyList<PosterItemViewModel> items, IReadOnlyList<PosterItemViewModel>? more = null,
        IReadOnlyList<PosterItemViewModel>? watchlist = null)
    {
        if (!PosterCards.SameCards(Items, items))
        {
            CollectionUpdate.Apply(Items, items);
            Selection.Sync();
        }

        watchlist ??= [];
        if (!PosterCards.SameCards(WatchlistItems, watchlist)) CollectionUpdate.Apply(WatchlistItems, watchlist);
        more ??= [];
        if (!PosterCards.SameCards(MoreItems, more)) CollectionUpdate.Apply(MoreItems, more);
        OnPropertyChanged(nameof(ShowItemsHeader));
        OnPropertyChanged(nameof(ShowMoreHeader));
        OnPropertyChanged(nameof(ShowWatchlistHeader));
        OnPropertyChanged(nameof(ShowOnlineDivider));

        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyHint));
        OnPropertyChanged(nameof(HasEmptyHint));
    }

    [RelayCommand]
    private void Back() => GoBack();

    [RelayCommand]
    private void ToggleItemsExpanded() => IsItemsExpanded = !IsItemsExpanded;

    [RelayCommand]
    private void ToggleWatchlistExpanded() => IsWatchlistExpanded = !IsWatchlistExpanded;

    [RelayCommand]
    private void ToggleMoreExpanded() => IsMoreExpanded = !IsMoreExpanded;

    public override bool GoBack()
    {
        _back?.Invoke();
        return _back is not null;
    }
}

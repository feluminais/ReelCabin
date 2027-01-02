using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Playback;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>A sidebar entry.</summary>
public sealed partial class NavItem(string key, string label) : ObservableObject
{
    public string Key { get; } = key;

    [ObservableProperty]
    public partial string Label { get; set; } = label;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>
/// The shell: sidebar navigation, the current page, the search palette flag, the status bar and the activity panel.
/// The library raises <see cref="ILibrary.Changed"/> on whatever thread changed it. The shell posts one refresh
/// to the UI thread however many changes arrive before it runs, and that refresh queries on the thread pool.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    public const string HomePage = "Home";
    public const string MoviesPage = "Movies";
    public const string ShowsPage = "Shows";
    public const string WatchlistPage = "Watchlist";
    public const string MyRatingsPage = "MyRatings";
    public const string OtherMediaPage = "OtherMedia";
    public const string CollectionsPage = "Collections";
    public const string ArchivePage = "Archive";
    public const string ReviewPage = "Review";
    public const string FoldersPage = "Folders";
    public const string SharingPage = "Sharing";
    public const string AddonsPage = "Addons";
    public const string SettingsPage = "Settings";

    /// <summary>How long after a results page is left the next one opens with its filters.</summary>
    internal static readonly TimeSpan KeepFiltersFor = TimeSpan.FromMinutes(30);

    /// <summary>How long the page before stays on screen while the page opened is still loading.</summary>
    public static readonly TimeSpan ArrivalCap = TimeSpan.FromMilliseconds(150);

    private readonly ILibrary _library;
    private readonly ActivityHub _hub;
    private readonly PosterLoader _posters;
    private readonly TitleServices _titles;
    private readonly TitleNavigation _titleNavigation;
    private readonly Func<Task>? _rescanAll;
    private readonly AppCapabilities _capabilities;
    private readonly NavigationHistory _history = new();
    private readonly PageActions _actions;
    private readonly HomeViewModel _home;
    private readonly BackgroundQuery _reviewCount;
    private readonly Dictionary<string, PageViewModel> _pages;
    private readonly CardMenu _cards;
    private readonly TimeProvider _time;
    private readonly NavItem _myRatings = new(MyRatingsPage, "My ratings");
    private readonly NavItem _otherMedia = new(OtherMediaPage, "Other media");
    private readonly OtherMediaViewModel? _others;
    private readonly IReadOnlyList<NavItem> _sidebar;
    private (BrowseFilters Filters, DateTimeOffset LeftAt)? _keptFilters;
    private int _refreshQueued;

    public MainWindowViewModel(
        ILibrary library,
        StatusBarViewModel statusBar,
        ActivityPanelViewModel activity,
        ActivityHub hub,
        FoldersViewModel? folders,
        SettingsViewModel settings,
        PosterLoader posters,
        TitleServices titles,
        Func<Task>? rescanAll = null,
        TimeProvider? timeProvider = null,
        SharingViewModel? sharing = null,
        AppCapabilities? capabilities = null,
        ConnectionPanelViewModel? connection = null,
        IFacetSearch? facets = null,
        GuideViewModel? guide = null,
        AddonsViewModel? addons = null)
    {
        Guide = guide;
        _capabilities = capabilities ?? AppCapabilities.Local;
        Connection = connection;
        _library = library;
        _hub = hub;
        _posters = posters;
        _titles = titles;
        _time = timeProvider ?? TimeProvider.System;
        _rescanAll = rescanAll;
        Action? openRatingGuide = guide is null ? null : () => guide.OpenAt(GuidePage.EpisodeRatings);
        _cards = new CardMenu(titles, () => Navigate(SettingsPage));
        _titleNavigation = new TitleNavigation(
            GoBack, () => Navigate(SettingsPage), ReplaceTitle, openRatingGuide, OpenRatingSources, OpenBrowse, OpenTitle, _cards);
        _actions = new PageActions(OpenTitle, PlayFile, OpenList, titleId => _ = _cards.PlayTitleAsync(titleId), OpenBrowse);
        _home = new HomeViewModel(
            library,
            hub,
            posters,
            _actions,
            addFolder: AddFolder,
            addKey: () =>
            {
                if (guide is null) Navigate(SettingsPage);
                else guide.OpenAt(GuidePage.Keys);
            },
            _capabilities,
            _cards,
            titles.Ratings,
            _time);
        _reviewCount = new BackgroundQuery(hub, "the review count");
        StatusBar = statusBar;
        Activity = activity;
        activity.ConnectNavigation(OpenActivityTarget);
        Search = new SearchPaletteViewModel(
            titles.Search,
            library,
            posters,
            new PaletteActions(OpenTitleFromSearch, OpenOnlineTitle, () => Navigate(SettingsPage), RescanAsync, ShowHiddenItems,
                OpenBrowse, FindOthers),
            hub,
            _time,
            () => IsSearchOpen = false,
            _capabilities,
            facets,
            titles.Ratings,
            titles.Owner);

        _pages = new Dictionary<string, PageViewModel>
        {
            [HomePage] = _home,
            [MoviesPage] = new TitleGridViewModel(TitleKind.Movie, library, hub, posters, _actions, _capabilities, _cards, titles.Ratings, titles.Owner),
            [ShowsPage] = new TitleGridViewModel(TitleKind.Show, library, hub, posters, _actions, _capabilities, _cards, titles.Ratings, titles.Owner),
            [SettingsPage] = settings,
        };
        var sidebar = new List<NavItem> { new(HomePage, "Home"), new(MoviesPage, "Movies"), new(ShowsPage, "Shows") };
        if (_capabilities.ManagesFolders && titles.OtherMedia is { } otherMedia)
        {
            _pages[OtherMediaPage] = _others = new OtherMediaViewModel(
                titles, otherMedia, AddFolder, () => _cards.Players, () => Navigate(SettingsPage));
            sidebar.Add(_otherMedia);
            otherMedia.Changed += () => Dispatcher.UIThread.Post(() =>
            {
                if (otherMedia.IsOn != NavItems.Contains(_otherMedia)) Refresh(); // the addon came or went
            });
        }

        if (titles.Collections is { } collections)
        {
            _pages[CollectionsPage] = new CollectionsViewModel(
                collections, titles.Watchlist, hub, posters, OpenTitle, OpenOnlineTitle, _cards, titles.Ratings, titles.CollectionLooks, _capabilities);
            sidebar.Add(new NavItem(CollectionsPage, "Collections"));
        }

        if (_capabilities.CanEditLibrary && titles.Owner is { } owner)
        {
            _pages[ArchivePage] = new ArchiveViewModel(owner, hub, posters, OpenTitle, _cards, titles.Ratings);
            sidebar.Add(new NavItem(ArchivePage, "Archive"));
        }

        if (_capabilities.CanEditLibrary && titles.Watchlist is { } watchlist)
        {
            _pages[WatchlistPage] = new WatchlistViewModel(watchlist, hub, posters, OpenTitle, OpenOnlineTitle, titles.Ratings, _cards);
            sidebar.Add(new NavItem(WatchlistPage, "Saved"));
        }

        if (_capabilities.CanEditLibrary)
        {
            _pages[MyRatingsPage] = new MyRatingsViewModel(titles, _cards, OpenTitle, OpenOnlineTitle);
            sidebar.Add(_myRatings);
        }

        if (_capabilities.ManagesFolders && folders is not null)
        {
            _pages[ReviewPage] = new ReviewViewModel(titles, _cards.Notice);
            _pages[FoldersPage] = folders;
            sidebar.Add(new NavItem(FoldersPage, "Folders"));
        }

        if (_capabilities.Shares && sharing is not null)
        {
            _pages[SharingPage] = sharing;
            sidebar.Add(new NavItem(SharingPage, "Sharing"));
        }

        if (addons is not null)
        {
            _pages[AddonsPage] = addons;
            sidebar.Add(new NavItem(AddonsPage, "Addons"));
        }

        sidebar.Add(new NavItem(SettingsPage, "Settings"));
        _sidebar = sidebar;
        OfferAddonPages();
        if (guide is not null)
        {
            var targets = _pages.Keys.Where(key => key is not (MyRatingsPage or OtherMediaPage)).ToDictionary(key => key, key => (Action)(() => Navigate(key)));
            targets[GuideTopics.SearchTarget] = OpenSearch;
            guide.Connect(targets);
        }
        ReviewItem = new NavItem(ReviewPage, ReviewLabel(0));

        CurrentPage = _pages[HomePage];
        ShownPage = CurrentPage;
        NavItems[0].IsSelected = true;
        if (connection is not null) FollowConnection(connection, statusBar);

        statusBar.SettingsRequested += () => Navigate(SettingsPage);
        statusBar.SharingRequested += () => Navigate(SharingPage);
        statusBar.PropertyChanged += OnStatusBarChanged;
        library.Changed += OnLibraryChanged;
        if (titles.Ratings is { } ratings) ratings.Changed += OnLibraryChanged; // the pages load again with the new switches
        titles.Party?.RefreshRooms();
    }

    public StatusBarViewModel StatusBar { get; }

    /// <summary>The message after a title is put into a collection or taken out.</summary>
    public UndoNoticeViewModel CollectionNotice => _cards.Notice;

    /// <summary>The watch-together bar above every page. Null for a run without watch together.</summary>
    public PartyBarViewModel? Party => _titles.Party;

    public ActivityPanelViewModel Activity { get; }

    /// <summary>What stands in for a page the connection has left empty. Null on a PC that shows its own library.</summary>
    public ConnectionPanelViewModel? Connection { get; }

    /// <summary>The guide. Null for a viewer, whose app is the owner's library on another PC.</summary>
    public GuideViewModel? Guide { get; }

    /// <summary>The connection panel is showing in place of the page, which stays underneath.</summary>
    [ObservableProperty]
    public partial bool IsPageCovered { get; private set; }

    /// <summary>The Ctrl+F palette. It empties each time it opens.</summary>
    public SearchPaletteViewModel Search { get; }

    /// <summary>Sidebar entries below Search, in order. "My ratings" and "Other media" are among them while their addons are on.</summary>
    public ObservableCollection<NavItem> NavItems { get; } = [];

    /// <summary>
    /// The entry at the bottom of the sidebar that opens the review page. It shows only while <see cref="HasReview"/>,
    /// and its label carries the count.
    /// </summary>
    public NavItem ReviewItem { get; }

    /// <summary>The page that was opened last. The sidebar, Back and the keys follow it at once.</summary>
    [ObservableProperty]
    public partial ObservableObject CurrentPage { get; private set; }

    /// <summary>
    /// The page on screen. It becomes <see cref="CurrentPage"/> when that page's <see cref="PageViewModel.Arriving"/>
    /// completes, or after <see cref="ArrivalCap"/>, so a page is drawn with its data and the page before it never
    /// gives way to an empty one.
    /// </summary>
    [ObservableProperty]
    public partial ObservableObject ShownPage { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReview))]
    public partial int ReviewCount { get; private set; }

    public bool HasReview => ReviewCount > 0;

    /// <summary>The title whose page was opened last. Null until one was.</summary>
    public int? OpenTitleId { get; private set; }

    /// <summary>The Ctrl+F palette is open.</summary>
    [ObservableProperty]
    public partial bool IsSearchOpen { get; set; }

    [ObservableProperty]
    public partial bool IsActivityOpen { get; set; }

    /// <summary>Opens a page by its key (<see cref="HomePage"/>, <see cref="MoviesPage"/>, ...).</summary>
    [RelayCommand]
    private void Navigate(string page)
    {
        if (!_pages.TryGetValue(page, out var target)) return;

        Leave(target);
        // The sidebar opens the page, not what was open inside it.
        (target as CollectionsViewModel)?.CloseCollection();
        (target as OtherMediaViewModel)?.CloseGroup();
        CurrentPage = target;
        MarkSidebar(target);
        Arrive(target);
    }

    // Starts the loads of the page that just became the current one, and puts it on screen when they land.
    private void Arrive(PageViewModel page)
    {
        // The grids and Home may have changed behind the title page (a hidden title, a renamed one).
        if (_pages.ContainsValue(page)) page.Opened();
        else page.Arriving = page is TitleViewModel title ? title.OpenAsync() : page.RefreshAsync(); // built for one visit

        var arriving = page.Arriving;
        if (arriving.IsCompleted) ShownPage = page;
        else _ = ShowWhenArrivedAsync(page, arriving);
    }

    private async Task ShowWhenArrivedAsync(PageViewModel page, Task arriving)
    {
        try
        {
            await arriving.WaitAsync(ArrivalCap, _time);
        }
        catch (Exception)
        {
            // Too slow, or a load that failed: the page takes the screen as it is.
        }

        if (ReferenceEquals(page, CurrentPage)) ShownPage = page; // another page may have been opened meanwhile
    }

    // The page that was open goes into the history, which Back and Forward walk.
    private void Leave(PageViewModel next)
    {
        if (CurrentPage is PageViewModel current) _history.Leave(current, next);
    }

    private void MarkSidebar(PageViewModel page)
    {
        var key = _pages.FirstOrDefault(p => ReferenceEquals(p.Value, page)).Key;
        if (key is null) return; // a title or list page keeps the sidebar entry it was opened from

        foreach (var item in NavItems) item.IsSelected = item.Key == key;
        ReviewItem.IsSelected = ReviewItem.Key == key;
    }

    /// <summary>Settings, at what sets up the rating source: the TMDB or OMDb key, or the IMDb pack.</summary>
    internal void OpenRatingSources(GridRatings source)
    {
        Navigate(SettingsPage);
        (_pages[SettingsPage] as SettingsViewModel)?.Reveal(source switch
        {
            GridRatings.Tmdb => SettingsPart.TmdbKey,
            GridRatings.Imdb => SettingsPart.OmdbKey,
            _ => SettingsPart.ImdbPack,
        });
    }

    /// <summary>Opens the page of a library title.</summary>
    public void OpenTitle(int titleId)
    {
        ShowTitle(titleId, push: true);
    }

    /// <summary>
    /// Opens a library title the person found by searching. Searching for a show they have may be how they check it was
    /// not renewed, so the page asks the source about it instead of trusting what is stored.
    /// </summary>
    public void OpenTitleFromSearch(int titleId) => ShowTitle(titleId, confirmOnOpen: true, push: true);

    /// <summary>Opens the page of a TMDB title that is not in the library (an online search result).</summary>
    public void OpenOnlineTitle(int tmdbId, TitleKind kind)
    {
        var page = TitleViewModel.Online(tmdbId, kind, _titles, _titleNavigation);
        Leave(page);
        Show(page);
    }

    // A link on an Activity entry. The title page that is already open stays as it is.
    private void OpenActivityTarget(ActivityTarget target)
    {
        var open = CurrentPage as TitleViewModel;
        switch (target)
        {
            case ActivityTarget.LibraryTitle title when open?.ShowsLibraryTitle(title.TitleId) != true:
                OpenTitle(title.TitleId);
                break;
            case ActivityTarget.OnlineShow show when open?.ShowsOnlineTitle(show.TmdbId, TitleKind.Show) != true:
                OpenOnlineTitle(show.TmdbId, TitleKind.Show);
                break;
            case ActivityTarget.Archive:
                Navigate(ArchivePage);
                break;
            case ActivityTarget.Guide page:
                Guide?.OpenAt(page.Page);
                break;
        }
    }

    /// <summary>Opens the results page of a genre, person or decade picked in the search.</summary>
    public void OpenBrowse(BrowseTarget target) => OpenBrowse(target, picks: null);

    private void OpenBrowse(BrowseTarget target, FilterPicks? picks)
    {
        var page = new BrowseViewModel(target, _titles, _cards, OpenTitle, OpenOnlineTitle, GoBack);
        Leave(page);
        CurrentPage = page;
        // Read after the page before this one is left, since that one may be a results page too.
        if (picks is not null) page.Filters = page.Filters with { Panel = picks };
        else if (_keptFilters is { } kept && _time.GetUtcNow() - kept.LeftAt < KeepFiltersFor) page.Filters = kept.Filters;
        Arrive(page);
    }

    private void ReplaceTitle(int titleId) => ShowTitle(titleId);

    private void ShowTitle(int titleId, bool confirmOnOpen = false, bool push = false)
    {
        OpenTitleId = titleId;
        var page = new TitleViewModel(titleId, _titles, _titleNavigation) { ConfirmOnOpen = confirmOnOpen };
        if (push) Leave(page);
        Show(page);
    }

    // The page loads as it opens and again whenever the library changes.
    private void Show(TitleViewModel page)
    {
        CurrentPage = page;
        Arrive(page);
    }

    // The Back link of a title or results page: the page before it, or Home when it was the first.
    private void GoBack()
    {
        if (!Back()) Navigate(HomePage);
    }

    /// <summary>The back keys and the mouse's back button: the page's own Back link first, such as out of a collection, then the page before.</summary>
    public bool StepBack() => CurrentPage is PageViewModel page && page.GoBack() || Back();

    /// <summary>Returns to the page before this one. False when there is none.</summary>
    public bool Back() => CurrentPage is PageViewModel current && _history.Back(current) is { } page && Return(page);

    /// <summary>Goes to the page Back left. False when there is none.</summary>
    public bool Forward() => CurrentPage is PageViewModel current && _history.Forward(current) is { } page && Return(page);

    private bool Return(PageViewModel page)
    {
        CurrentPage = page;
        MarkSidebar(page);
        Arrive(page);
        return true;
    }

    // The player is started on the thread pool: finding the player and the file can touch a slow drive.
    private void PlayFile(int fileId) => _ = _titles.Launcher.PlayAsync(fileId);

    // A Home row's arrow. The list reads the library as it opens and again whenever the library changes.
    private void OpenList(ListKind kind)
    {
        var list = new ListViewModel(kind, _library, _hub, _posters, _actions, _capabilities, _cards, _titles.Ratings, _titles.Looks);
        Leave(list);
        CurrentPage = list;
        Arrive(list);
    }

    // The palette's "Show hidden items": the grid on screen if it is one, otherwise Movies.
    private void ShowHiddenItems()
    {
        var grid = CurrentPage as TitleGridViewModel ?? (TitleGridViewModel)_pages[MoviesPage];
        grid.ShowHidden = true;
        if (!ReferenceEquals(grid, CurrentPage)) Navigate(MoviesPage);
    }

    /// <summary>This PC has library folders to scan. The status bar offers it then.</summary>
    public bool CanRescan => _rescanAll is not null;

    /// <summary>The window is used again, maybe on another day than it was last: see <see cref="HomeViewModel.CheckDayAsync"/>.</summary>
    public void CheckDay() => _ = _home.CheckDayAsync();

    // The status bar's button and the palette's "Rescan library": one call on the thread pool. The scans report
    // through the status bar.
    [RelayCommand]
    private async Task RescanAsync()
    {
        if (_rescanAll is not { } rescan) return;

        try
        {
            await Task.Run(rescan);
        }
        catch (Exception e)
        {
            _hub.Log(ActivityLevel.Error, $"Couldn't rescan the library: {e.Message}", BackgroundQuery.FailureHint);
        }
    }

    [RelayCommand]
    private void OpenSearch() => IsSearchOpen = true;

    [RelayCommand]
    private void CloseSearch() => IsSearchOpen = false;

    [RelayCommand]
    private void ToggleActivity() => IsActivityOpen = !IsActivityOpen;

    partial void OnIsActivityOpenChanged(bool value) => StatusBar.IsActivityOpen = value;

    partial void OnIsSearchOpenChanged(bool value)
    {
        if (value)
        {
            Search.Open();
            if (_titles.HasOtherMedia) _ = _others?.RefreshAsync(); // what the search finds of it
        }
        else
        {
            Search.Leave();
        }
    }

    // Opens the Folders page with the folder picker over it.
    private void AddFolder()
    {
        Navigate(FoldersPage);
        (_pages.GetValueOrDefault(FoldersPage) as FoldersViewModel)?.AddFolderCommand.Execute(null);
    }

    private IReadOnlyList<OtherMediaHit> FindOthers(string text) => _others?.Find(text, id =>
    {
        Navigate(OtherMediaPage);
        _others.OpenGroup(id);
    }) ?? [];

    // The page on screen is closed when it leaves the screen. One that never got there is closed here.
    partial void OnCurrentPageChanged(ObservableObject oldValue, ObservableObject newValue)
    {
        if (!ReferenceEquals(oldValue, ShownPage)) Close(oldValue);
        if (oldValue is BrowseViewModel results) _keptFilters = (results.Filters, _time.GetUtcNow());
        Connection?.Follow(newValue);
    }

    partial void OnShownPageChanged(ObservableObject oldValue, ObservableObject newValue) => Close(oldValue);

    private void Close(ObservableObject? page)
    {
        (page as PageViewModel)?.Closed();

        // Settings is where the player is chosen.
        if (page is SettingsViewModel) _ = _cards.RefreshPlayersAsync();
    }

    // Home reloads even while hidden, and its newest-first list is the whole library, so its being empty answers for every page.
    private void FollowConnection(ConnectionPanelViewModel connection, StatusBarViewModel statusBar)
    {
        statusBar.ShowConnection(connection.StatusLine);
        IsPageCovered = connection.IsShown;
        connection.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ConnectionPanelViewModel.StatusLine)) statusBar.ShowConnection(connection.StatusLine);
            else if (e.PropertyName == nameof(ConnectionPanelViewModel.IsShown)) IsPageCovered = connection.IsShown;
        };
        _home.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(HomeViewModel.IsLoaded) or nameof(HomeViewModel.RecentlyAdded))
                connection.SetNothingShared(_home is { IsLoaded: true, NothingAdded: true });
        };
    }

    // The item hides at 0, so its label keeps the last count meanwhile. The review page stays open and shows its own empty text.
    partial void OnReviewCountChanged(int value)
    {
        if (value > 0) ReviewItem.Label = ReviewLabel(value);
    }

    internal static string ReviewLabel(int count) => count == 1 ? "1 needs review" : $"{count} need review";

    private void OnLibraryChanged()
    {
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Volatile.Write(ref _refreshQueued, 0);
            Refresh();
        });
    }

    // The page goes with the addon that keeps the ratings. Someone who was on it is taken Home.
    private void OfferAddonPages()
    {
        var shown = _sidebar.Where(item => item == _myRatings ? _titles.Ratings?.Mine is not null : item != _otherMedia || _titles.HasOtherMedia).ToList();
        if (shown.SequenceEqual(NavItems)) return;

        CollectionSync.Sync(NavItems, shown);
        if (_sidebar.Any(item => item.IsSelected && !shown.Contains(item))) Navigate(HomePage);
    }

    // Starts the loads and returns at once: every query runs on the thread pool (see BackgroundQuery).
    private void Refresh()
    {
        OfferAddonPages();
        if (_capabilities.ManagesFolders) _ = _reviewCount.RunAsync(_library.NeedsReviewCount, count => ReviewCount = count);
        _ = _cards.RefreshCollectionsAsync();
        _ = _cards.RefreshPlayersAsync();
        foreach (var page in _pages.Values)
        {
            if (page.RefreshesWhileHidden || ReferenceEquals(page, CurrentPage)) _ = page.RefreshAsync();
            else _ = page.LoadAheadAsync();
        }

        if (CurrentPage is PageViewModel open && !_pages.Values.Contains(open)) _ = open.RefreshAsync(); // a list or title page
    }

    // A library that can't be opened shows on Home and opens the activity panel, where the details are.
    private void OnStatusBarChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(StatusBarViewModel.LibraryErrorHint)) return;

        _home.LibraryError = StatusBar.LibraryErrorHint;
        if (StatusBar.LibraryErrorHint is not null) IsActivityOpen = true;
    }
}

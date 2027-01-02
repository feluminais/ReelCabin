using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>A page the sidebar opens.</summary>
public abstract class PageViewModel(string title) : ObservableObject
{
    public string Title { get; } = title;

    /// <summary>The page's last load failed. It counts only while the page has nothing to show.</summary>
    public bool LoadFailed { get; private set; }

    /// <summary>Where the page's list was scrolled to (pixels from the top), kept for the next time its view is built.</summary>
    public double ScrollOffset { get; set; }

    /// <summary>The same for the rows of cards on the page that scroll sideways, by the row's name (pixels from its start).</summary>
    public IDictionary<string, double> RowOffsets { get; } = new Dictionary<string, double>(StringComparer.Ordinal);

    /// <summary>
    /// Re-reads the library after it changed. Called on the UI thread. It must return at once, so pages load through
    /// a <see cref="BackgroundQuery"/>. The task completes when the new data is applied.
    /// </summary>
    public virtual Task RefreshAsync() => Task.CompletedTask;

    private Task? _firstLoad;
    private bool _behind;

    /// <summary>
    /// Called whenever the library changed while the page is closed and <see cref="RefreshesWhileHidden"/> is false.
    /// The page is behind the library from here on, so its next opening waits for its reload (see <see cref="ArriveAfter"/>).
    /// One that has not loaded yet may load now (see <see cref="LoadFirstAsync"/>), one load at a time: a scan reports
    /// many changes before the first load is in.
    /// </summary>
    public Task LoadAheadAsync()
    {
        _behind = true;
        return _firstLoad is { IsCompleted: false } ? _firstLoad : _firstLoad = LoadFirstAsync();
    }

    /// <summary>
    /// Starts the first load of a page that is cheap enough to read before it is opened, so it has its data when it
    /// is. Called while the page is closed, also after it has loaded.
    /// </summary>
    protected virtual Task LoadFirstAsync() => Task.CompletedTask;

    /// <summary>
    /// What the page's latest opening is still loading. The shell keeps the page before it on screen until this
    /// completes (see <see cref="MainWindowViewModel.ShownPage"/>), so the page is drawn with its data.
    /// </summary>
    public Task Arriving { get; protected internal set; } = Task.CompletedTask;

    /// <summary>
    /// For <see cref="Opened"/>: has the shell wait for <paramref name="reload"/> when the page has nothing to show
    /// yet or the library changed while it was closed. Otherwise the page is drawn at once with what it has.
    /// </summary>
    protected void ArriveAfter(bool loaded, Task reload)
    {
        Arriving = loaded && !_behind ? Task.CompletedTask : reload;
        _behind = false;
    }

    /// <summary>The sidebar just opened this page. Pages whose data can change without the library saying so (a drive plugged in, a player installed) reload here.</summary>
    public virtual void Opened()
    {
    }

    /// <summary>Another page replaced this one (it may come back through <see cref="Opened"/> or a refresh). Stop work only this page needs.</summary>
    public virtual void Closed()
    {
    }

    /// <summary>
    /// Whether a library change reloads the page while another page is open. A page that reloads in <see cref="Opened"/>
    /// anyway and is costly to load (a grid of thousands) says no.
    /// </summary>
    public virtual bool RefreshesWhileHidden => true;

    /// <summary>Does what the page's Back link does, for Escape and the other back keys. False when it has none.</summary>
    public virtual bool GoBack() => false;

    /// <summary>For a page's <see cref="BackgroundQuery"/> to call.</summary>
    protected void NoteLoadFailed()
    {
        LoadFailed = true;
        OnPropertyChanged(nameof(LoadFailed));
    }
}

/// <summary>
/// A page that shows what the server sent, so a viewer's connection panel can stand in for it. This is the one check for
/// a page with no data. A page that isn't one, such as Settings, stays open whatever the connection does.
/// </summary>
public interface IServerPage
{
    bool IsLoaded { get; }

    bool LoadFailed { get; }
}

/// <summary>What the poster pages can ask the shell to do. All run on the UI thread and return at once.</summary>
/// <param name="OpenTitle">Opens the title page.</param>
/// <param name="PlayFile">Resumes a file in the player.</param>
/// <param name="OpenList">Opens the full list behind a Home row.</param>
/// <param name="PlayTitle">Plays or resumes a title: a film's file, or a show's next episode. Null leaves Recently added posters opening the title page.</param>
/// <param name="Browse">Opens a results page with these picks in its filters.</param>
public sealed record PageActions(Action<int> OpenTitle, Action<int> PlayFile, Action<ListKind> OpenList, Action<int>? PlayTitle = null,
    Action<BrowseTarget, FilterPicks>? Browse = null);

public sealed record HomeShelfType(string Label, TitleKind? Kind);

/// <summary>
/// Home: the "Continue watching", "Recently added" and "Upcoming" rows, the first-run prompts when there is no folder ("Add a
/// folder", and "Add TMDB key" while there is no key), or why the library can't be opened. Nothing shows until the first load, which runs once the database is open.
/// </summary>
public sealed partial class HomeViewModel : PageViewModel, IServerPage, ICardPage
{
    public const int RowLimit = 20;

    public static IReadOnlyList<HomeShelfType> ShelfTypes { get; } =
        [new("All", null), new("Movies", TitleKind.Movie), new("Shows", TitleKind.Show)];

    private readonly ILibrary _library;
    private readonly PosterLoader _posters;
    private readonly PageActions _actions;
    private readonly Action _addFolder;
    private readonly Action _addKey;
    private readonly BackgroundQuery _query;
    private readonly ActivityHub _hub;
    private readonly CardMenu? _menu;
    private readonly RatingSwitches? _ratings;
    private readonly TimeProvider _time;
    private readonly ITimer _midnight;
    private IReadOnlyDictionary<string, PosterCardViewModel> _known = new Dictionary<string, PosterCardViewModel>();
    private DateOnly _shownDay;

    public HomeViewModel(
        ILibrary library, ActivityHub hub, PosterLoader posters, PageActions actions, Action addFolder, Action addKey,
        AppCapabilities? capabilities = null, CardMenu? menu = null, RatingSwitches? ratings = null, TimeProvider? time = null)
        : base("Home")
    {
        _library = library;
        _hub = hub;
        _posters = posters;
        _actions = actions;
        _addFolder = addFolder;
        _addKey = addKey;
        _menu = menu;
        _ratings = ratings;
        _time = time ?? TimeProvider.System;
        _midnight = _time.CreateTimer(_ => Dispatcher.UIThread.Post(() => _ = CheckDayAsync()), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _query = new BackgroundQuery(hub, "Home", NoteLoadFailed, capabilities);
        SyncStatus(hub.Current);
        _ = new StatusFeed(hub, SyncStatus);
    }

    public event Action<string?, int>? FocusRequested;

    public async Task AfterEditAsync(IReadOnlyList<PosterItemViewModel> items)
    {
        var from = items.Count > 0 ? items[0] : null;
        var place = from is PosterCardViewModel card
            ? new[] { ContinueWatching, RecentlyAdded, Upcoming }.Max(row => row.ToList().IndexOf(card))
            : 0;
        await RefreshAsync();
        FocusRequested?.Invoke(from?.Key, place);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoFolders), nameof(ShowRows), nameof(ShowKeyPrompt))]
    public partial bool IsLoaded { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoFolders), nameof(ShowRows), nameof(ShowKeyPrompt))]
    public partial bool HasNoFolders { get; private set; }

    /// <summary>What to do because the library could not be opened. Set by the shell. Null when it opened.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowError), nameof(ShowNoFolders), nameof(ShowRows), nameof(ShowKeyPrompt))]
    public partial string? LibraryError { get; set; }

    /// <summary>Neither a TMDB nor an OMDb key is saved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowKeyPrompt))]
    public partial bool HasNoKey { get; private set; }

    public bool ShowError => LibraryError is not null;

    public bool ShowNoFolders => !ShowError && IsLoaded && HasNoFolders;

    /// <summary>First run: no folder and no key. The key prompt goes away once a key is saved.</summary>
    public bool ShowKeyPrompt => ShowNoFolders && HasNoKey;

    public bool ShowRows => !ShowError && IsLoaded && !HasNoFolders;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ContinueEmptyText), nameof(ReserveContinueSpace))]
    public partial HomeShelfType ContinueType { get; set; } = ShelfTypes[0];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecentEmptyText), nameof(ReserveRecentSpace))]
    public partial HomeShelfType RecentType { get; set; } = ShelfTypes[0];

    public string ContinueEmptyText => ContinueType.Kind switch
    {
        TitleKind.Movie => "No movies in progress",
        TitleKind.Show => "No shows in progress",
        _ => "Nothing in progress",
    };

    public string RecentEmptyText => RecentType.Kind switch
    {
        TitleKind.Movie => "No movies added yet",
        TitleKind.Show => "No shows added yet",
        _ => "Nothing added yet",
    };

    partial void OnContinueTypeChanged(HomeShelfType value)
    {
        if (IsLoaded) _ = RefreshAsync();
    }

    partial void OnRecentTypeChanged(HomeShelfType value)
    {
        if (IsLoaded) _ = RefreshAsync();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NothingInProgress), nameof(ReserveContinueSpace))]
    public partial IReadOnlyList<PosterCardViewModel> ContinueWatching { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NothingAdded), nameof(ShowNothingAdded), nameof(ShowBusy), nameof(ReserveRecentSpace))]
    public partial IReadOnlyList<PosterCardViewModel> RecentlyAdded { get; private set; } = [];

    /// <summary>The shows with an episode out today or in the next two weeks. The row is there only while it has one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpcoming))]
    public partial IReadOnlyList<PosterCardViewModel> Upcoming { get; private set; } = [];

    public bool HasUpcoming => Upcoming.Count > 0;

    /// <summary>"Scanning folders…" or "Identifying 3 files…" while the library is filling. Null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNothingAdded), nameof(ShowBusy))]
    public partial string? BusyTitle { get; private set; }

    public string BusyLine => LibraryBusy.Line;

    public bool NothingInProgress => ContinueWatching.Count == 0;

    public bool ReserveContinueSpace => !NothingInProgress || ContinueType.Kind is not null;

    public bool NothingAdded => RecentlyAdded.Count == 0;

    public bool ReserveRecentSpace => !NothingAdded || RecentType.Kind is not null;

    /// <summary>"Recently added" is empty and nothing is on its way.</summary>
    public bool ShowNothingAdded => NothingAdded && BusyTitle is null;

    /// <summary>"Recently added" is empty because the scan or identification has not got there yet.</summary>
    public bool ShowBusy => NothingAdded && BusyTitle is not null;

    [RelayCommand]
    private void AddFolder() => _addFolder();

    [RelayCommand]
    private void AddKey() => _addKey();

    /// <summary>The arrow next to "Continue watching": every in-progress item.</summary>
    [RelayCommand]
    private void OpenContinueAll() => _actions.OpenList(ListKind.ContinueWatching);

    /// <summary>The arrow next to "Recently added": the whole library, newest first.</summary>
    [RelayCommand]
    private void OpenRecentAll() => _actions.OpenList(ListKind.RecentlyAdded);

    private void SyncStatus(StatusSnapshot status)
    {
        HasNoKey = status.KeyState == KeyState.Missing;
        BusyTitle = LibraryBusy.Title(status);
    }

    // Before the first load the database may not be open yet. That load comes with the first library change.
    public override void Opened()
    {
        if (IsLoaded) _ = RefreshAsync();
    }

    // The clock of this PC, also for a library on another one: "Today" is the day the person in front of it has.
    private DateOnly Today => DateOnly.FromDateTime(_time.GetLocalNow().DateTime);

    /// <summary>
    /// Reloads when the day is no longer the one the Upcoming row was made for. A timer calls it at midnight, and the
    /// window when it is used again, since a timer stands still while the PC sleeps.
    /// </summary>
    public Task CheckDayAsync()
    {
        if (!IsLoaded) return Task.CompletedTask;
        if (Today != _shownDay) return RefreshAsync();

        WaitForMidnight();
        return Task.CompletedTask;
    }

    private void WaitForMidnight()
    {
        var midnight = _shownDay.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var wait = new DateTimeOffset(midnight, _time.LocalTimeZone.GetUtcOffset(midnight)) - _time.GetUtcNow();
        _midnight.Change(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    public override Task RefreshAsync()
    {
        var known = _known;
        var continueKind = ContinueType.Kind;
        var recentKind = RecentType.Kind;
        var today = Today;
        return _query.RunAsync(() => Load(known, continueKind, recentKind, today), data =>
        {
            HasNoFolders = data.NoFolders;
            if (!PosterCards.SameCards(ContinueWatching, data.ContinueWatching)) ContinueWatching = data.ContinueWatching;
            if (!PosterCards.SameCards(RecentlyAdded, data.RecentlyAdded)) RecentlyAdded = data.RecentlyAdded;
            if (!PosterCards.SameCards(Upcoming, data.Upcoming)) Upcoming = data.Upcoming;
            _known = PosterCards.Index(data.ContinueWatching.Concat(data.RecentlyAdded).Concat(data.Upcoming));
            _shownDay = today;
            WaitForMidnight();
            IsLoaded = true;
        });
    }

    // Thread pool. Folders() checks each folder's path, which can take seconds on a sleeping or network drive.
    private HomeData Load(
        IReadOnlyDictionary<string, PosterCardViewModel> known, TitleKind? continueKind, TitleKind? recentKind, DateOnly today)
    {
        if (_library.Folders().Count == 0) return new HomeData(true, [], [], []);

        var visible = _ratings?.Current ?? RatingVisibility.All;
        var playing = PosterCards.Build(_library.ContinueWatching(RowLimit, continueKind), known,
            item => WithMenu(PosterCardViewModel.For(item, _posters, card => _actions.PlayFile(card.FileId!.Value),
                    card => _actions.OpenTitle(card.TitleId))
                .Limit(visible, RatingPlace.ContinueWatching)));
        var added = PosterCards.Build(_library.RecentlyAdded(RowLimit, recentKind), known,
            card => WithMenu(PosterCardViewModel.Recent(card, _posters, _actions, c => PosterCards.Dismiss(_library, _hub, c.TitleId),
                    waiting: _hub.Current.IdentificationPause)
                .Limit(visible, RatingPlace.RecentlyAdded)));
        var coming = PosterCards.Build(_library.Upcoming(today, RowLimit), known,
            item => WithMenu(PosterCardViewModel.For(item, today, _posters, card => _actions.OpenTitle(card.TitleId))
                .Limit(visible, RatingPlace.Cards)));
        return new HomeData(false, playing, added, coming);
    }

    private PosterCardViewModel WithMenu(PosterCardViewModel card)
    {
        if (_menu is { } menu) card.Menu = () => menu.ForCard(card, this);
        return card;
    }

    private sealed record HomeData(
        bool NoFolders, IReadOnlyList<PosterCardViewModel> ContinueWatching, IReadOnlyList<PosterCardViewModel> RecentlyAdded,
        IReadOnlyList<PosterCardViewModel> Upcoming);
}

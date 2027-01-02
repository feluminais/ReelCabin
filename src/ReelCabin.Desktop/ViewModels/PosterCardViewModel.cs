using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// One poster card: a title in a grid or row, a Continue watching or Upcoming entry, or a picture to choose. The poster is found
/// only when the card is shown (<see cref="RequestPoster"/>) and the request is dropped when the card goes away
/// (<see cref="CancelPoster"/>).
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "ResolveAsync disposes the cancellation source it is given.")]
public sealed partial class PosterCardViewModel : PosterItemViewModel, ISelectableItem
{
    private readonly PosterLoader _loader;
    private readonly Action<PosterCardViewModel> _open;
    private readonly Action<PosterCardViewModel>? _remove;
    private readonly Action<PosterCardViewModel>? _openTitle;
    private readonly bool _isDimmed;
    private CancellationTokenSource? _request;

    private PosterCardViewModel(
        object source, string key, int titleId, int? fileId, string name, string? subtitle, string? detail,
        string? posterPath, double progress, bool isDimmed, PosterLoader loader, Action<PosterCardViewModel> open,
        Action<PosterCardViewModel>? remove = null, Action<PosterCardViewModel>? openTitle = null)
        : base(source, key, name)
    {
        _remove = remove;
        _openTitle = openTitle;
        TitleId = titleId;
        FileId = fileId;
        Subtitle = subtitle;
        Detail = detail;
        PosterPath = posterPath;
        Progress = progress;
        _isDimmed = isDimmed;
        _loader = loader;
        _open = open;
    }

    public int TitleId { get; }

    /// <summary>The file a Continue watching card plays. Null for a title card.</summary>
    public int? FileId { get; }

    /// <summary>A click on the poster starts a file rather than opening the title page.</summary>
    public bool CanPlay => FileId is not null || (_openTitle is not null && State.CanPlay);

    public TitleKind Kind { get; private init; }

    /// <summary>What can be done with the title, for the menu.</summary>
    public CardState State { get; private init; } = new(false, false, false, false, false, false);

    /// <summary>The title is listed only because hidden titles are shown.</summary>
    public bool IsHidden { get; private init; }

    public string? Subtitle { get; }

    /// <summary>The episode label drawn on the poster of a card that stands for an episode ("S01E04"). Null for movies and other cards.</summary>
    public string? EpisodeBadge => Source switch
    {
        ContinueItem item => item.EpisodeLabel,
        UpcomingEpisode coming => coming.EpisodeLabel,
        ReelCabin.Addons.Rating { Key: { Season: { } season, Episode: { } number } } => MyRatingViewModel.CodeOf(season, number),
        _ => null,
    };

    public bool HasEpisodeBadge => !string.IsNullOrEmpty(EpisodeBadge);

    /// <summary>The muted line under a poster tile. Null on Continue watching cards, where a show's episode sits on the poster.</summary>
    public string? TileSubtitle => Source is ContinueItem ? null : Subtitle;

    public string? TileSubtitleWithEpisodeCount
    {
        get
        {
            var count = Source switch
            {
                _ when SaysProgress => null,
                TitleCard { Kind: TitleKind.Show } card => card.Facts?.EpisodeCount,
                WatchlistEntry { Kind: TitleKind.Show } saved => saved.Facts?.EpisodeCount ?? _loadedEpisodes,
                SearchCandidate { Kind: TitleKind.Show } hit => hit.ShowEpisodes ?? _loadedEpisodes,
                _ => null,
            };
            var subtitle = TileSubtitle;
            return count is > 0
                ? Append(subtitle, count == 1 ? "1 episode" : $"{count.Value.ToString("N0", CultureInfo.CurrentCulture)} episodes")
                : subtitle;
        }
    }

    /// <summary>What a screen reader says for the card. In Upcoming it is also the episode and the day, which the row is there for.</summary>
    public string SpokenName => Source is UpcomingEpisode ? $"{Name}, {EpisodeBadge}, {Subtitle}" : Name;

    /// <summary>A second muted line in list rows ("Added 3 Mar 2026").</summary>
    public string? Detail { get; }

    public string? PosterPath { get; }

    /// <summary>How far through the file the viewer is, 0 to 1; 0 hides the bar.</summary>
    public double Progress { get; }

    /// <summary>Hidden or missing: drawn faded.</summary>
    public override bool IsDimmed => _isDimmed;

    public override bool IsLookingForPoster => _request is not null;

    public bool HasProgress => Progress > 0;

    public bool HasSubtitle => !string.IsNullOrEmpty(Subtitle);

    /// <summary>The ratings on the card, each with its source, the one shown first leading.</summary>
    public IReadOnlyList<RatingPick> Ratings { get; private set; } = [];

    public bool HasRatings => Ratings.Count > 0;

    public bool HasDetail => !string.IsNullOrEmpty(Detail);

    /// <summary>The cached image file, once found. Null shows the placeholder.</summary>
    [ObservableProperty]
    public partial string? PosterLocalPath { get; private set; }

    /// <summary>Part of the page's selection (or the chosen picture of a picker).</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>A Recently added card can be taken off the list.</summary>
    public bool CanRemove => _remove is not null;

    /// <summary>Clicking the poster: plays on a Continue watching or Recently added card, opens the title page on any other.</summary>
    protected override void OnOpen() => (CanPlay ? _open : _openTitle ?? _open)(this);

    /// <summary>Clicking the name and subtitle: always the title page, as if the title were opened from Movies or Shows.</summary>
    [RelayCommand]
    private void OpenTitle() => (_openTitle ?? _open)(this);

    /// <summary>Takes the title off Recently added.</summary>
    [RelayCommand]
    private void Remove() => _remove?.Invoke(this);

    public override IReadOnlyList<MenuEntry> MenuEntries() =>
        Menu is not null ? Menu()
        : CanRemove ? [new MenuEntry(CardMenu.RemoveFromRecent, () => { RemoveCommand.Execute(null); return Task.CompletedTask; })]
        : [];

    /// <summary>A Recently added card: the poster plays the title (a film, or a show's next episode) and the text opens its page.</summary>
    /// <param name="remove">Takes the card off Recently added.</param>
    public static PosterCardViewModel Recent(
        TitleCard card, PosterLoader loader, PageActions actions, Action<PosterCardViewModel> remove, bool withDate = false,
        MetadataProblem? waiting = null) =>
        actions.PlayTitle is { } play
            ? For(card, loader, c => play(c.TitleId), withDate, waiting, remove, c => actions.OpenTitle(c.TitleId))
            : For(card, loader, c => actions.OpenTitle(c.TitleId), withDate, waiting, remove);

    /// <param name="waiting">What identification waits for, which a title with no match yet names in its subtitle.</param>
    /// <param name="remove">Takes the card off its list, Recently added. Null where a card can't be taken off.</param>
    /// <param name="openTitle">The text's click when the poster plays. Null when both open the title page.</param>
    /// <param name="note">Goes last in the subtitle: the part a person had in it ("Voice-over").</param>
    public static PosterCardViewModel For(
        TitleCard card, PosterLoader loader, Action<PosterCardViewModel> open, bool withDate = false, MetadataProblem? waiting = null,
        Action<PosterCardViewModel>? remove = null, Action<PosterCardViewModel>? openTitle = null, string? note = null) =>
        new(card, $"t{card.TitleId}", card.TitleId, null, card.Name, Append(TitleSubtitle(card, waiting), note),
            withDate ? "Added " + card.DateAdded.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture) : null,
            card.PosterPath, 0, card.Hidden || card.Missing, loader, open, remove, openTitle)
        {
            Kind = card.Kind,
            IsHidden = card.Hidden,
            Ratings = RatingsOf(card),
            State = StateOf(card),
        };

    private static IReadOnlyList<RatingPick> RatingsOf(TitleCard card) => card.Offline
        ? []
        : RatingProjection.Of(card.Rating, card.RatingFrom, card.TmdbRating, card.ImdbRating, card.TmdbVotes, card.ImdbVotes);

    private static CardState StateOf(TitleCard card) =>
        card.State ?? new CardState(!card.Missing, false, false, false, !card.Missing, false);

    /// <summary>A picture alone, such as a collection's photo: it opens nothing. Without a path it shows the placeholder.</summary>
    public static PosterCardViewModel Picture(string? posterPath, string name, PosterLoader loader) =>
        new(posterPath ?? "", $"p{posterPath}", 0, null, name, null, null, posterPath, 0, false, loader, _ => { });

    public static PosterCardViewModel For(
        ContinueItem item, PosterLoader loader, Action<PosterCardViewModel> open, Action<PosterCardViewModel>? openTitle = null) =>
        new(item, $"f{item.FileId}", item.TitleId, item.FileId, item.TitleName, ContinueSubtitle(item), null,
            item.PosterPath, item.IsNext ? 0 : StartedProgress(item), item.Missing, loader, open, openTitle: openTitle)
        {
            Kind = item.Kind,
            Ratings = RatingProjection.Of(item.Rating, item.RatingFrom, item.TmdbRating, item.ImdbRating, item.TmdbVotes, item.ImdbVotes),
            State = item.State ?? new CardState(!item.Missing, !item.IsNext, false, false, !item.Missing, false),
        };

    /// <summary>A card of Home's Upcoming row: the show, the episode on its poster and the day under it. Nothing is there to play yet, so it opens the show's page.</summary>
    /// <param name="today">The day the card is shown on.</param>
    public static PosterCardViewModel For(UpcomingEpisode item, DateOnly today, PosterLoader loader, Action<PosterCardViewModel> open) =>
        new(item, $"u{item.Show.TitleId}", item.Show.TitleId, null, item.Show.Name, AirDay.Text(item.AirDate, today), null,
            item.Show.PosterPath, 0, item.Show.Missing, loader, open)
        {
            Kind = item.Show.Kind,
            Ratings = RatingsOf(item.Show),
            State = StateOf(item.Show),
        };

    /// <summary>
    /// Takes off the card the ratings whose source or place is switched off, and the icons that are. For the card's
    /// making, before it is shown.
    /// </summary>
    internal PosterCardViewModel Limit(RatingVisibility visible, RatingPlace place = RatingPlace.Elsewhere)
    {
        Ratings = visible.Shown(Ratings, place);

        return this;
    }

    /// <summary>A poster to choose, with a few words under it.</summary>
    public static PosterCardViewModel Picture(string posterPath, string? caption, PosterLoader loader, Action<PosterCardViewModel> choose) =>
        new(posterPath, "p" + posterPath, 0, null, caption ?? "", null, null, posterPath, 0, false, loader, choose);

    /// <summary>The least a started file's bar shows, so a file opened for a moment (or with no known length) still looks started.</summary>
    internal const double MinStartedProgress = 0.03;

    private static double StartedProgress(ContinueItem item)
    {
        var ratio = item.DurationS > 0 ? item.PositionS / item.DurationS : 0;
        return Math.Clamp(ratio, MinStartedProgress, 1);
    }

    public override void RequestPoster()
    {
        if (_lookup is { } lookup && _detailsRequest is null && lookup.Needed())
            DetailsTask = LoadSearchDetailsAsync(lookup.Run, _detailsRequest = new CancellationTokenSource());

        if (PosterPath is null || PosterLocalPath is not null || _request is not null) return;

        var request = _request = new CancellationTokenSource();
        _ = ResolveAsync(PosterPath, request);
    }

    public override void CancelPoster()
    {
        _detailsRequest?.Cancel();
        _detailsRequest = null;
        _request?.Cancel();
        _request = null;
    }

    /// <summary>Nothing on the card would look different.</summary>
    internal bool ShowsSameAs(PosterCardViewModel other) =>
        Source.Equals(other.Source) && Subtitle == other.Subtitle && Ratings.SequenceEqual(other.Ratings)
        && MyRating == other.MyRating && MyRatingBadge == other.MyRatingBadge;

    /// <summary>Takes over a poster already found for the same picture, so a rebuilt card doesn't flash the placeholder.</summary>
    internal void Inherit(PosterCardViewModel previous)
    {
        if (previous.PosterLocalPath is not null && previous.PosterPath == PosterPath) PosterLocalPath = previous.PosterLocalPath;
    }

    private async Task ResolveAsync(string posterPath, CancellationTokenSource request)
    {
        string? local = null;
        try
        {
            local = await _loader.LoadAsync(posterPath, request.Token); // resumes on the UI thread
        }
        catch (OperationCanceledException)
        {
        }

        if (!request.IsCancellationRequested) PosterLocalPath = local;
        if (ReferenceEquals(_request, request)) _request = null;
        request.Dispose();
    }

    private static string? TitleSubtitle(TitleCard card, MetadataProblem? waiting)
    {
        if (card.Offline) return NotIdentified.Label(card.LeftUnmatched ? null : waiting);
        if (card.Year is not { } year) return null;
        return card.EndYear is { } end && end != year ? $"{year}–{end}" : year.ToString(CultureInfo.InvariantCulture);
    }

    private static string? ContinueSubtitle(ContinueItem item)
    {
        var episode = item.EpisodeLabel is null ? item.EpisodeName : item.EpisodeName is null ? item.EpisodeLabel : $"{item.EpisodeLabel} · {item.EpisodeName}";
        return item.IsNext && episode is not null ? "Next: " + episode : episode;
    }
}

/// <summary>Builds the cards of a list, keeping the previous card for every record that didn't change and shows the same ratings.</summary>
internal static class PosterCards
{
    /// <summary>The list refreshes from the library's <c>Changed</c>, so nothing waits for the result.</summary>
    public static void Dismiss(ILibrary library, ActivityHub hub, int titleId) =>
        _ = BackgroundWrite.RunAsync(hub, "remove it from Recently added", () => library.DismissRecent(titleId));

    public static List<PosterCardViewModel> Build<T>(
        IReadOnlyList<T> records, IReadOnlyDictionary<string, PosterCardViewModel> previous, Func<T, PosterCardViewModel> create)
    {
        var cards = new List<PosterCardViewModel>(records.Count);
        foreach (var record in records)
        {
            var card = create(record);
            if (previous.TryGetValue(card.Key, out var old))
            {
                if (old.ShowsSameAs(card)) card = old;
                else card.Inherit(old);
            }

            cards.Add(card);
        }

        return cards;
    }

    /// <summary>The same items in the same order.</summary>
    public static bool SameCards(IReadOnlyList<PosterItemViewModel> a, IReadOnlyList<PosterItemViewModel> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (!ReferenceEquals(a[i], b[i])) return false;
        }

        return true;
    }

    public static Dictionary<string, PosterCardViewModel> Index(IEnumerable<PosterCardViewModel> cards)
    {
        var index = new Dictionary<string, PosterCardViewModel>();
        foreach (var card in cards) index[card.Key] = card;
        return index;
    }
}

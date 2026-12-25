using System.Globalization;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>Cards for titles that need no file: watchlist entries and TMDB results.</summary>
public sealed partial class PosterCardViewModel
{
    private FilterSubject? _subject;
    private int? _loadedEpisodes;
    private static readonly SemaphoreSlim DetailSlots = new(3);
    private (Func<bool> Needed, Func<CancellationToken, Task> Run)? _lookup;
    private CancellationTokenSource? _detailsRequest;
    internal Task DetailsTask { get; private set; } = Task.CompletedTask;

    /// <param name="episodeCounts">Whether tiles show how many episodes a series has. Asked each time the card comes on screen.</param>
    internal void PrepareSearchResult(ISearchService search, RatingVisibility visible, Func<bool> episodeCounts)
    {
        if (Source is SearchCandidate hit)
            LookupMissing(search, hit.TmdbId, hit.Kind, hit.ShowEpisodes, Ratings, visible, Apply, episodeCounts, RatingPlace.Cards);
        else if (Source is WatchlistEntry saved)
            LookupMissing(search, saved.TmdbId, saved.Kind, saved.Facts?.EpisodeCount, Ratings, visible, Apply, episodeCounts, RatingPlace.Cards);

        void Apply(IReadOnlyList<RatingPick> scores, int? episodes)
        {
            _loadedEpisodes = episodes;
            if (!HasRatings) Ratings = visible.Shown(scores, RatingPlace.Cards);
            OnPropertyChanged(nameof(Ratings));
            OnPropertyChanged(nameof(HasRatings));
            OnPropertyChanged(nameof(TileSubtitleWithEpisodeCount));
        }
    }

    // A credit's Episodes counts appearances. Only title details give the series total.
    internal void LookupMissing(ISearchService search, int id, TitleKind kind, int? episodes,
        IReadOnlyList<RatingPick> ratings, RatingVisibility visible, Action<IReadOnlyList<RatingPick>, int?> apply,
        Func<bool>? episodeCounts = null, RatingPlace place = RatingPlace.Elsewhere)
    {
        var lacksCount = kind == TitleKind.Show && episodes is not > 0;
        var lacksRating = visible.ShowsAnySourceIn(place) && !ratings.Any(r => visible.Allows(r.Source, place));
        if (!lacksCount && !lacksRating) return;

        _lookup = (() => lacksRating || episodeCounts?.Invoke() != false, async ct =>
        {
            var answer = await Task.Run(() => search.GetOnlineDetailsAsync(id, kind, ct), ct);
            if (ct.IsCancellationRequested || answer.Value is not { } details) return;
            apply(RatingProjection.Of(details.Rating, details.RatingFrom, details.TmdbRating,
                details.ImdbRating, details.TmdbVotes, details.ImdbVotes), details.Facts?.EpisodeCount);
        });
    }

    private async Task LoadSearchDetailsAsync(Func<CancellationToken, Task> lookup, CancellationTokenSource request)
    {
        var ct = request.Token;
        try
        {
            // Skip cards that pass through during scrolling or while typing.
            await Task.Delay(250, ct);
            await DetailSlots.WaitAsync(ct);
            try { await lookup(ct); }
            finally { DetailSlots.Release(); }
            if (!ct.IsCancellationRequested) _lookup = null;
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("Search details unavailable: {0}", error.Message);
        }
        finally
        {
            if (ReferenceEquals(_detailsRequest, request)) _detailsRequest = null;
            request.Dispose();
        }
    }

    /// <summary>What the filters look at. Null for a Continue watching card.</summary>
    public FilterSubject? Subject => _subject ??= Source switch
    {
        TitleCard card => FilterSubject.Of(card),
        WatchlistEntry entry => FilterSubject.Of(entry),
        SearchCandidate candidate => FilterSubject.Of(candidate),
        _ => null,
    };

    /// <param name="listed">Says "Saved" under the name, where entries stand among other titles.</param>
    public static PosterCardViewModel For(
        WatchlistEntry entry, PosterLoader loader, Action<PosterCardViewModel> open, Action<PosterCardViewModel> remove,
        bool listed = false, string? note = null)
    {
        var mark = listed ? "Saved" : entry.LibraryTitleId is not null ? "Downloaded" : null;
        return new(entry, Invariant($"w{entry.Kind}{entry.TmdbId}"), entry.LibraryTitleId ?? 0, null, entry.Name,
            Append(Join(mark, YearAndKind(entry.Year, entry.Kind)), note), null, entry.PosterPath, 0, false, loader, open, remove)
        {
            Ratings = RatingProjection.Of(entry.Rating, entry.RatingFrom, entry.TmdbRating, entry.ImdbRating, entry.TmdbVotes, entry.ImdbVotes),
        };
    }

    /// <summary>An online result that is neither in the library nor on the watchlist, under a heading that says so.</summary>
    /// <param name="note">Goes last in the subtitle: the part a person had in it ("Voice-over").</param>
    public static PosterCardViewModel For(
        SearchCandidate candidate, PosterLoader loader, Action<PosterCardViewModel> open, string? note = null) =>
        new(candidate, Invariant($"o{candidate.Kind}{candidate.TmdbId}"), 0, null, candidate.Name,
            Append(YearAndKind(candidate.Year, candidate.Kind), note), null, candidate.PosterPath, 0, false, loader, open)
        {
            Ratings = RatingProjection.Of(candidate.Rating, candidate.RatingFrom, candidate.TmdbRating, candidate.ImdbRating,
                candidate.VoteCount, candidate.ImdbVotes),
        };

    private static string YearAndKind(int? year, TitleKind kind) =>
        Join(year?.ToString(CultureInfo.InvariantCulture), kind == TitleKind.Movie ? "Movie" : "Show");

    private static string Join(string? first, string second) => first is null ? second : first + " · " + second;

    private static string? Append(string? first, string? last) => last is null ? first : Join(first, last);

    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);
}

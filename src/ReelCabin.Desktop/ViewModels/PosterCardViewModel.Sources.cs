using System.Globalization;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>Cards for titles that need no file: watchlist entries and TMDB results.</summary>
public sealed partial class PosterCardViewModel
{
    private FilterSubject? _subject;

    /// <summary>What the filters look at. Null for a Continue watching card.</summary>
    public FilterSubject? Subject => _subject ??= Source switch
    {
        TitleCard card => FilterSubject.Of(card),
        WatchlistEntry entry => FilterSubject.Of(entry),
        SearchCandidate candidate => FilterSubject.Of(candidate),
        _ => null,
    };

    /// <param name="listed">Says "Watchlist" under the name, where entries stand among other titles.</param>
    public static PosterCardViewModel For(
        WatchlistEntry entry, PosterLoader loader, Action<PosterCardViewModel> open, Action<PosterCardViewModel> remove,
        bool listed = false, string? note = null)
    {
        var mark = listed ? "Watchlist" : entry.LibraryTitleId is not null ? "Downloaded" : null;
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

using System.Globalization;
using ReelCabin.Core.Identification;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Library;

/// <summary>What a filter or a facet looks at: a library title, watchlist entry or online candidate.</summary>
/// <param name="Downloaded">Its files are on this PC.</param>
/// <param name="Watched">A watched movie, or a watched show (see <see cref="TitleCard.Watched"/>).</param>
/// <param name="Started">Not watched, but a file of it was played part-way or watched.</param>
/// <param name="SeenKnown">The source knows whether the title has been watched or started.</param>
public sealed record FilterSubject(
    string Name, TitleKind Kind, int? Year, double? Rating, TitleFacts? Facts, bool Downloaded = true, bool Watched = false,
    bool Started = false, bool SeenKnown = true)
{
    public bool WatchlistOnly { get; init; }

    public static FilterSubject Of(TitleCard card) =>
        new(card.Name, card.Kind, card.Year, card.Rating, card.Facts, !card.Missing, card.Watched,
            !card.Watched && card.State is { } state && (state.AnyWatched || state.Resumes));

    public static FilterSubject Of(WatchlistEntry entry) =>
        new(entry.Name, entry.Kind, entry.Year, entry.Rating, entry.Facts, entry.LibraryTitleId is not null, SeenKnown: false)
        { WatchlistOnly = entry.LibraryTitleId is null };

    public static FilterSubject Of(SearchCandidate candidate) =>
        new(candidate.Name, candidate.Kind, candidate.Year, candidate.Rating, null, Downloaded: false, SeenKnown: false);
}

public enum RuntimeBand { UpTo30, UpTo60, UpTo90, UpTo120, Over120 }

/// <summary>How far a title has been watched. Each title is in exactly one.</summary>
public enum WatchState { Unwatched, Started, Watched }

/// <summary>
/// The filters of a poster grid. A null field filters nothing, and all the others must match. A title whose year,
/// rating, facts or watch state are unknown does not match a filter that asks about them.
/// </summary>
/// <param name="Text">Part of the name, ignoring case, accents and punctuation.</param>
/// <param name="Decade">The first year of the decade, such as 1990.</param>
/// <param name="YearFrom">The first included year.</param>
/// <param name="YearTo">The last included year.</param>
public sealed record TitleFilter(
    string? Text = null,
    TitleKind? Kind = null,
    string? Genre = null,
    string? Actor = null,
    string? Director = null,
    int? Decade = null,
    double? MinRating = null,
    RuntimeBand? Runtime = null,
    string? Language = null,
    bool DownloadedOnly = false,
    WatchState? Seen = null,
    int? YearFrom = null,
    int? YearTo = null)
{
    /// <summary>Tags the title has to have, every one of them.</summary>
    public IReadOnlyList<TitleTag> Tags { get; init; } = [];

    public bool Matches(FilterSubject subject)
    {
        ArgumentNullException.ThrowIfNull(subject);

        if (Kind is { } kind && subject.Kind != kind) return false;
        if (DownloadedOnly && !subject.Downloaded) return false;
        if (Seen is { } seen && (!subject.SeenKnown || StateOf(subject) != seen)) return false;
        if (Decade is { } decade && DecadeOf(subject.Year) != decade) return false;
        if ((YearFrom is not null || YearTo is not null) && subject.Year is not { } year) return false;
        if (YearFrom is { } from && subject.Year < from) return false;
        if (YearTo is { } to && subject.Year > to) return false;
        if (MinRating is { } min && !(subject.Rating >= min)) return false;
        if (Genre is not null && subject.Facts?.Genres.Contains(Genre, StringComparer.OrdinalIgnoreCase) != true) return false;
        if (Actor is not null && !HasPerson(subject.Facts?.Cast, Actor)) return false;
        if (Director is not null && !HasPerson(subject.Facts?.Directors, Director)) return false;
        if (Language is not null && !string.Equals(subject.Facts?.Language, Language, StringComparison.OrdinalIgnoreCase)) return false;
        if (Runtime is { } band && !InBand(subject.Facts?.RuntimeMin, band)) return false;
        if (!Tags.All(tag => TitleTags.Has(subject.Facts, tag))) return false;

        if (string.IsNullOrWhiteSpace(Text)) return true;
        if (subject.Name.Contains(Text.Trim(), StringComparison.OrdinalIgnoreCase)) return true;

        var typed = TitleNormalizer.Normalize(Text);
        return typed.Length > 0 && TitleNormalizer.Normalize(subject.Name).Contains(typed, StringComparison.Ordinal);
    }

    /// <summary>
    /// What a title has to match to match both filters. Null when the two cannot be one filter: they name different
    /// people, decades, languages or lengths.
    /// </summary>
    public TitleFilter? And(TitleFilter other)
    {
        ArgumentNullException.ThrowIfNull(other);

        static bool Clash<T>(T? one, T? two) => one is not null && two is not null && !Equals(one, two);

        if (Clash(Kind, other.Kind) || Clash(Actor, other.Actor) || Clash(Director, other.Director) || Clash(Decade, other.Decade)
            || Clash(Runtime, other.Runtime) || Clash(Language, other.Language) || Clash(Seen, other.Seen) || Clash(Text, other.Text))
        {
            return null;
        }

        var tags = Tags.Concat(other.Tags);
        if (Clash(Genre, other.Genre)) tags = tags.Append(new TitleTag(TitleFields.Genres, other.Genre!));
        return new TitleFilter(
            Text ?? other.Text, Kind ?? other.Kind, Genre ?? other.Genre, Actor ?? other.Actor, Director ?? other.Director,
            Decade ?? other.Decade, MinRating is { } min && other.MinRating is { } most ? Math.Max(min, most) : MinRating ?? other.MinRating,
            Runtime ?? other.Runtime, Language ?? other.Language, DownloadedOnly || other.DownloadedOnly, Seen ?? other.Seen,
            YearFrom is { } from && other.YearFrom is { } later ? Math.Max(from, later) : YearFrom ?? other.YearFrom,
            YearTo is { } to && other.YearTo is { } earlier ? Math.Min(to, earlier) : YearTo ?? other.YearTo)
        {
            Tags = tags.Distinct().ToList() is { Count: > 0 } all ? all : [],
        };
    }

    /// <summary>The parts a search result can be judged by: it comes without genres, people, a length or tags.</summary>
    public TitleFilter WithoutFacts() => this with { Genre = null, Actor = null, Director = null, Runtime = null, Language = null, Tags = [] };

    /// <summary>The filter asks about something a search result does not say.</summary>
    public bool NeedsFacts =>
        Genre is not null || Actor is not null || Director is not null || Runtime is not null || Language is not null || Tags.Count > 0;

    /// <summary>The first and last year the filter leaves, either of them null for no limit. Null when no year is left.</summary>
    public (int? From, int? To)? Years()
    {
        var from = Decade is { } decade ? Math.Max(YearFrom ?? decade, decade) : YearFrom;
        var to = Decade is { } first ? Math.Min(YearTo ?? first + 9, first + 9) : YearTo;
        return from > to ? null : (from, to);
    }

    private static WatchState StateOf(FilterSubject subject) =>
        subject.Watched ? WatchState.Watched : subject.Started ? WatchState.Started : WatchState.Unwatched;

    public static int? DecadeOf(int? year) => year is { } y ? y / 10 * 10 : null;

    /// <summary>The English name of an ISO 639-1 code, or the code itself when Windows doesn't know it.</summary>
    public static string LanguageName(string code)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(code, predefinedOnly: true);
            return culture.EnglishName;
        }
        catch (CultureNotFoundException)
        {
            return code;
        }
    }

    private static bool HasPerson(IReadOnlyList<PersonRef>? people, string name) =>
        people?.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) == true;

    private static bool InBand(int? minutes, RuntimeBand band) => minutes is { } m && band switch
    {
        RuntimeBand.UpTo30 => m <= 30,
        RuntimeBand.UpTo60 => m <= 60,
        RuntimeBand.UpTo90 => m <= 90,
        RuntimeBand.UpTo120 => m <= 120,
        _ => m > 120,
    };
}

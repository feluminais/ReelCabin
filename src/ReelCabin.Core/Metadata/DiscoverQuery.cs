using ReelCabin.Core.Library;

namespace ReelCabin.Core.Metadata;

/// <summary>The order TMDB lists titles in.</summary>
public enum DiscoverOrder { Popular, Newest, Oldest, Rating }

/// <summary>What TMDB is asked to list.</summary>
/// <param name="Filter">What the titles have to match. Whether one was watched or downloaded is not TMDB's to say.</param>
/// <param name="PersonId">TMDB's id of the actor or director the filter names. <see cref="ISearchService"/> looks a missing one up.</param>
public sealed record DiscoverQuery(TitleFilter Filter, int? PersonId = null, bool Acting = false, bool Directing = false,
    DiscoverOrder Order = DiscoverOrder.Popular)
{
    /// <summary>
    /// TMDB's id of the network the filter names. TMDB finds no network by its name, so it comes from a show in the
    /// library (<see cref="ISearchService"/> fills it in).
    /// </summary>
    public int? NetworkId { get; init; }

    /// <summary>The same question. The records alone would compare the lists of tags by reference.</summary>
    public bool Asks(DiscoverQuery other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return this with { Filter = Filter with { Tags = [] } } == other with { Filter = other.Filter with { Tags = [] } }
            && Filter.Tags.SequenceEqual(other.Filter.Tags);
    }

    /// <summary>TMDB can list titles by every tag of the filter, for movies, for shows, or for both.</summary>
    public bool CanAsk => Enum.GetValues<TitleKind>().Any(CanAskFor);

    /// <summary>TMDB lists a movie series and a writer's or producer's titles in other ways, and shows by no age rating.</summary>
    public bool CanAskFor(TitleKind kind) => (Filter.Kind ?? kind) == kind && Filter.Tags.All(tag => tag.Field switch
    {
        TitleFields.Genres or TitleFields.Keywords or TitleFields.Countries or TitleFields.Studios => true,
        TitleFields.AgeRating => kind == TitleKind.Movie,
        _ => false,
    });
}

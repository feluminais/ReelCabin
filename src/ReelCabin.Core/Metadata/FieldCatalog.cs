using System.Text.Json.Serialization;

namespace ReelCabin.Core.Metadata;

/// <summary>The fields a source can give for a title, as flags, so a set of fields is one value.</summary>
[Flags]
[JsonConverter(typeof(JsonStringEnumConverter<TitleFields>))]
public enum TitleFields
{
    None = 0,
    Description = 1 << 0,
    Tagline = 1 << 1,
    Genres = 1 << 2,
    Keywords = 1 << 3,
    Cast = 1 << 4,

    /// <summary>A movie's directors, a show's creators.</summary>
    Director = 1 << 5,
    Writers = 1 << 6,
    Runtime = 1 << 7,
    ReleaseDate = 1 << 8,
    AgeRating = 1 << 9,
    Countries = 1 << 10,
    Language = 1 << 11,

    /// <summary>A movie's studios, a show's networks.</summary>
    Studios = 1 << 12,
    Collection = 1 << 13,

    /// <summary>Whether a show still runs, and what type of show it is.</summary>
    Status = 1 << 14,

    /// <summary>How many seasons and episodes a show has.</summary>
    Episodes = 1 << 15,

    /// <summary>Rotten Tomatoes and Metacritic.</summary>
    CriticScores = 1 << 16,
    Awards = 1 << 17,
    BoxOffice = 1 << 18,
    Trailer = 1 << 19,

    /// <summary>The title's pages on other sites.</summary>
    Links = 1 << 20,

    /// <summary>A movie's producers, a show's executive producers.</summary>
    Producers = 1 << 21,
}

/// <param name="Movie">The sources that give it for a movie. None when movies don't have it.</param>
/// <param name="Show">The sources that give it for a show. None when shows don't have it.</param>
/// <param name="OnPage">The title page shows it unless the settings say otherwise.</param>
/// <param name="Filter">The library can be filtered by it.</param>
public sealed record TitleField(TitleFields Field, TitleSource Movie, TitleSource Show, bool OnPage = false, bool Filter = false)
{
    public TitleSource Sources(TitleKind kind) => kind == TitleKind.Movie ? Movie : Show;
}

/// <summary>
/// Every field of a title and the sources that give it, in the order the title page lists them. What a source is asked
/// for follows from this list (<see cref="TitleAssembler"/>).
/// </summary>
public static class FieldCatalog
{
    private const TitleSource Tmdb = TitleSource.Tmdb;
    private const TitleSource Omdb = TitleSource.Omdb;
    private const TitleSource Both = TitleSource.Tmdb | TitleSource.Omdb;
    private const TitleSource TmdbOrWiki = TitleSource.Tmdb | TitleSource.Wikidata;
    private const TitleSource Every = TitleSource.Tmdb | TitleSource.Omdb | TitleSource.Wikidata;

    public static IReadOnlyList<TitleField> All { get; } =
    [
        new(TitleFields.Tagline, Tmdb, Tmdb),
        new(TitleFields.Description, Every, Every, OnPage: true),
        new(TitleFields.Genres, Every, Every, OnPage: true, Filter: true),
        new(TitleFields.Runtime, Every, Every, OnPage: true, Filter: true),
        new(TitleFields.AgeRating, Both, Both, OnPage: true, Filter: true),
        new(TitleFields.Director, Every, Every, OnPage: true, Filter: true),
        new(TitleFields.Writers, Every, Tmdb, OnPage: true, Filter: true), // OMDb names a show's creators as its writers
        new(TitleFields.Producers, TmdbOrWiki, TmdbOrWiki, OnPage: true, Filter: true),
        new(TitleFields.Cast, Every, Every, OnPage: true, Filter: true),
        new(TitleFields.Countries, Every, Every, OnPage: true, Filter: true),
        new(TitleFields.Language, Every, Every, Filter: true),
        new(TitleFields.ReleaseDate, Every, Every),
        new(TitleFields.Status, TitleSource.None, Tmdb, Filter: true),
        new(TitleFields.Episodes, TitleSource.None, Every),
        new(TitleFields.Studios, TmdbOrWiki, TmdbOrWiki, OnPage: true, Filter: true), // OMDb has a place for a movie's, and "N/A" in it
        new(TitleFields.Collection, TmdbOrWiki, TitleSource.None, Filter: true),
        new(TitleFields.Keywords, Tmdb, Tmdb, Filter: true),
        new(TitleFields.CriticScores, Omdb, Omdb),
        new(TitleFields.Awards, Omdb, Omdb),
        new(TitleFields.BoxOffice, Both, TitleSource.None),
        new(TitleFields.Trailer, Tmdb, Tmdb),
        new(TitleFields.Links, Every, Every),
    ];

    /// <summary>What the title page shows until someone chooses.</summary>
    public static TitleFields OnPage(TitleKind kind) => Union(f => f.OnPage && f.Sources(kind) != TitleSource.None);

    /// <summary>What the library can be filtered by.</summary>
    public static TitleFields Filters(TitleKind kind) => Union(f => f.Filter && f.Sources(kind) != TitleSource.None);

    /// <summary>The fields at least one of the sources gives.</summary>
    public static TitleFields GivenBy(TitleSource sources, TitleKind kind) => Union(f => (f.Sources(kind) & sources) != TitleSource.None);

    private static TitleFields Union(Func<TitleField, bool> which) =>
        All.Where(which).Aggregate(TitleFields.None, (set, f) => set | f.Field);
}

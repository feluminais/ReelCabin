using System.Text.Json.Serialization;
using ReelCabin.Core.Settings;

namespace ReelCabin.Core.Metadata;

public enum TitleKind { Movie, Show }

/// <summary>Where an IMDb rating came from: OMDb's API, or IMDb's ratings file loaded on this PC (the IMDb pack).</summary>
public enum ImdbOrigin { Omdb, File }

/// <summary>An IMDb rating (1 to 10) and the number of votes behind it.</summary>
public sealed record ImdbRating(double Value, int Votes)
{
    public ImdbOrigin From { get; init; }
}

/// <param name="TmdbId">The title's id: TMDB's, or for a title found without TMDB its IMDb number as a negative (see <see cref="ImdbKeys"/>).</param>
/// <param name="Rating">The rating shown first. <see cref="RatingFrom"/> says whose it is.</param>
/// <param name="ImdbRating">The IMDb rating of a title already known to the cache. Null when it has none.</param>
/// <param name="TmdbRating">TMDB's rating, once the cache has chosen which one leads. Before that it is <see cref="Rating"/>.</param>
/// <param name="RatingFrom">Whose rating <see cref="Rating"/> is, once the cache has chosen. Null before that.</param>
/// <param name="Role">In a person's credits, the character they played ("Homer Simpson (voice)"). Null elsewhere.</param>
public sealed record SearchCandidate(
    int TmdbId,
    TitleKind Kind,
    string Name,
    string? OriginalName,
    int? Year,
    double Popularity,
    double? Rating,
    string? PosterPath,
    string? Overview,
    int VoteCount = 0,
    double? ImdbRating = null,
    double? TmdbRating = null,
    RatingSource? RatingFrom = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Role = null)
{
    /// <summary>TMDB marks a voice part in the character's name.</summary>
    [JsonIgnore]
    public bool IsVoice => Role?.Contains("(voice)", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>The credit shown is a voice role, and TMDB also lists a separate on-screen role.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AlsoOnScreen { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ImdbVotes { get; init; }

    [JsonIgnore]
    public bool IsOnScreen => AlsoOnScreen || (!IsVoice && !string.IsNullOrWhiteSpace(Role));

    /// <summary>In a person's credits, their place in a movie's cast list, 0 for the first name. TMDB gives none for a show.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Billing { get; init; }

    /// <summary>In a person's credits, how many episodes of a show they are in.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Episodes { get; init; }

    /// <summary>How many episodes the show has, when the cache knows.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ShowEpisodes { get; init; }

    /// <summary>How big the person's part was. See <see cref="PartSizes"/> for the rule.</summary>
    [JsonIgnore]
    public PartSize PartSize => PartSizes.Of(this);
}

/// <summary>A person TMDB credits on a title.</summary>
public sealed record PersonRef(int Id, string Name);

/// <summary>An actor of a title, as its source lists them.</summary>
/// <param name="Id">TMDB's id of the person. From another source, a negative id made from the name.</param>
/// <param name="Role">The character. For a show, the one played in the most episodes. Null when the source gives none.</param>
/// <param name="Episodes">For a show, how many episodes the actor is in.</param>
/// <param name="ProfilePath">TMDB's photo of the person, for the image cache.</param>
public sealed record CastMember(int Id, string Name, string? Role = null, int? Episodes = null, string? ProfilePath = null);

/// <summary>What the library knows about a title beyond its name and year.</summary>
/// <param name="Cast">The first-billed actors, at most <see cref="MaxCast"/>.</param>
/// <param name="Directors">A movie's directors, or a show's creators.</param>
/// <param name="Language">The original language as an ISO 639-1 code ("en").</param>
/// <param name="EpisodeCount">The source's total for a show, when known.</param>
public sealed record TitleFacts(
    IReadOnlyList<string> Genres,
    IReadOnlyList<PersonRef> Cast,
    IReadOnlyList<PersonRef> Directors,
    string? Language = null,
    int? RuntimeMin = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? EpisodeCount = null)
{
    // The facts ride on every card of a library, so each list is kept short.
    public const int MaxCast = 20;
    public const int MaxKeywords = 20;
    public const int MaxWriters = 5;
    public const int MaxProducers = 5;
    public const int MaxStudios = 5;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Keywords { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<PersonRef>? Writers { get; init; }

    /// <summary>
    /// A movie's producers, or a show's executive producers. TMDB's answer without any has an empty list: null is one
    /// stored before they were collected (<see cref="TitleDetails.PredatesProducers"/>).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<PersonRef>? Producers { get; init; }

    /// <summary>A movie's studios, or a show's networks.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<StudioRef>? Studios { get; init; }

    /// <summary>ISO 3166-1 codes ("US"). <see cref="Metadata.Countries"/> has their names.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Countries { get; init; }

    /// <summary>The rating in the United States ("PG-13", "TV-MA").</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AgeRating { get; init; }

    /// <summary>The film series a movie belongs to ("The Dark Knight Collection").</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Collection { get; init; }

    /// <summary>Where a show stands, in TMDB's words ("Returning Series", "Ended").</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Status { get; init; }

    // Compared by content, so two reads of an unchanged title give equal records and its card is kept.
    public bool Equals(TitleFacts? other) =>
        other is not null && Language == other.Language && RuntimeMin == other.RuntimeMin && EpisodeCount == other.EpisodeCount
        && AgeRating == other.AgeRating && Collection == other.Collection && Status == other.Status
        && Genres.SequenceEqual(other.Genres) && Cast.SequenceEqual(other.Cast) && Directors.SequenceEqual(other.Directors)
        && Same(Keywords, other.Keywords) && Same(Writers, other.Writers) && Same(Producers, other.Producers)
        && Same(Studios, other.Studios) && Same(Countries, other.Countries);

    public override int GetHashCode() =>
        HashCode.Combine(Language, RuntimeMin, EpisodeCount, Genres.Count, Cast.Count, Directors.Count, AgeRating, Collection);

    private static bool Same<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b) => a is null || b is null ? a is null && b is null : a.SequenceEqual(b);
}

/// <summary>A studio, or a show's network.</summary>
/// <param name="Id">TMDB's id of it, among studios or among networks. Null from another source.</param>
public sealed record StudioRef(string Name, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Id = null);

/// <summary>What only a title's page shows. Null for whatever the sources leave out.</summary>
public sealed record TitleExtras
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Tagline { get; init; }

    /// <summary>A movie's release, or the first episode of a show.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? Released { get; init; }

    /// <summary>What type of show it is, in TMDB's words ("Miniseries").</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ShowType { get; init; }

    /// <summary>The Rotten Tomatoes score, in percent.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RottenTomatoes { get; init; }

    /// <summary>The Metacritic score, out of 100.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Metacritic { get; init; }

    /// <summary>As OMDb words them ("Won 7 Oscars. 159 wins &amp; 163 nominations total").</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Awards { get; init; }

    /// <summary>In US dollars.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? Budget { get; init; }

    /// <summary>What it earned in cinemas, in US dollars: worldwide from TMDB, in the US from OMDb.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? BoxOffice { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TrailerUrl { get; init; }

    /// <summary>The title's own site.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Website { get; init; }
}

/// <param name="TmdbId">The title's id: TMDB's, or for a title found without TMDB its IMDb number as a negative (see <see cref="ImdbKeys"/>).</param>
/// <param name="Rating">
/// Straight from a source, TMDB's rating (null from OMDb). Handed out by the cache, the rating shown first, and
/// <see cref="RatingFrom"/> says whose it is.
/// </param>
/// <param name="Ongoing">TMDB does not call the show Ended or Canceled. A movie is never ongoing.</param>
/// <param name="ImdbId">The IMDb id ("tt0944947"), when the source knows it.</param>
/// <param name="ImdbRating">The IMDb rating, when it was fetched.</param>
/// <param name="FetchedAt">When the details came from the source, set by the cache. Null for details straight from a client.</param>
/// <param name="Facts">Genres and people. Null for details stored before they were collected.</param>
/// <param name="TmdbRating">TMDB's rating, once the cache has chosen which one leads.</param>
/// <param name="RatingFrom">Whose rating <see cref="Rating"/> is, once the cache has chosen. Null before that.</param>
/// <param name="From">The sources that answered. <see cref="AnsweredBy"/> reads it.</param>
/// <param name="Cast">
/// Every actor the source lists, in billing order. Null for details stored before it was kept;
/// <see cref="TitleFacts.Cast"/> has the first-billed names for the filters.
/// </param>
public sealed record TitleDetails(
    int TmdbId,
    TitleKind Kind,
    string Name,
    int? Year,
    int? EndYear,
    string? Overview,
    double? Rating,
    string? PosterPath,
    int? RuntimeMin,
    IReadOnlyList<int> SeasonNumbers,
    bool Ongoing = true,
    string? ImdbId = null,
    double? ImdbRating = null,
    int ImdbVotes = 0,
    DateTimeOffset? FetchedAt = null,
    TitleFacts? Facts = null,
    double? TmdbRating = null,
    RatingSource? RatingFrom = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] TitleSource From = TitleSource.None,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CastMember>? Cast = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int TmdbVotes { get; init; }

    /// <summary>Custom season names from the source (e.g. "Thousand-Year Blood War"), keyed by season number. Null when none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<int, string>? SeasonNames { get; init; }

    /// <summary>What only the title's page shows. Null for details stored before it was collected.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TitleExtras? Extras { get; init; }

    /// <summary>The Wikipedia article <see cref="Overview"/> is from. Null for a description from another source.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OverviewUrl { get; init; }

    /// <summary>
    /// Why a source that could have added something did not answer just now. Never stored: a copy read later is only
    /// missing that source in <see cref="From"/>.
    /// </summary>
    [JsonIgnore]
    public MetadataProblem? Unfilled { get; init; }

    /// <summary>TMDB's rating, whether or not the cache has chosen which one leads.</summary>
    [JsonIgnore]
    public double? TmdbValue => RatingFrom is null ? Rating : TmdbRating;

    /// <summary>The title was read from OMDb. TMDB's title stays TMDB's when OMDb only filled what it lacked.</summary>
    [JsonIgnore]
    public bool IsOmdbs => AnsweredBy(TitleSource.Omdb) && !AnsweredBy(TitleSource.Tmdb);

    /// <summary>
    /// The source answered for this title. A title stored before sources were recorded is OMDb's when its key is made
    /// from an IMDb number and TMDB's otherwise.
    /// </summary>
    public bool AnsweredBy(TitleSource source) => From.Or(TmdbId).HasFlag(source);

    /// <summary>TMDB's answer was stored before producers were collected. Reading it again would bring them.</summary>
    [JsonIgnore]
    public bool PredatesProducers => AnsweredBy(TitleSource.Tmdb) && Facts?.Producers is null;

    /// <summary>The fields the sources that answered give, whether or not this title has them.</summary>
    [JsonIgnore]
    public TitleFields Covered => FieldCatalog.GivenBy(From.Or(TmdbId), Kind);
}

/// <summary>A person a search found.</summary>
/// <param name="Department">What TMDB knows them for ("Acting", "Directing").</param>
public sealed record PersonCandidate(int Id, string Name, string? Department)
{
    /// <summary>The photo's TMDB path, for the image cache.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProfilePath { get; init; }
}

/// <summary>Who a person is, for their page. Null for whatever TMDB leaves empty.</summary>
public sealed record PersonDetails(int Id, string Name, string? Department)
{
    /// <summary>The photo's TMDB path.</summary>
    public string? ProfilePath { get; init; }

    public DateOnly? Birthday { get; init; }

    public DateOnly? Deathday { get; init; }

    public string? Birthplace { get; init; }

    public string? Biography { get; init; }
}

/// <summary>A genre TMDB can use to discover titles.</summary>
public sealed record GenreCandidate(int Id, TitleKind Kind, string Name);

/// <summary>Everything a free-text search found.</summary>
public sealed record SearchEverything(IReadOnlyList<SearchCandidate> Titles, IReadOnlyList<PersonCandidate> People);

/// <summary>The titles of one kind that match a <see cref="DiscoverQuery"/>.</summary>
/// <param name="Problem">Why some of them are missing. Null when the source answered in full.</param>
public sealed record DiscoveredTitles(IReadOnlyList<SearchCandidate> Titles, MetadataProblem? Problem = null);

/// <summary>A person's movies and shows, most voted first.</summary>
public sealed record PersonCredits(IReadOnlyList<SearchCandidate> Acting, IReadOnlyList<SearchCandidate> Directing);

public enum SeasonRatingsIssue { RefreshFailed, ImdbUnavailable }

public sealed record SeasonDetails(int Season, IReadOnlyList<EpisodeDetails> Episodes)
{
    /// <summary>The season's custom name from the source (e.g. "Thousand-Year Blood War"). Null when it has none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ShowImdbId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SeasonRatingsIssue? RatingsIssue { get; init; }

    /// <summary>The source that answered. <see cref="AnsweredBy"/> reads it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public TitleSource From { get; init; }

    /// <summary>The source lists no episodes, so the season says nothing about which ones there are.</summary>
    [JsonIgnore]
    public bool IsUnlisted => From == TitleSource.Wikidata;

    /// <summary>OMDb was asked for the scores it has beside the IMDb pack's, since the season last came from its source.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OmdbAsked { get; init; }

    /// <summary>
    /// The source answered for this season. A season stored before sources were recorded follows its show's key, as
    /// <see cref="TitleDetails.AnsweredBy"/> does.
    /// </summary>
    public bool AnsweredBy(TitleSource source, int showKey) => From.Or(showKey).HasFlag(source);

    public static string? CustomSeasonName(int seasonNumber, string? raw)
    {
        var trimmed = raw?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        if (string.Equals(trimmed, $"Season {seasonNumber}", StringComparison.OrdinalIgnoreCase)) return null;
        if (seasonNumber == 0 && string.Equals(trimmed, "Specials", StringComparison.OrdinalIgnoreCase)) return null;
        return trimmed;
    }

    public static string FormatSeasonName(int seasonNumber, string? customName) =>
        !string.IsNullOrWhiteSpace(customName)
            ? seasonNumber == 0 ? customName.Trim() : $"S{seasonNumber}: {customName.Trim()}"
            : seasonNumber == 0 ? "Specials" : $"Season {seasonNumber}";
}

/// <param name="Rating">
/// Straight from a source, TMDB viewers' average (null while nobody voted, and from OMDb). Handed out by the cache,
/// the rating shown first, and <see cref="RatingFrom"/> says whose it is.
/// </param>
/// <param name="StillPath">A TMDB image path for the episode's still frame.</param>
/// <param name="TmdbRating">TMDB's rating, once the cache has chosen which one leads.</param>
/// <param name="RatingFrom">Whose rating <see cref="Rating"/> is, once the cache has chosen. Null before that.</param>
/// <param name="ImdbId">The episode's own IMDb id, from OMDb. Its description is fetched with it.</param>
/// <param name="ImdbFrom">Where <see cref="ImdbRating"/> came from. Null for one stored before this was recorded, which is OMDb's.</param>
public sealed record EpisodeDetails(
    int Season,
    int Number,
    string Name,
    int? RuntimeMin,
    DateOnly? AirDate,
    string? Overview = null,
    double? Rating = null,
    int VoteCount = 0,
    string? StillPath = null,
    double? ImdbRating = null,
    int ImdbVotes = 0,
    double? TmdbRating = null,
    RatingSource? RatingFrom = null,
    string? ImdbId = null,
    ImdbOrigin? ImdbFrom = null)
{
    /// <summary>OMDb was asked for the description, since the season last came from its source. It may have none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OverviewAsked { get; init; }

    /// <summary>The IMDb rating came from the IMDb pack.</summary>
    [JsonIgnore]
    public bool ImdbFromFile => ImdbRating is not null && ImdbFrom == ImdbOrigin.File;

    /// <summary>IMDb's score as OMDb's API gave it, kept while the pack's is <see cref="ImdbRating"/>; <see cref="OmdbScore"/> reads it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? OmdbRating { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int OmdbVotes { get; init; }

    /// <summary>
    /// IMDb's number for this episode in a season IMDb numbers differently (one IMDb episode holding two of TMDB's, as
    /// SpongeBob's segments), 0 when IMDb has no episode for it, null while the season is not placed. See
    /// <see cref="ImdbNumbering"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ImdbEpisode { get; init; }

    /// <summary>IMDb's season for this episode where it is not TMDB's, as Bleach's one TMDB season over IMDb's sixteen.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ImdbSeason { get; init; }

    /// <summary>The episode number IMDb's ratings are keyed by: <see cref="ImdbEpisode"/>, else TMDB's own.</summary>
    [JsonIgnore]
    public int ImdbNumber => ImdbEpisode ?? Number;

    /// <summary>
    /// IMDb's score as OMDb's API gave it: the one kept beside the pack's, else <see cref="ImdbRating"/> itself. Null
    /// when OMDb gave none.
    /// </summary>
    [JsonIgnore]
    public ImdbRating? OmdbScore => ImdbFromFile
        ? OmdbRating is { } kept ? new ImdbRating(kept, OmdbVotes) : null
        : ImdbRating is { } own ? new ImdbRating(own, ImdbVotes) : null;

    /// <summary>
    /// The episode with OMDb's score as its IMDb rating where the pack's leads and OMDb gave one. The rating shown
    /// first follows when it is IMDb's.
    /// </summary>
    public EpisodeDetails RatedByOmdb()
    {
        if (!ImdbFromFile || OmdbRating is not { } rating) return this;

        var leads = RatingFrom == RatingSource.Imdb;
        return this with
        {
            ImdbRating = rating,
            ImdbVotes = OmdbVotes,
            ImdbFrom = ImdbOrigin.Omdb,
            OmdbRating = null,
            OmdbVotes = 0,
            Rating = leads ? rating : Rating,
            VoteCount = leads ? OmdbVotes : VoteCount,
        };
    }

    /// <summary>TMDB's rating, whether or not the cache has chosen which one leads.</summary>
    [JsonIgnore]
    public double? TmdbValue => RatingFrom is null ? Rating : TmdbRating;
}

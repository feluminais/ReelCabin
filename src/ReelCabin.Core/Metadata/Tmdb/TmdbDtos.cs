using System.Text.Json.Serialization;

namespace ReelCabin.Core.Metadata.Tmdb;

// Wire shapes for the TMDB v3 endpoints we call. Only the fields we read are declared.

internal sealed class TmdbSearchResponse
{
    [JsonPropertyName("results")] public List<TmdbSearchItem>? Results { get; set; }
    [JsonPropertyName("total_pages")] public int TotalPages { get; set; }
}

internal sealed class TmdbGenreResponse
{
    [JsonPropertyName("genres")] public List<TmdbNamed>? Genres { get; set; }
}

internal sealed class TmdbSearchItem
{
    [JsonPropertyName("id")] public int Id { get; set; }

    /// <summary>"movie", "tv" or "person". Only present in /search/multi.</summary>
    [JsonPropertyName("media_type")] public string? MediaType { get; set; }

    [JsonPropertyName("title")] public string? Title { get; set; }
    [JsonPropertyName("original_title")] public string? OriginalTitle { get; set; }
    [JsonPropertyName("release_date")] public string? ReleaseDate { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("original_name")] public string? OriginalName { get; set; }
    [JsonPropertyName("first_air_date")] public string? FirstAirDate { get; set; }
    [JsonPropertyName("popularity")] public double Popularity { get; set; }
    [JsonPropertyName("vote_average")] public double VoteAverage { get; set; }
    [JsonPropertyName("vote_count")] public int VoteCount { get; set; }
    [JsonPropertyName("poster_path")] public string? PosterPath { get; set; }
    [JsonPropertyName("overview")] public string? Overview { get; set; }
    [JsonPropertyName("genre_ids")] public List<int>? GenreIds { get; set; }
    [JsonPropertyName("original_language")] public string? OriginalLanguage { get; set; }

    /// <summary>For a person in /search/multi: "Acting", "Directing", ...</summary>
    [JsonPropertyName("known_for_department")] public string? Department { get; set; }

    /// <summary>For a person in /search/multi: their photo.</summary>
    [JsonPropertyName("profile_path")] public string? ProfilePath { get; set; }

    /// <summary>For a crew entry in a person's credits.</summary>
    [JsonPropertyName("job")] public string? Job { get; set; }

    /// <summary>For a cast entry in a person's credits: "Homer Simpson (voice)".</summary>
    [JsonPropertyName("character")] public string? Character { get; set; }

    /// <summary>For a movie in a person's cast credits: their place in its cast list, from 0. Shows have none.</summary>
    [JsonPropertyName("order")] public int? Order { get; set; }

    /// <summary>For a show in a person's credits: how many episodes the credit covers.</summary>
    [JsonPropertyName("episode_count")] public int? EpisodeCount { get; set; }
}

/// <summary>/person/{id}/combined_credits: search-shaped items, with media_type.</summary>
internal sealed class TmdbPersonCredits
{
    [JsonPropertyName("cast")] public List<TmdbSearchItem>? Cast { get; set; }
    [JsonPropertyName("crew")] public List<TmdbSearchItem>? Crew { get; set; }
}

/// <summary>/person/{id}</summary>
internal sealed class TmdbPerson
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("known_for_department")] public string? Department { get; set; }
    [JsonPropertyName("profile_path")] public string? ProfilePath { get; set; }
    [JsonPropertyName("birthday")] public string? Birthday { get; set; }
    [JsonPropertyName("deathday")] public string? Deathday { get; set; }
    [JsonPropertyName("place_of_birth")] public string? Birthplace { get; set; }
    [JsonPropertyName("biography")] public string? Biography { get; set; }
}

internal sealed class TmdbFindResponse
{
    [JsonPropertyName("movie_results")] public List<TmdbSearchItem>? MovieResults { get; set; }
    [JsonPropertyName("tv_results")] public List<TmdbSearchItem>? TvResults { get; set; }
}

internal sealed class TmdbMovieDetails
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("title")] public string? Title { get; set; }
    [JsonPropertyName("release_date")] public string? ReleaseDate { get; set; }
    [JsonPropertyName("overview")] public string? Overview { get; set; }
    [JsonPropertyName("vote_average")] public double VoteAverage { get; set; }
    [JsonPropertyName("vote_count")] public int VoteCount { get; set; }
    [JsonPropertyName("poster_path")] public string? PosterPath { get; set; }
    [JsonPropertyName("runtime")] public int? Runtime { get; set; }
    [JsonPropertyName("imdb_id")] public string? ImdbId { get; set; }
    [JsonPropertyName("genres")] public List<TmdbNamed>? Genres { get; set; }
    [JsonPropertyName("original_language")] public string? OriginalLanguage { get; set; }

    [JsonPropertyName("tagline")] public string? Tagline { get; set; }
    [JsonPropertyName("homepage")] public string? Homepage { get; set; }
    [JsonPropertyName("budget")] public long Budget { get; set; }
    [JsonPropertyName("revenue")] public long Revenue { get; set; }
    [JsonPropertyName("belongs_to_collection")] public TmdbNamed? Collection { get; set; }
    [JsonPropertyName("production_companies")] public List<TmdbNamed>? Companies { get; set; }
    [JsonPropertyName("production_countries")] public List<TmdbCountry>? ProductionCountries { get; set; }
    [JsonPropertyName("origin_country")] public List<string>? OriginCountries { get; set; }

    // The parts the request asks for with append_to_response.
    [JsonPropertyName("credits")] public TmdbCredits? Credits { get; set; }
    [JsonPropertyName("keywords")] public TmdbKeywords? Keywords { get; set; }
    [JsonPropertyName("release_dates")] public TmdbReleaseDates? ReleaseDates { get; set; }
    [JsonPropertyName("videos")] public TmdbVideos? Videos { get; set; }
}

internal sealed class TmdbCountry
{
    [JsonPropertyName("iso_3166_1")] public string? Code { get; set; }
}

/// <summary>A movie lists them under "keywords", a show under "results".</summary>
internal sealed class TmdbKeywords
{
    [JsonPropertyName("keywords")] public List<TmdbNamed>? OfMovie { get; set; }
    [JsonPropertyName("results")] public List<TmdbNamed>? OfShow { get; set; }
}

internal sealed class TmdbReleaseDates
{
    [JsonPropertyName("results")] public List<TmdbCountryReleases>? Results { get; set; }
}

internal sealed class TmdbCountryReleases
{
    [JsonPropertyName("iso_3166_1")] public string? Country { get; set; }
    [JsonPropertyName("release_dates")] public List<TmdbRelease>? Releases { get; set; }
}

internal sealed class TmdbRelease
{
    /// <summary>"PG-13", or empty.</summary>
    [JsonPropertyName("certification")] public string? Certification { get; set; }

    /// <summary>1 premiere, 2 limited, 3 theatrical, 4 digital, 5 physical, 6 TV.</summary>
    [JsonPropertyName("type")] public int Type { get; set; }
}

internal sealed class TmdbContentRatings
{
    [JsonPropertyName("results")] public List<TmdbContentRating>? Results { get; set; }
}

internal sealed class TmdbContentRating
{
    [JsonPropertyName("iso_3166_1")] public string? Country { get; set; }
    [JsonPropertyName("rating")] public string? Rating { get; set; }
}

internal sealed class TmdbVideos
{
    [JsonPropertyName("results")] public List<TmdbVideo>? Results { get; set; }
}

internal sealed class TmdbVideo
{
    /// <summary>"YouTube" or "Vimeo".</summary>
    [JsonPropertyName("site")] public string? Site { get; set; }

    /// <summary>"Trailer", "Teaser", "Clip", ...</summary>
    [JsonPropertyName("type")] public string? Type { get; set; }

    [JsonPropertyName("key")] public string? Key { get; set; }
    [JsonPropertyName("official")] public bool Official { get; set; }
}

/// <summary>A genre, a person, a keyword, a studio, a network or a collection: an id and a name.</summary>
internal sealed class TmdbNamed
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
}

internal sealed class TmdbCredits
{
    [JsonPropertyName("cast")] public List<TmdbCredit>? Cast { get; set; }
    [JsonPropertyName("crew")] public List<TmdbCredit>? Crew { get; set; }
}

internal sealed class TmdbCredit
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("order")] public int Order { get; set; }
    [JsonPropertyName("job")] public string? Job { get; set; }
    [JsonPropertyName("character")] public string? Character { get; set; }
    [JsonPropertyName("profile_path")] public string? ProfilePath { get; set; }

    /// <summary>A show's <c>aggregate_credits</c>: each character the actor played, most episodes first.</summary>
    [JsonPropertyName("roles")] public List<TmdbRole>? Roles { get; set; }

    [JsonPropertyName("total_episode_count")] public int? TotalEpisodeCount { get; set; }

    /// <summary>A show's <c>aggregate_credits</c>: each job a member of the crew had.</summary>
    [JsonPropertyName("jobs")] public List<TmdbJob>? Jobs { get; set; }
}

internal sealed class TmdbJob
{
    [JsonPropertyName("job")] public string? Job { get; set; }
    [JsonPropertyName("episode_count")] public int EpisodeCount { get; set; }
}

internal sealed class TmdbRole
{
    [JsonPropertyName("character")] public string? Character { get; set; }
    [JsonPropertyName("episode_count")] public int EpisodeCount { get; set; }
}

internal sealed class TmdbExternalIds
{
    [JsonPropertyName("imdb_id")] public string? ImdbId { get; set; }
}

internal sealed class TmdbTvDetails
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("first_air_date")] public string? FirstAirDate { get; set; }
    [JsonPropertyName("last_air_date")] public string? LastAirDate { get; set; }

    /// <summary>"Returning Series", "Ended", "Canceled", "In Production", ...</summary>
    [JsonPropertyName("status")] public string? Status { get; set; }

    [JsonPropertyName("overview")] public string? Overview { get; set; }
    [JsonPropertyName("vote_average")] public double VoteAverage { get; set; }
    [JsonPropertyName("vote_count")] public int VoteCount { get; set; }
    [JsonPropertyName("poster_path")] public string? PosterPath { get; set; }
    [JsonPropertyName("episode_run_time")] public List<int>? EpisodeRunTime { get; set; }
    [JsonPropertyName("number_of_episodes")] public int? NumberOfEpisodes { get; set; }
    [JsonPropertyName("seasons")] public List<TmdbSeasonSummary>? Seasons { get; set; }

    /// <summary>Only present when the request asked for it with <c>append_to_response=external_ids</c>.</summary>
    [JsonPropertyName("external_ids")] public TmdbExternalIds? ExternalIds { get; set; }

    [JsonPropertyName("genres")] public List<TmdbNamed>? Genres { get; set; }
    [JsonPropertyName("original_language")] public string? OriginalLanguage { get; set; }
    [JsonPropertyName("created_by")] public List<TmdbNamed>? CreatedBy { get; set; }

    /// <summary>The cast of every season, unlike <c>credits</c>, which is the latest one's.</summary>
    [JsonPropertyName("aggregate_credits")] public TmdbCredits? AggregateCredits { get; set; }

    [JsonPropertyName("tagline")] public string? Tagline { get; set; }
    [JsonPropertyName("homepage")] public string? Homepage { get; set; }

    /// <summary>"Scripted", "Miniseries", "Documentary", ...</summary>
    [JsonPropertyName("type")] public string? Type { get; set; }

    [JsonPropertyName("networks")] public List<TmdbNamed>? Networks { get; set; }
    [JsonPropertyName("production_countries")] public List<TmdbCountry>? ProductionCountries { get; set; }
    [JsonPropertyName("origin_country")] public List<string>? OriginCountries { get; set; }

    // Asked for with append_to_response, like the two above.
    [JsonPropertyName("keywords")] public TmdbKeywords? Keywords { get; set; }
    [JsonPropertyName("content_ratings")] public TmdbContentRatings? ContentRatings { get; set; }
    [JsonPropertyName("videos")] public TmdbVideos? Videos { get; set; }
}

internal sealed class TmdbSeasonSummary
{
    [JsonPropertyName("season_number")] public int SeasonNumber { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
}

internal sealed class TmdbSeason
{
    [JsonPropertyName("season_number")] public int SeasonNumber { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("episodes")] public List<TmdbEpisode>? Episodes { get; set; }
}

internal sealed class TmdbEpisode
{
    [JsonPropertyName("season_number")] public int SeasonNumber { get; set; }
    [JsonPropertyName("episode_number")] public int EpisodeNumber { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("runtime")] public int? Runtime { get; set; }
    [JsonPropertyName("air_date")] public string? AirDate { get; set; }
    [JsonPropertyName("overview")] public string? Overview { get; set; }
    [JsonPropertyName("vote_average")] public double VoteAverage { get; set; }
    [JsonPropertyName("vote_count")] public int VoteCount { get; set; }
    [JsonPropertyName("still_path")] public string? StillPath { get; set; }
}

/// <summary><c>/tv/{id}?append_to_response=alternative_titles,episode_groups</c>, the parts the numbering lookup reads.</summary>
internal sealed class TmdbNumberingDetails
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("seasons")] public List<TmdbSeasonSummary>? Seasons { get; set; }
    [JsonPropertyName("alternative_titles")] public TmdbAlternativeTitles? AlternativeTitles { get; set; }
    [JsonPropertyName("episode_groups")] public TmdbEpisodeGroupList? EpisodeGroups { get; set; }
}

internal sealed class TmdbAlternativeTitles
{
    [JsonPropertyName("results")] public List<TmdbAlternativeTitle>? Results { get; set; }
}

internal sealed class TmdbAlternativeTitle
{
    [JsonPropertyName("title")] public string? Title { get; set; }

    /// <summary>Free text: "", "Romaji", "second series", "s02"...</summary>
    [JsonPropertyName("type")] public string? Type { get; set; }
}

internal sealed class TmdbEpisodeGroupList
{
    [JsonPropertyName("results")] public List<TmdbEpisodeGroupSummary>? Results { get; set; }
}

internal sealed class TmdbEpisodeGroupSummary
{
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("type")] public int Type { get; set; }
}

internal sealed class TmdbEpisodeGroup
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("type")] public int Type { get; set; }
    [JsonPropertyName("groups")] public List<TmdbEpisodeGroupPart>? Groups { get; set; }
}

internal sealed class TmdbEpisodeGroupPart
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("order")] public int Order { get; set; }
    [JsonPropertyName("episodes")] public List<TmdbEpisode>? Episodes { get; set; }
}

internal sealed class TmdbSeasonTranslations
{
    [JsonPropertyName("translations")] public List<TmdbSeasonTranslation>? Translations { get; set; }
}

internal sealed class TmdbSeasonTranslation
{
    [JsonPropertyName("data")] public TmdbNamedData? Data { get; set; }
}

internal sealed class TmdbNamedData
{
    [JsonPropertyName("name")] public string? Name { get; set; }
}

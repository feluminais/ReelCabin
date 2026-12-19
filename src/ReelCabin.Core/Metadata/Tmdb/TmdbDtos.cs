using System.Text.Json.Serialization;

namespace ReelCabin.Core.Metadata.Tmdb;

// Wire shapes for the TMDB v3 endpoints we call. Only the fields we read are declared.

internal sealed class TmdbSearchResponse
{
    [JsonPropertyName("results")] public List<TmdbSearchItem>? Results { get; set; }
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

    /// <summary>Only present when the request asked for it with <c>append_to_response=credits</c>.</summary>
    [JsonPropertyName("credits")] public TmdbCredits? Credits { get; set; }
}

/// <summary>A genre or a person: an id and a name.</summary>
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

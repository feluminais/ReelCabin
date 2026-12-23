using System.Text.Json.Serialization;

namespace ReelCabin.Core.Metadata.Omdb;

// Wire shapes for the OMDb requests we make. Every value arrives as text, "N/A" when OMDb has none.

internal sealed class OmdbTitle
{
    [JsonPropertyName("Response")] public string? Response { get; set; }
    [JsonPropertyName("Error")] public string? Error { get; set; }
    [JsonPropertyName("Title")] public string? Title { get; set; }
    [JsonPropertyName("Year")] public string? Year { get; set; }
    [JsonPropertyName("Runtime")] public string? Runtime { get; set; }
    [JsonPropertyName("Genre")] public string? Genre { get; set; }
    [JsonPropertyName("Director")] public string? Director { get; set; }
    [JsonPropertyName("Writer")] public string? Writer { get; set; }
    [JsonPropertyName("Actors")] public string? Actors { get; set; }
    [JsonPropertyName("Plot")] public string? Plot { get; set; }
    [JsonPropertyName("Language")] public string? Language { get; set; }
    [JsonPropertyName("Poster")] public string? Poster { get; set; }
    [JsonPropertyName("imdbRating")] public string? ImdbRating { get; set; }
    [JsonPropertyName("imdbVotes")] public string? ImdbVotes { get; set; }
    [JsonPropertyName("imdbID")] public string? ImdbId { get; set; }
    [JsonPropertyName("Type")] public string? Type { get; set; }
    [JsonPropertyName("totalSeasons")] public string? TotalSeasons { get; set; }

    /// <summary>The rating in the United States: "PG-13".</summary>
    [JsonPropertyName("Rated")] public string? Rated { get; set; }

    /// <summary>"16 Jul 2010".</summary>
    [JsonPropertyName("Released")] public string? Released { get; set; }

    [JsonPropertyName("Country")] public string? Country { get; set; }
    [JsonPropertyName("Awards")] public string? Awards { get; set; }
    [JsonPropertyName("Ratings")] public List<OmdbScore>? Ratings { get; set; }
    [JsonPropertyName("BoxOffice")] public string? BoxOffice { get; set; }
    [JsonPropertyName("Production")] public string? Production { get; set; }
    [JsonPropertyName("Website")] public string? Website { get; set; }
}

/// <summary>"Rotten Tomatoes" and "87%", "Metacritic" and "74/100".</summary>
internal sealed class OmdbScore
{
    [JsonPropertyName("Source")] public string? Source { get; set; }
    [JsonPropertyName("Value")] public string? Value { get; set; }
}

internal sealed class OmdbSearch
{
    [JsonPropertyName("Response")] public string? Response { get; set; }
    [JsonPropertyName("Error")] public string? Error { get; set; }
    [JsonPropertyName("Search")] public List<OmdbSearchItem>? Search { get; set; }
}

internal sealed class OmdbSearchItem
{
    [JsonPropertyName("Title")] public string? Title { get; set; }
    [JsonPropertyName("Year")] public string? Year { get; set; }
    [JsonPropertyName("imdbID")] public string? ImdbId { get; set; }
    [JsonPropertyName("Type")] public string? Type { get; set; }
    [JsonPropertyName("Poster")] public string? Poster { get; set; }
}

internal sealed class OmdbSeason
{
    [JsonPropertyName("Response")] public string? Response { get; set; }
    [JsonPropertyName("Error")] public string? Error { get; set; }
    [JsonPropertyName("Episodes")] public List<OmdbEpisode>? Episodes { get; set; }
}

internal sealed class OmdbEpisode
{
    [JsonPropertyName("Title")] public string? Title { get; set; }
    [JsonPropertyName("Released")] public string? Released { get; set; }
    [JsonPropertyName("Episode")] public string? Episode { get; set; }
    [JsonPropertyName("imdbRating")] public string? ImdbRating { get; set; }
    [JsonPropertyName("imdbID")] public string? ImdbId { get; set; }
}

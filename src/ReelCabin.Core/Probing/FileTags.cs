using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Probing;

/// <summary>What a video file's own tags say about it. A part the file doesn't give is null.</summary>
/// <param name="Title">The file's title: the Matroska segment title or the MP4 name.</param>
/// <param name="Year">The year of its date.</param>
/// <param name="Show">The show of an MP4 tagged as a TV episode.</param>
/// <param name="Season">That episode's season.</param>
/// <param name="Episode">That episode's number in the season.</param>
/// <param name="ImdbId">An IMDb id, "tt0133093".</param>
/// <param name="TmdbId">A TMDB id.</param>
/// <param name="TmdbKind">Movie or show, when the TMDB tag names it ("movie/603", "tv/1399").</param>
/// <param name="CoverStream">The stream that holds the file's cover picture.</param>
public sealed record FileTags(
    string? Title = null,
    int? Year = null,
    string? Show = null,
    int? Season = null,
    int? Episode = null,
    string? ImdbId = null,
    int? TmdbId = null,
    TitleKind? TmdbKind = null,
    int? CoverStream = null)
{
    /// <summary>A file that was read and says nothing.</summary>
    public static readonly FileTags None = new();
}

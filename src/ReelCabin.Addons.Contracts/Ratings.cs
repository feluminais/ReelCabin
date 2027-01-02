namespace ReelCabin.Addons;

/// <summary>
/// A module that keeps the ratings someone gives titles and episodes. The app shows them, sorts and filters by them, and
/// says what to keep. The module decides where and how.
/// </summary>
public interface IRatingsAddon : IAddon
{
    /// <summary>Every rating there is. Asked once after each start.</summary>
    Task<IReadOnlyList<Rating>> AllAsync(CancellationToken ct);

    /// <summary>Keeps a rating, in place of the one with the same key. It is on the disk when the task completes.</summary>
    /// <exception cref="AddonException">It could not be kept.</exception>
    Task SaveAsync(Rating rating, CancellationToken ct);

    /// <summary>Forgets a rating. Nothing happens when there is none.</summary>
    /// <exception cref="AddonException">It is still there.</exception>
    Task RemoveAsync(RatingKey key, CancellationToken ct);
}

public enum RatedKind
{
    Movie,
    Show,
}

/// <summary>What a rating is of: a movie, a show, or one episode of a show when both numbers are there.</summary>
/// <param name="TitleId">The title's number on TMDB. Below zero it is the number on IMDb: -133093 is tt0133093.</param>
public sealed record RatingKey(RatedKind Kind, int TitleId, int? Season = null, int? Episode = null);

/// <param name="Value">From 1 to 100.</param>
public sealed record Rating(RatingKey Key, int Value, DateTimeOffset RatedAt)
{
    /// <summary>The title's name. Kept with the rating, like the rest below, for a title the library no longer has.</summary>
    public required string Name { get; init; }

    public int? Year { get; init; }

    /// <summary>As the app stores it: a path on TMDB, or an address.</summary>
    public string? PosterPath { get; init; }

    /// <summary>Of an episode.</summary>
    public string? EpisodeName { get; init; }
}

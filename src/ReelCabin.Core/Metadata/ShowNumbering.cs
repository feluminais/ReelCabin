namespace ReelCabin.Core.Metadata;

/// <summary>
/// What a source knows about the other ways a show's episodes are numbered: the names of its seasons in every
/// language, the show's other names that belong to one season, and the alternative orders people made of its
/// episodes (TMDB's episode groups). Read only when a file's numbers do not fit the season they name.
/// </summary>
public sealed record ShowNumbering(
    IReadOnlyList<SeasonNames> Seasons,
    IReadOnlyList<EpisodeOrder> Orders)
{
    public static ShowNumbering Empty { get; } = new([], []);
}

/// <summary>A regular season's names in every language the source has, the show's season-specific aliases included.</summary>
public sealed record SeasonNames(int Season, IReadOnlyList<string> Names);

/// <summary>
/// An alternative order of a show's episodes (TMDB's episode group): its parts in order, each a list of episodes by
/// their TMDB season and number. <see cref="Type"/> is TMDB's: 1 original air, 2 absolute, 3 DVD, 4 digital, 5 story
/// arc, 6 production, 7 TV.
/// </summary>
public sealed record EpisodeOrder(string Name, int Type, IReadOnlyList<EpisodeOrderPart> Parts);

/// <summary>One group of an <see cref="EpisodeOrder"/>, in its order. Order 0 is usually the specials.</summary>
public sealed record EpisodeOrderPart(string Name, int Order, IReadOnlyList<EpisodeKey> Episodes);

/// <summary>An episode by its TMDB season and number.</summary>
public readonly record struct EpisodeKey(int Season, int Number);

using ReelCabin.Core.Metadata;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Library;

/// <summary>
/// Finds the titles most like another one, by what the library already knows about them (<see cref="TitleFacts"/>). Names
/// are compared and not ids, since each source numbers its people and studios its own way.
/// </summary>
internal static class SimilarTitles
{
    private const int Director = 50;
    private const int Actor = 15;
    private const int Genre = 10;
    private const int Keyword = 5;
    private const int Studio = 5;

    /// <summary>
    /// What a title needs to be listed: a director, two actors, an actor and a genre, or three genres. Two genres are not
    /// enough, since half of a library can share "Drama" and "Comedy".
    /// </summary>
    private const int Enough = 25;

    /// <summary>The genre and the keywords of TMDB that tell how a title came out and nothing of what it is about.</summary>
    private static readonly string[] ReleaseLabels = ["TV Movie", "sequel", "aftercreditsstinger", "duringcreditsstinger"];

    /// <summary>
    /// The ids of the most similar titles, best first. The other movies of the same series go before all others, in the
    /// order they came out. Of equals the one nearest in year goes first, then the one added first.
    /// </summary>
    /// <param name="others">The titles to pick from. <paramref name="title"/> itself is passed over.</param>
    public static IReadOnlyList<int> To(TitleRow title, IEnumerable<TitleRow> others, int limit)
    {
        if (title.Facts is not { } facts) return [];

        var directors = Names(facts.Directors, p => p.Name);
        var cast = Names(facts.Cast, p => p.Name);
        var genres = Names(facts.Genres, g => g);
        genres.ExceptWith(ReleaseLabels);
        var keywords = Names(facts.Keywords, k => k);
        keywords.ExceptWith(ReleaseLabels);
        var studios = Names(facts.Studios, s => s.Name);

        var series = new List<TitleRow>();
        var alike = new List<(TitleRow Title, int Score)>();
        foreach (var other in others)
        {
            if (other.Id == title.Id || other.Facts is not { } its) continue;
            if (!string.IsNullOrEmpty(facts.Collection) && string.Equals(facts.Collection, its.Collection, StringComparison.OrdinalIgnoreCase))
            {
                series.Add(other);
                continue;
            }

            var score = Director * Shared(directors, its.Directors, p => p.Name)
                        + Actor * Shared(cast, its.Cast, p => p.Name)
                        + Genre * Shared(genres, its.Genres, g => g)
                        + Keyword * Shared(keywords, its.Keywords, k => k)
                        + Studio * Shared(studios, its.Studios, s => s.Name);
            if (score >= Enough) alike.Add((other, score));
        }

        return
        [
            .. series.OrderBy(t => t.Year ?? int.MaxValue).ThenBy(t => t.Id)
                .Concat(alike.OrderByDescending(a => a.Score).ThenBy(a => YearsApart(title, a.Title)).ThenBy(a => a.Title.Id).Select(a => a.Title))
                .Take(limit).Select(t => t.Id),
        ];
    }

    private static HashSet<string> Names<T>(IReadOnlyList<T>? values, Func<T, string> name) =>
        (values ?? []).Select(name).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static int Shared<T>(HashSet<string> names, IReadOnlyList<T>? values, Func<T, string> name) =>
        names.Count == 0 ? 0 : values?.Count(v => names.Contains(name(v))) ?? 0;

    private static int YearsApart(TitleRow one, TitleRow other) =>
        one.Year is { } a && other.Year is { } b ? Math.Abs(a - b) : int.MaxValue;
}

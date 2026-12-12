using ReelCabin.Core.Identification;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Library;

/// <summary>How well a name answers what was typed, from the name alone: lower is better.</summary>
public static class SearchRank
{
    public const int Whole = 0;
    public const int Start = 1;
    public const int Words = 2;
    public const int Other = 3;

    /// <summary>
    /// <see cref="Whole"/> when the name is what was typed, <see cref="Start"/> when it starts with it, <see cref="Words"/>
    /// when every typed word starts a word of it, else <see cref="Other"/>. Case, accents and punctuation do not count.
    /// </summary>
    public static int Of(string typed, string? name)
    {
        if (name is null) return Other;

        var query = TitleNormalizer.Normalize(typed);
        return Normalized(query, query.Split(' ', StringSplitOptions.RemoveEmptyEntries), TitleNormalizer.Normalize(name));
    }

    // A complete phrase inside a title is as useful as a prefix. Keep partial word
    // matches below it, so "It" cannot promote "Titanic" on popularity alone.
    public static int Title(string typed, string? name)
    {
        var rank = Of(typed, name);
        if (rank != Words || name is null) return rank;
        return (" " + TitleNormalizer.Normalize(name) + " ").Contains(" " + TitleNormalizer.Normalize(typed) + " ", StringComparison.Ordinal)
            ? Start : Words;
    }

    public static int Title(string typed, SearchCandidate candidate) =>
        Math.Min(Title(typed, candidate.Name), Title(typed, candidate.OriginalName));

    // Rank the full provider page before cutting it down for the palette. Reserve
    // the strongest exact name in each section, even when there are many remakes.
    internal static IEnumerable<SearchCandidate> TopTitles(string typed, IReadOnlyList<SearchCandidate> titles, int limit)
    {
        if (titles.Count <= limit) return titles;

        var matches = titles.Select(c => (Candidate: c, Rank: Title(typed, c), Score: Interest(c.Popularity, c.VoteCount))).ToList();
        var exact = matches.Where(m => m.Rank == Whole).GroupBy(m => m.Candidate.Kind)
            .Select(g => g.MaxBy(m => m.Score).Candidate).ToHashSet();
        return matches.OrderBy(m => m.Rank == Whole && !exact.Contains(m.Candidate) ? Start : m.Rank)
            .ThenByDescending(m => m.Score).Take(limit).Select(m => m.Candidate);
    }

    public static double Interest(double popularity, int votes) =>
        Math.Log10(1 + (double.IsFinite(popularity) ? Math.Max(0, popularity) : 0)) + 0.35 * Math.Log10(1d + Math.Max(0, votes));

    /// <summary><see cref="Of"/> for a query and name already normalized, with the query's words split once.</summary>
    internal static int Normalized(string query, string[] words, string name)
    {
        if (name == query) return Whole;
        if (name.StartsWith(query, StringComparison.Ordinal)) return Start;

        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 0 && words.All(w => parts.Any(p => p.StartsWith(w, StringComparison.Ordinal))) ? Words : Other;
    }
}

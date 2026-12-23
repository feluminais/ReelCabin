namespace ReelCabin.Core.Metadata;

/// <summary>Age ratings of the United States, the one country every source has them for.</summary>
public static class AgeRatings
{
    /// <summary>The country whose ratings are used.</summary>
    public const string Country = "US";

    // Movies, then shows, each from the youngest audience up.
    private static readonly string[] Order =
        ["G", "PG", "PG-13", "R", "NC-17", "TV-Y", "TV-Y7", "TV-Y7-FV", "TV-G", "TV-PG", "TV-14", "TV-MA"];

    /// <summary>The place of a rating in a list of them. Ratings from before today's come last.</summary>
    public static int Rank(string rating) => Array.IndexOf(Order, rating.ToUpperInvariant()) is var at and >= 0 ? at : Order.Length;

    /// <summary>The rating, or null for the words that say a title has none.</summary>
    public static string? Known(string? rating) =>
        rating?.Trim() is { Length: > 0 } text && text.ToUpperInvariant() is not ("NR" or "NOT RATED" or "UNRATED" or "N/A") ? text : null;
}

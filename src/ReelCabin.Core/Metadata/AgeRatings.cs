namespace ReelCabin.Core.Metadata;

/// <summary>Age ratings of the United States, the one country every source has them for.</summary>
public static class AgeRatings
{
    /// <summary>The country whose ratings are used.</summary>
    public const string Country = "US";

    /// <summary>The rating, or null for the words that say a title has none.</summary>
    public static string? Known(string? rating) =>
        rating?.Trim() is { Length: > 0 } text && text.ToUpperInvariant() is not ("NR" or "NOT RATED" or "UNRATED" or "N/A") ? text : null;
}

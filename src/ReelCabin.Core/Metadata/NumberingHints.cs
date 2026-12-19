using System.Globalization;
using System.Text.RegularExpressions;

namespace ReelCabin.Core.Metadata;

/// <summary>Reads the season an alternative title belongs to from TMDB's free-text type ("second series", "s02").</summary>
public static partial class NumberingHints
{
    private static readonly string[] Ordinals =
        ["first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth"];

    [GeneratedRegex(@"\b(?:s|season|series|part|cour)\s*0*(?<n>\d{1,2})\b|\b0*(?<n>\d{1,2})(?:st|nd|rd|th)\s+(?:season|series|cour)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NumberedType();

    [GeneratedRegex(@"\b(?<w>first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth)\s+(?:season|series|cour)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WordType();

    /// <summary>The season number the type names, or null for a type that names none ("", "Romaji").</summary>
    public static int? SeasonOf(string? type)
    {
        if (string.IsNullOrWhiteSpace(type)) return null;

        if (NumberedType().Match(type) is { Success: true } numbered
            && int.TryParse(numbered.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0)
        {
            return n;
        }

        return WordType().Match(type) is { Success: true } word
            ? Array.IndexOf(Ordinals, word.Groups["w"].Value.ToLowerInvariant()) + 1
            : null;
    }
}

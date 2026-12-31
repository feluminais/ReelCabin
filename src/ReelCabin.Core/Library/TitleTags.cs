using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Library;

/// <summary>A value of a field that titles are listed by, such as the keyword "heist".</summary>
/// <param name="Value">As it is shown: a country's name, not its code.</param>
public sealed record TitleTag(TitleFields Field, string Value);

/// <summary>
/// The values a title has of the fields that are lists of plain names. The filters, their choices and the search all read
/// them here. Genres, people in the cast, directors and languages have filters of their own (<see cref="TitleFilter"/>). A
/// genre is a tag only where two filters with a genre each are joined (<see cref="TitleFilter.And"/>).
/// </summary>
public static class TitleTags
{
    /// <summary>The fields with tags, in the order the filters list them.</summary>
    public static IReadOnlyList<TitleFields> Fields { get; } =
    [
        TitleFields.AgeRating, TitleFields.Countries, TitleFields.Status, TitleFields.Studios, TitleFields.Writers,
        TitleFields.Producers, TitleFields.Collection, TitleFields.Keywords,
    ];

    public static IEnumerable<string> Of(TitleFacts? facts, TitleFields field) => facts is null ? [] : field switch
    {
        TitleFields.Genres => facts.Genres,
        TitleFields.AgeRating => One(facts.AgeRating),
        TitleFields.Countries => facts.Countries?.Select(Countries.Name) ?? [],
        TitleFields.Status => One(facts.Status),
        TitleFields.Studios => facts.Studios?.Select(s => s.Name) ?? [],
        TitleFields.Writers => facts.Writers?.Select(p => p.Name) ?? [],
        TitleFields.Producers => facts.Producers?.Select(p => p.Name) ?? [],
        TitleFields.Collection => One(facts.Collection),
        TitleFields.Keywords => facts.Keywords ?? [],
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
    };

    public static bool Has(TitleFacts? facts, TitleTag tag) => Of(facts, tag.Field).Contains(tag.Value, StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> One(string? value) => string.IsNullOrEmpty(value) ? [] : [value];
}

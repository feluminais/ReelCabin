using ReelCabin.Core.Metadata;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>What the app calls a field of a title: on its page, in the settings and in the filters.</summary>
public static class FieldLabels
{
    /// <summary>The name within a sentence: "keywords".</summary>
    public static string InText(TitleFields field, TitleKind kind) =>
        field == TitleFields.CriticScores ? Of(field, kind) : Of(field, kind).ToLowerInvariant();

    /// <summary>One value of a tag: "Keyword", "Studio".</summary>
    public static string One(TitleFields field, TitleKind kind) => (field, kind) switch
    {
        (TitleFields.Studios, TitleKind.Show) => "Network",
        (TitleFields.Studios, _) => "Studio",
        (TitleFields.Countries, _) => "Country",
        (TitleFields.Writers, _) => "Writer",
        (TitleFields.Producers, _) => "Producer",
        (TitleFields.Keywords, _) => "Keyword",
        _ => Of(field, kind),
    };

    public static string Of(TitleFields field, TitleKind kind) => (field, kind) switch
    {
        (TitleFields.Director, TitleKind.Show) => "Creators",
        (TitleFields.Studios, TitleKind.Show) => "Networks",
        (TitleFields.Description, _) => "Description",
        (TitleFields.Tagline, _) => "Tagline",
        (TitleFields.Genres, _) => "Genres",
        (TitleFields.Keywords, _) => "Keywords",
        (TitleFields.Cast, _) => "Cast",
        (TitleFields.Director, _) => "Directors",
        (TitleFields.Writers, _) => "Writers",
        (TitleFields.Producers, _) => "Producers",
        (TitleFields.Runtime, _) => "Length",
        (TitleFields.ReleaseDate, _) => "Release date",
        (TitleFields.AgeRating, _) => "Age rating",
        (TitleFields.Countries, _) => "Countries",
        (TitleFields.Language, _) => "Language",
        (TitleFields.Studios, _) => "Studios",
        (TitleFields.Collection, _) => "Movie series", // "Collection" is what someone makes on the Collections page
        (TitleFields.Status, _) => "Status",
        (TitleFields.Episodes, _) => "Seasons and episodes",
        (TitleFields.CriticScores, _) => "Rotten Tomatoes and Metacritic",
        (TitleFields.Awards, _) => "Awards",
        (TitleFields.BoxOffice, _) => "Budget and box office",
        (TitleFields.Trailer, _) => "Trailer",
        (TitleFields.Links, _) => "Links",
        _ => field.ToString(),
    };
}

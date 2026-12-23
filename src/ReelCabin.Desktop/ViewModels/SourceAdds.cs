using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>What a source gives that no other source that is on does, as the line under it in Settings > Sources.</summary>
public static class SourceAdds
{
    private const TitleSource Keys = TitleSource.Tmdb | TitleSource.Omdb;
    private const string ImdbRatings = "IMDb ratings";

    // What they give besides the fields of a title.
    private static readonly (string Name, TitleSource From)[] Besides =
    [
        ("titles", Keys), ("posters", Keys), ("episodes", Keys),
        ("TMDB ratings", TitleSource.Tmdb), ("full cast", TitleSource.Tmdb), ("episode pictures", TitleSource.Tmdb),
        ("online filters", TitleSource.Tmdb),
        (ImdbRatings, TitleSource.Omdb),
    ];

    /// <summary>"Adds awards", or "Would add awards" while the source is off.</summary>
    public static string Line(TitleSource source, AppSettings saved)
    {
        ArgumentNullException.ThrowIfNull(saved);

        var others = saved.SourcesOn & ~source;
        // Alone, "titles" stands for the fields every key brings.
        var known = others == TitleSource.None ? Fields(Keys & ~source) : Given(others);
        var adds = Given(source).Except(known).Where(name => name != ImdbRatings || !saved.ImdbData);
        return (saved.SourcesOn.HasFlag(source) ? "Adds " : "Would add ") + string.Join(", ", adds);
    }

    private static IEnumerable<string> Given(TitleSource sources) =>
        Besides.Where(b => (b.From & sources) != TitleSource.None).Select(b => b.Name).Concat(Fields(sources));

    // By name, so that a field only one of them has for shows ("networks") counts, and one both have for movies doesn't.
    private static IEnumerable<string> Fields(TitleSource sources) => FieldCatalog.All
        .SelectMany(field => Enum.GetValues<TitleKind>().Where(kind => (field.Sources(kind) & sources) != TitleSource.None)
            .Select(kind => FieldLabels.InText(field.Field, kind)))
        .Distinct();
}

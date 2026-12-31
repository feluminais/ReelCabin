using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>One line of a title's facts: what it is, and its values.</summary>
public sealed record FactRow(string Label, IReadOnlyList<FactLink> Values);

/// <summary>What is known about a title, for the rows of its page.</summary>
/// <param name="Id">The title's id (<see cref="TitleDetails.TmdbId"/>). Null for a title no source knows.</param>
/// <param name="Details">What its source sent for its page. Null until that has arrived: the rows then hold what <paramref name="Facts"/> has.</param>
public sealed record FactSource(TitleKind Kind, int? Id, TitleFacts? Facts, TitleDetails? Details = null);

/// <summary>
/// The rows of a title's page: one for each field that is switched on and has a value, in the order of
/// <see cref="FieldCatalog"/>. The description, genres, length and cast have places of their own on the page.
/// </summary>
/// <param name="browse">Opens a page of titles. Null leaves people as text.</param>
/// <param name="openSite">Opens a page on another site: the site's name and the address. Null leaves its rows out.</param>
public sealed class FactRows(Action<BrowseTarget>? browse, Action<string, string>? openSite)
{
    public IReadOnlyList<FactRow> Of(FactSource title, TitleFields shown) => FieldCatalog.All
        .Where(f => shown.HasFlag(f.Field))
        .SelectMany(f => RowsOf(f.Field, title))
        .Where(row => row.Values.Count > 0)
        .ToList();

    private IEnumerable<FactRow> RowsOf(TitleFields field, FactSource title)
    {
        var show = title.Kind == TitleKind.Show;
        var facts = title.Details?.Facts ?? title.Facts;
        var extras = title.Details?.Extras;
        return field switch
        {
            TitleFields.Director => [Directors(show ? "Creator" : "Director", show ? "Creators" : "Directors", facts?.Directors)],
            TitleFields.AgeRating or TitleFields.Writers or TitleFields.Producers or TitleFields.Countries or TitleFields.Studios
                or TitleFields.Collection or TitleFields.Keywords => [Tags(field, title.Kind, facts)],
            TitleFields.Language => [Language(facts?.Language)],
            TitleFields.ReleaseDate => [Text(show ? "First aired" : "Released", extras?.Released?.ToString("d MMM yyyy", CultureInfo.InvariantCulture))],
            TitleFields.Status =>
            [
                Tags(field, title.Kind, facts),
                Text("Type", extras?.ShowType is { } type and not "Scripted" ? Sentence(type) : null), // nearly every show is scripted
            ],
            TitleFields.Episodes => [Text("Episodes", EpisodesOf(facts, title.Details))],
            TitleFields.CriticScores =>
            [
                Text("Rotten Tomatoes", extras?.RottenTomatoes is { } tomatoes ? string.Create(CultureInfo.InvariantCulture, $"{tomatoes}%") : null),
                Text("Metacritic", extras?.Metacritic is { } critics ? string.Create(CultureInfo.InvariantCulture, $"{critics}/100") : null),
            ],
            TitleFields.Awards => [Text("Awards", extras?.Awards)],
            TitleFields.BoxOffice => [Text("Budget", Dollars(extras?.Budget)), Text("Box office", Dollars(extras?.BoxOffice))],
            TitleFields.Trailer => [Sites("Trailer", [("YouTube", extras?.TrailerUrl)])],
            TitleFields.Links =>
            [
                Sites("Links",
                [
                    ("IMDb", title.Id is { } id ? ProviderLinks.Title(RatingSource.Imdb, title.Kind, id, title.Details?.ImdbId) : null),
                    ("TMDB", title.Id is { } tmdbId ? ProviderLinks.Title(RatingSource.Tmdb, title.Kind, tmdbId, null) : null),
                    ("Official site", extras?.Website),
                ]),
            ],
            _ => [], // shown elsewhere on the page
        };
    }

    private static FactRow Text(string label, string? value) => new(label, value is null ? [] : [new FactLink(value, null, false, null)]);

    // Each opens the page of its titles.
    private FactRow Tags(TitleFields field, TitleKind kind, TitleFacts? facts) =>
        Row(FieldLabels.One(field, kind), FieldLabels.Of(field, kind), TitleTags.Of(facts, field), value =>
        {
            var name = field == TitleFields.Status ? Sentence(value)! : value;
            return (name, Browse(BrowseTarget.Filtered(name, new TitleFilter { Tags = [new TitleTag(field, value)] })));
        });

    private FactRow Language(string? code)
    {
        if (string.IsNullOrEmpty(code)) return Text("Language", null);

        var name = TitleFilter.LanguageName(code);
        return new("Language", [new FactLink(name, null, false, Browse(BrowseTarget.Filtered(name, new TitleFilter(Language: code))))]);
    }

    private RelayCommand? Browse(BrowseTarget target) => browse is null ? null : new RelayCommand(() => browse(target));

    // A person's page needs their TMDB id for what else they made, and the name alone for what is in the library.
    private FactRow Directors(string one, string several, IEnumerable<PersonRef>? people) => Row(one, several, people,
        person => (person.Name, Browse(BrowseTarget.Of(new Facet(FacetKind.Director, person.Name, 0, Math.Max(person.Id, 0))))));

    private FactRow Sites(string label, IEnumerable<(string Name, string? Url)> sites) => Row(label, label,
        openSite is null ? null : sites.Where(s => s.Url is not null),
        site => (site.Name, new RelayCommand(() => openSite!(site.Name, site.Url!))));

    private static FactRow Row<T>(string one, string several, IEnumerable<T>? values, Func<T, (string Name, IRelayCommand? Open)> link)
    {
        var all = values?.Select(link).ToList() ?? [];
        return new(all.Count == 1 ? one : several, all.Select((v, i) => new FactLink(v.Name, null, i < all.Count - 1, v.Open)).ToList());
    }

    // "Returning Series" in the app's own case.
    private static string? Sentence(string? value) => value is { Length: > 0 } ? value[..1] + value[1..].ToLowerInvariant() : null;

    private static string? EpisodesOf(TitleFacts? facts, TitleDetails? details)
    {
        var seasons = details?.SeasonNumbers.Count(n => n > 0) ?? 0;
        if (facts?.EpisodeCount is not ({ } episodes and > 0))
            return seasons == 0 ? null : Counted(seasons, "season");

        return seasons == 0 ? Counted(episodes, "episode") : $"{Counted(episodes, "episode")} in {Counted(seasons, "season")}";
    }

    private static string Counted(int count, string what) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {what}{(count == 1 ? "" : "s")}");

    private static string? Dollars(long? amount) => amount switch
    {
        null => null,
        >= 1_000_000_000 => string.Create(CultureInfo.InvariantCulture, $"${amount / 1e9:0.##} billion"),
        >= 1_000_000 => string.Create(CultureInfo.InvariantCulture, $"${amount / 1e6:0.#} million"),
        _ => string.Create(CultureInfo.InvariantCulture, $"${amount:N0}"),
    };
}

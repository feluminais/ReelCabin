using System.Collections.Frozen;
using System.Globalization;

namespace ReelCabin.Core.Metadata.Wikidata;

/// <summary>Reads a film or a show out of its Wikidata item. The names of what the item points to come from outside.</summary>
internal sealed class WikidataItem(WikiEntity entity)
{
    /// <summary>The names a request can ask for at once.</summary>
    public const int MaxNames = 50;

    public const string ImdbId = "P345", TmdbMovie = "P4947", TmdbShow = "P4983", Class = "P31", Film = "Q11424", Series = "Q5398426";

    // Short, television, animated (two), documentary and anime films. Programmes, miniseries, animated (two), anime and web series.
    private static readonly string[] MovieClasses = [Film, "Q24862", "Q506240", "Q202866", "Q29168811", "Q93204", "Q20650540"];
    private static readonly string[] ShowClasses = [Series, "Q15416", "Q1259759", "Q581714", "Q117467246", "Q63952888", "Q526877"];

    private const string Title = "P1476", Published = "P577", PlaceOfPublication = "P291", Started = "P580", Ended = "P582";
    private const string Genre = "P136", Actor = "P161", Role = "P453", RoleName = "P4633", Director = "P57", Creator = "P170", Writer = "P58";
    private const string Producer = "P162", ExecutiveProducer = "P1431";
    private const string Country = "P495", Language = "P364", Duration = "P2047", Studio = "P272", Network = "P449", MovieSeries = "P179";
    private const string Episodes = "P1113", Website = "P856";
    private const string UnitedStates = "Q30", Minute = "Q7727", DayPrecision = "11";

    public string Id => entity.Id ?? "";

    /// <summary>The title's key in the app, made from its IMDb number. Null without one.</summary>
    public int? Key => Best(ImdbId).Select(c => ImdbKeys.FromImdb(c.Main?.Text)).FirstOrDefault(key => key is not null);

    /// <summary>Null for what is neither a film nor a show, an episode for one.</summary>
    public TitleKind? Kind =>
        Best(TmdbShow).Count > 0 || Items(Class).Any(ShowClasses.Contains) ? TitleKind.Show
        : Best(TmdbMovie).Count > 0 || Items(Class).Any(MovieClasses.Contains) ? TitleKind.Movie
        : null;

    public string Name => NameOf(entity) ?? OwnName ?? "";

    /// <summary>The title in its own language.</summary>
    public string? OwnName => Best(Title).Select(c => c.Main?.Part("text")).FirstOrDefault(text => text is not null);

    /// <summary>In how many languages there is an article about it, which grows with how well known it is.</summary>
    public int Articles => entity.Sitelinks?.Count ?? 0;

    /// <summary>The title of the English article about it.</summary>
    public string? EnglishArticle => entity.Sitelinks?.GetValueOrDefault("enwiki")?.Title;

    public int? Year => Kind == TitleKind.Show && YearOf(Started) is { } start ? start : YearOf(Published);

    /// <summary>The items whose names <see cref="Details"/> needs, at most <see cref="MaxNames"/>, roles last.</summary>
    public IReadOnlyList<string> Named()
    {
        var show = Kind == TitleKind.Show;
        return new[]
            {
                Items(Genre), Items(Country), Items(Language).Take(1), Items(show ? Creator : Director).Take(TitleFacts.MaxWriters),
                show ? [] : Items(Writer).Take(TitleFacts.MaxWriters), Items(show ? ExecutiveProducer : Producer).Take(TitleFacts.MaxProducers),
                Items(show ? Network : Studio).Take(TitleFacts.MaxStudios),
                show ? [] : Items(MovieSeries).Take(1), Actors().Select(c => c.Main!.Part("id")!), Actors().Select(RoleItem).OfType<string>(),
            }
            .SelectMany(ids => ids).Distinct().Take(MaxNames).ToList();
    }

    /// <summary>The title without its description, which Wikipedia has.</summary>
    /// <param name="names">The names of <see cref="Named"/>. One that is missing leaves its value out.</param>
    public TitleDetails Details(int key, IReadOnlyDictionary<string, string> names)
    {
        var show = Kind == TitleKind.Show;
        List<string> NamesOf(string property, int max) =>
            Items(property).Select(id => names.GetValueOrDefault(id)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Take(max).ToList();
        List<PersonRef> People(string property, int max) => NamesOf(property, max).Select(name => new PersonRef(PersonIds.FromName(name), name)).ToList();
        IReadOnlyList<T>? Some<T>(List<T> values) => values.Count > 0 ? values : null;

        var cast = Actors()
            .Select(c => (Name: names.GetValueOrDefault(c.Main!.Part("id")!), Role: RoleOf(c, names)))
            .Where(actor => actor.Name is not null)
            .Select(actor => new CastMember(PersonIds.FromName(actor.Name!), actor.Name!, actor.Role))
            .ToList();
        var runtime = Best(Duration).Where(c => c.Main?.Part("unit")?.EndsWith($"/{Minute}", StringComparison.Ordinal) == true)
            .Select(c => Amount(c.Main)).FirstOrDefault(minutes => minutes is > 0);
        var end = show ? YearOf(Ended) : null;

        return new TitleDetails(key, show ? TitleKind.Show : TitleKind.Movie, Name, Year, end, null, null, null, runtime,
            SeasonNumbers: [], // it has their number, and no episodes to fill them with
            Ongoing: show && end is null,
            ImdbId: ImdbKeys.ToImdb(key),
            Facts: new TitleFacts(
                WikidataNames.Genres(NamesOf(Genre, int.MaxValue)), cast.Select(actor => new PersonRef(actor.Id, actor.Name)).ToList(),
                People(show ? Creator : Director, TitleFacts.MaxWriters), NamesOf(Language, 1).Select(WikidataNames.Language).FirstOrDefault(), runtime,
                show ? Best(Episodes).Select(c => Amount(c.Main)).FirstOrDefault(episodes => episodes is > 0) : null)
            {
                Writers = show ? null : Some(People(Writer, TitleFacts.MaxWriters)),
                Producers = Some(People(show ? ExecutiveProducer : Producer, TitleFacts.MaxProducers)),
                Countries = Some(NamesOf(Country, int.MaxValue).Select(Countries.Code).OfType<string>().Distinct().ToList()),
                Studios = Some(NamesOf(show ? Network : Studio, TitleFacts.MaxStudios).Select(name => new StudioRef(name)).ToList()),
                Collection = show ? null : NamesOf(MovieSeries, 1).FirstOrDefault(),
            },
            From: TitleSource.Wikidata,
            Cast: cast)
        {
            Extras = new TitleExtras
            {
                Released = Released(show ? Started : Published),
                Website = Best(Website).Select(c => WebAddress.Of(c.Main?.Text)).FirstOrDefault(address => address is not null),
            },
        };
    }

    public static string? NameOf(WikiEntity entity) =>
        (entity.Labels?.GetValueOrDefault("en") ?? entity.Labels?.GetValueOrDefault("mul"))?.Value is { Length: > 0 } name ? name : null;

    // ---- statements -----------------------------------------------------------------------------

    private IEnumerable<WikiClaim> All(string property) =>
        (entity.Claims?.GetValueOrDefault(property) ?? []).Where(c => c.Rank != "deprecated" && c.Main?.Data is not null);

    // The preferred ones, or every one when none is.
    private List<WikiClaim> Best(string property)
    {
        var all = All(property).ToList();
        return all.Exists(c => c.Rank == "preferred") ? all.Where(c => c.Rank == "preferred").ToList() : all;
    }

    private IEnumerable<string> Items(string property) => Best(property).Select(c => c.Main?.Part("id")).OfType<string>();

    private IEnumerable<WikiClaim> Actors() => All(Actor).Where(c => c.Main?.Part("id") is not null).Take(TitleFacts.MaxCast);

    private static string? RoleItem(WikiClaim actor) => actor.Qualifiers?.GetValueOrDefault(Role)?.FirstOrDefault()?.Part("id");

    private static string? RoleOf(WikiClaim actor, IReadOnlyDictionary<string, string> names) =>
        actor.Qualifiers?.GetValueOrDefault(RoleName)?.FirstOrDefault()?.Text ?? (RoleItem(actor) is { } id ? names.GetValueOrDefault(id) : null);

    private static int? Amount(WikiValue? value) =>
        decimal.TryParse(value?.Part("amount"), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) && amount is > 0 and < int.MaxValue
            ? (int)Math.Round(amount)
            : null;

    // "+1995-12-15T00:00:00Z". The month and the day of a date known by its year alone say nothing, whatever they are.
    private int? YearOf(string property) => Best(property)
        .Select(c => c.Main?.Part("time") is ['+', .. var time] && int.TryParse(time.AsSpan(0, Math.Min(4, time.Length)),
            NumberStyles.None, CultureInfo.InvariantCulture, out var year) ? year : (int?)null)
        .Min();

    private DateOnly? Released(string property)
    {
        var dates = Best(property)
            .Where(c => c.Main?.Part("precision") == DayPrecision && c.Main.Part("time") is { Length: >= 11 })
            .Select(c => (
                American: c.Qualifiers?.GetValueOrDefault(PlaceOfPublication)?.Exists(place => place.Part("id") == UnitedStates) == true,
                Date: DateOnly.TryParseExact(c.Main!.Part("time")!.AsSpan(1, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                    ? date : (DateOnly?)null))
            .Where(d => d.Date is not null)
            .OrderByDescending(d => d.American).ThenBy(d => d.Date)
            .ToList();
        return dates.Count > 0 ? dates[0].Date : null;
    }
}

/// <summary>Wikidata's names for things the app has its own names for.</summary>
internal static class WikidataNames
{
    // A word in the name of a Wikidata genre ("epic crime drama film"), and the genre the other sources call it.
    private static readonly FrozenDictionary<string, string> GenreWords = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["action"] = "Action", ["adventure"] = "Adventure", ["animated"] = "Animation", ["animation"] = "Animation", ["anime"] = "Animation",
        ["comedy"] = "Comedy", ["sitcom"] = "Comedy", ["crime"] = "Crime", ["gangster"] = "Crime", ["documentary"] = "Documentary",
        ["drama"] = "Drama", ["family"] = "Family", ["children's"] = "Family", ["fantasy"] = "Fantasy", ["historical"] = "History",
        ["horror"] = "Horror", ["musical"] = "Music", ["music"] = "Music", ["mystery"] = "Mystery", ["romance"] = "Romance",
        ["romantic"] = "Romance", ["scifi"] = "Science Fiction", ["thriller"] = "Thriller", ["war"] = "War", ["western"] = "Western",
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The genres, named as TMDB names them, so that a filter finds a title whichever source it is from. Wikidata's own
    /// are many and narrow ("heist film"): one with no such name is left out.
    /// </summary>
    public static IReadOnlyList<string> Genres(IEnumerable<string> names) =>
        names.SelectMany(name => name.Replace("science fiction", "scifi", StringComparison.OrdinalIgnoreCase).Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries))
            .Select(word => GenreWords.GetValueOrDefault(word)).OfType<string>().Distinct().ToList();

    /// <summary>The code of a language: "English", or a variety of it, "American English".</summary>
    public static string? Language(string name) => Languages.Code(name) ?? Languages.Code(name[(name.LastIndexOf(' ') + 1)..]);
}

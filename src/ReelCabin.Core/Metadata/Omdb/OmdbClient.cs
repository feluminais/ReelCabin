using System.Collections.Frozen;
using System.Globalization;
using System.Net;
using System.Text.Json;
using ReelCabin.Core.Activity;

namespace ReelCabin.Core.Metadata.Omdb;

/// <summary>
/// The only place the app talks to OMDb. With a TMDB key it only serves IMDb ratings (<see cref="IRatingLookup"/>).
/// Without one it is the title source as well (<see cref="IMetadataProvider"/>), keying titles by their IMDb number as
/// a negative id (<see cref="ImdbKeys"/>). Failures become <see cref="MetadataUnavailableException"/>. The OMDb key
/// never reaches a log line or an exception message, and every request is counted against the <see cref="ApiBudget"/>.
/// </summary>
/// <remarks>
/// OMDb has no people ids, no episode stills and no seasons numbered 0, and it lists a season without the episodes'
/// descriptions. Its search has no popularity, so a result's place in the list stands in for it.
/// </remarks>
public sealed class OmdbClient : IRatingLookup, IMetadataProvider, ITitleSource
{
    public const string BaseUrl = "https://www.omdbapi.com/";

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private static readonly char[] YearDashes = ['–', '-', '—'];
    private static readonly Lazy<FrozenDictionary<string, string>> LanguageCodes = new(BuildLanguageCodes);

    private readonly HttpClient _http;
    private readonly Func<string?> _keyAccessor;
    private readonly ActivityHub _hub;
    private readonly ApiBudget? _budget;
    private readonly ServiceLog _log;

    public OmdbClient(HttpClient http, Func<string?> keyAccessor, ActivityHub hub, ApiBudget? budget = null,
        TimeProvider? timeProvider = null)
    {
        _http = http;
        _keyAccessor = keyAccessor;
        _hub = hub;
        _budget = budget;
        _log = new ServiceLog(hub, ApiService.Omdb, timeProvider);
    }

    // ---- IRatingLookup --------------------------------------------------------------------------

    public async Task<ImdbRating?> GetTitleAsync(string imdbId, CancellationToken ct)
    {
        var title = await GetAsync<OmdbTitle>([("i", imdbId)], t => t.Response, t => t.Error, ct).ConfigureAwait(false);
        return title is null ? null : RatingOf(title.ImdbRating, title.ImdbVotes);
    }

    public async Task<IReadOnlyDictionary<int, ImdbRating>> GetSeasonAsync(string showImdbId, int season, CancellationToken ct)
    {
        var dto = await GetSeasonDtoAsync(showImdbId, season, ct).ConfigureAwait(false);

        var ratings = new Dictionary<int, ImdbRating>();
        foreach (var episode in dto?.Episodes ?? [])
        {
            if (EpisodeNumber(episode) is not { } number) continue;
            if (RatingOf(episode.ImdbRating, null) is { } rating) ratings[number] = rating;
        }

        return ratings;
    }

    public async Task<IReadOnlyList<ImdbListedEpisode>?> GetEpisodeListAsync(string showImdbId, int season, CancellationToken ct)
    {
        var dto = await GetSeasonDtoAsync(showImdbId, season, ct).ConfigureAwait(false);
        if (dto?.Episodes is not { Count: > 0 } episodes) return null; // OMDb has no such season

        return [.. episodes.Select(e => EpisodeNumber(e) is { } number ? new ImdbListedEpisode(number, Text(e.Title) ?? "", DateOf(e.Released)) : null)
            .OfType<ImdbListedEpisode>()];
    }

    // ---- IMetadataProvider ----------------------------------------------------------------------

    public async Task<IReadOnlyList<SearchCandidate>> SearchAsync(string title, int? year, TitleKind kind, CancellationToken ct)
    {
        List<(string, string)> query = [("s", title), ("type", kind == TitleKind.Show ? "series" : "movie")];
        if (year is { } y) query.Add(("y", y.ToString(CultureInfo.InvariantCulture)));

        return await SearchAsync(query, title, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SearchCandidate>> SearchAnyAsync(string query, CancellationToken ct) =>
        await SearchAsync([("s", query)], query, ct).ConfigureAwait(false);

    /// <summary>
    /// OMDb refuses to search for a very short title ("Up", "It", "Us"): too many results. It still answers with the
    /// one title of exactly that name.
    /// </summary>
    private async Task<IReadOnlyList<SearchCandidate>> SearchAsync(
        IReadOnlyList<(string Key, string Value)> query, string title, CancellationToken ct)
    {
        if (await GetAsync<OmdbSearch>(query, s => s.Response, s => s.Error, ct).ConfigureAwait(false) is { } found) return Candidates(found);
        if (title.Trim().Length > ShortTitle) return [];

        var exact = query.Select(p => p.Key == "s" ? ("t", p.Value) : p).ToList();
        return await GetAsync<OmdbTitle>(exact, t => t.Response, t => t.Error, ct).ConfigureAwait(false) is { } one
            ? Candidates(new OmdbSearch
            {
                Search = [new OmdbSearchItem { Title = one.Title, Year = one.Year, ImdbId = one.ImdbId, Type = one.Type, Poster = one.Poster }],
            })
            : [];
    }

    private const int ShortTitle = 3;

    public async Task<(int TmdbId, TitleKind Kind)?> FindByImdbIdAsync(string imdbId, CancellationToken ct)
    {
        var title = await GetAsync<OmdbTitle>([("i", imdbId)], t => t.Response, t => t.Error, ct).ConfigureAwait(false);
        if (title is null || ImdbKeys.FromImdb(title.ImdbId) is not { } id || KindOf(title.Type) is not { } kind) return null;

        return (id, kind);
    }

    /// <exception cref="MetadataUnavailableException">Also when the id is not an OMDb one or OMDb has no such title.</exception>
    public async Task<TitleDetails> GetTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        var imdbId = ImdbIdOf(tmdbId);
        var title = await GetAsync<OmdbTitle>([("i", imdbId), ("plot", "short")], t => t.Response, t => t.Error, ct).ConfigureAwait(false)
                    ?? throw new MetadataUnavailableException(UnavailableReason.NotFound, "OMDb has no such title.", service: ApiService.Omdb);

        return Details(tmdbId, KindOf(title.Type) ?? kind, title);
    }

    /// <exception cref="MetadataUnavailableException">Also when OMDb has no such season.</exception>
    public async Task<SeasonDetails> GetSeasonAsync(int showTmdbId, int season, CancellationToken ct)
    {
        var dto = await GetSeasonDtoAsync(ImdbIdOf(showTmdbId), season, ct).ConfigureAwait(false)
                  ?? throw new MetadataUnavailableException(UnavailableReason.NotFound, "OMDb has no such season.", service: ApiService.Omdb);

        var episodes = new List<EpisodeDetails>();
        foreach (var e in dto.Episodes ?? [])
        {
            if (EpisodeNumber(e) is not { } number) continue;

            var rating = RatingOf(e.ImdbRating, null);
            episodes.Add(new EpisodeDetails(season, number, Text(e.Title) ?? "", null, DateOf(e.Released),
                ImdbRating: rating?.Value, ImdbId: Text(e.ImdbId)));
        }

        return new SeasonDetails(season, episodes) { From = TitleSource.Omdb };
    }

    public async Task<string?> GetEpisodeOverviewAsync(string episodeImdbId, CancellationToken ct)
    {
        var episode = await GetAsync<OmdbTitle>([("i", episodeImdbId), ("plot", "short")], t => t.Response, t => t.Error, ct)
            .ConfigureAwait(false);
        return Text(episode?.Plot);
    }

    public static string NormalizeKey(string? raw) => (raw ?? "").Trim();

    public static bool IsValidFormat(string key) =>
        key.Length > 0
        && !key.Contains("://", StringComparison.Ordinal)
        && key.All(c => c is >= '!' and <= '~');

    /// <summary>Tests an OMDb key without changing saved settings.</summary>
    public async Task<KeyCheckResult> VerifyKeyAsync(string rawKey, CancellationToken ct)
    {
        var key = NormalizeKey(rawKey);
        if (!IsValidFormat(key))
            return new KeyCheckResult(KeyCheckStatus.InvalidFormat);

        var uri = new Uri($"{BaseUrl}?apikey={Uri.EscapeDataString(key)}&i=tt0133093");
        HttpResponseMessage reply;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            reply = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            return new KeyCheckResult(KeyCheckStatus.Offline);
        }

        using (reply)
        {
            if (reply.StatusCode == HttpStatusCode.Unauthorized)
            {
                _hub.SetRatingsKeyState(KeyState.Rejected);
                return new KeyCheckResult(KeyCheckStatus.Rejected);
            }

            if (reply.StatusCode == HttpStatusCode.TooManyRequests)
                return new KeyCheckResult(KeyCheckStatus.Error, "OMDb request limit reached.");

            if (!reply.IsSuccessStatusCode)
                return new KeyCheckResult(KeyCheckStatus.Error, $"OMDb answered {(int)reply.StatusCode}.");

            try
            {
                var body = await reply.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var dto = JsonSerializer.Deserialize<OmdbTitle>(body, Json);
                if (dto is null) return new KeyCheckResult(KeyCheckStatus.Error, "OMDb sent an unreadable response.");
                if (string.Equals(dto.Response, "False", StringComparison.OrdinalIgnoreCase))
                {
                    var err = dto.Error ?? "";
                    if (err.Contains("API key", StringComparison.OrdinalIgnoreCase))
                    {
                        _hub.SetRatingsKeyState(KeyState.Rejected);
                        return new KeyCheckResult(KeyCheckStatus.Rejected);
                    }
                    if (err.Contains("limit", StringComparison.OrdinalIgnoreCase))
                        return new KeyCheckResult(KeyCheckStatus.Error, "OMDb request limit reached.");
                }

                _hub.SetRatingsKeyState(KeyState.Ok);
                _log.Answered();
                return new KeyCheckResult(KeyCheckStatus.Valid);
            }
            catch (JsonException)
            {
                return new KeyCheckResult(KeyCheckStatus.Error, "OMDb sent an unreadable response.");
            }
        }
    }

    // ---- requests -------------------------------------------------------------------------------

    // Season 0 holds TMDB's specials. OMDb has none, and asking would only spend a request.
    private Task<OmdbSeason?> GetSeasonDtoAsync(string showImdbId, int season, CancellationToken ct) => season <= 0
        ? Task.FromResult<OmdbSeason?>(null)
        : GetAsync<OmdbSeason>([("i", showImdbId), ("Season", season.ToString(CultureInfo.InvariantCulture))], s => s.Response,
            s => s.Error, ct);

    // Null when OMDb answered "not found" (or "too many results" for a short search) for the query.
    private async Task<T?> GetAsync<T>(IEnumerable<(string Key, string Value)> query, Func<T, string?> response,
        Func<T, string?> error, CancellationToken ct)
        where T : class
    {
        var raw = _keyAccessor();
        if (string.IsNullOrWhiteSpace(raw))
        {
            _hub.SetRatingsKeyState(KeyState.Missing);
            throw new MetadataUnavailableException(UnavailableReason.NoKey, "No OMDb key is set.", service: ApiService.Omdb);
        }

        var key = NormalizeKey(raw);
        if (!IsValidFormat(key))
        {
            _hub.SetRatingsKeyState(KeyState.Rejected);
            _log.KeyRejected("Paste your OMDb API key on its own in Settings.");
            throw new MetadataUnavailableException(UnavailableReason.KeyRejected, "OMDb API key has an invalid format.", service: ApiService.Omdb);
        }

        if (_budget is not null && !_budget.TryTake(ApiService.Omdb))
        {
            var retryAt = _budget.NextAvailable(ApiService.Omdb);
            _log.Limited(retryAt);
            throw new MetadataUnavailableException(UnavailableReason.RateLimited, "OMDb request limit reached.", retryAt, ApiService.Omdb);
        }

        _log.Allowed();

        var pairs = new List<string> { $"apikey={Uri.EscapeDataString(key)}" };
        pairs.AddRange(query.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
        var uri = new Uri($"{BaseUrl}?{string.Join('&', pairs)}");

        HttpResponseMessage reply;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            reply = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            // No HTTP status means we never reached OMDb. The inner message is dropped on purpose: it can carry the URL.
            _log.Unreachable(ex);
            throw new MetadataUnavailableException(UnavailableReason.Offline, "OMDb is unreachable.", service: ApiService.Omdb);
        }

        using (reply)
        {
            _log.Reached();
            if (reply.StatusCode == HttpStatusCode.Unauthorized) throw KeyRejected();

            if (reply.StatusCode == HttpStatusCode.TooManyRequests)
            {
                _log.Failed("OMDb says its request limit is reached.");
                throw new MetadataUnavailableException(UnavailableReason.RateLimited, "OMDb request limit reached.", service: ApiService.Omdb);
            }

            if (!reply.IsSuccessStatusCode)
            {
                var message = (int)reply.StatusCode >= 500
                    ? "OMDb is temporarily unavailable."
                    : $"OMDb answered {(int)reply.StatusCode}.";
                _log.Failed(message);
                throw new MetadataUnavailableException(UnavailableReason.ServerError, message, service: ApiService.Omdb);
            }

            T? dto;
            try
            {
                var body = await reply.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                dto = JsonSerializer.Deserialize<T>(body, Json) ?? throw new JsonException("Empty response.");
            }
            catch (JsonException)
            {
                _log.Failed("OMDb sent an unreadable response.");
                throw new MetadataUnavailableException(UnavailableReason.ServerError, "OMDb sent an unreadable response.", service: ApiService.Omdb);
            }

            if (!string.Equals(response(dto), "False", StringComparison.OrdinalIgnoreCase))
            {
                _hub.SetRatingsKeyState(KeyState.Ok);
                _log.Answered();
                return dto;
            }

            var text = error(dto) ?? "";
            if (text.Contains("API key", StringComparison.OrdinalIgnoreCase)) throw KeyRejected();

            if (text.Contains("limit", StringComparison.OrdinalIgnoreCase))
            {
                // OMDb's own count of the day, which can run ahead of ours (the key is used elsewhere too). It gives no time.
                _log.Failed("OMDb says its request limit is reached.");
                throw new MetadataUnavailableException(UnavailableReason.RateLimited, "OMDb request limit reached.", service: ApiService.Omdb);
            }

            _hub.SetRatingsKeyState(KeyState.Ok); // OMDb answered for our key: it just doesn't know this id or query
            _log.Answered();
            return null;
        }
    }

    private MetadataUnavailableException KeyRejected()
    {
        _hub.SetRatingsKeyState(KeyState.Rejected);
        _log.KeyRejected();
        return new MetadataUnavailableException(UnavailableReason.KeyRejected, "OMDb rejected the API key.", service: ApiService.Omdb);
    }

    // ---- as one of the title sources: asked with the ids a title is known by ---------------------

    TitleSource ITitleSource.Id => TitleSource.Omdb;

    bool ITitleSource.IsOn => !string.IsNullOrWhiteSpace(_keyAccessor());

    bool ITitleSource.Knows(TitleIds ids) => ImdbKeys.FromImdb(ids.ImdbId) is not null;

    Task<TitleDetails> ITitleSource.GetTitleAsync(TitleIds ids, CancellationToken ct) =>
        GetTitleAsync(OwnId(ids), ids.Kind, ct);

    Task<SeasonDetails> ITitleSource.GetSeasonAsync(TitleIds ids, int season, CancellationToken ct) =>
        GetSeasonAsync(OwnId(ids), season, ct);

    private static int OwnId(TitleIds ids) =>
        ImdbKeys.FromImdb(ids.ImdbId) ?? throw new ArgumentException("No IMDb id is known for this title.", nameof(ids));

    private static string ImdbIdOf(int id) => ImdbKeys.IsImdbKey(id)
        ? ImdbKeys.ToImdb(id)
        : throw new MetadataUnavailableException(UnavailableReason.ServerError, "OMDb only knows titles by their IMDb id.", service: ApiService.Omdb);

    // ---- mapping --------------------------------------------------------------------------------

    private static List<SearchCandidate> Candidates(OmdbSearch found)
    {
        var candidates = new List<SearchCandidate>();
        foreach (var item in found.Search ?? [])
        {
            if (ImdbKeys.FromImdb(item.ImdbId) is not { } id || KindOf(item.Type) is not { } kind) continue;

            // OMDb lists the best matches first. The place in the list stands in for TMDB's popularity.
            var popularity = Math.Max(1, 10 - candidates.Count) * 10.0;
            candidates.Add(new SearchCandidate(id, kind, Text(item.Title) ?? "", null, YearsOf(item.Year).Start, popularity,
                null, OmdbPosters.FromUrl(Text(item.Poster)), null));
        }

        return candidates;
    }

    private static TitleDetails Details(int id, TitleKind kind, OmdbTitle t)
    {
        var (start, end, open) = YearsOf(t.Year);
        var seasons = kind == TitleKind.Show && int.TryParse(t.TotalSeasons, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                      && count > 0
            ? Enumerable.Range(1, count).ToList()
            : [];
        var rating = RatingOf(t.ImdbRating, t.ImdbVotes);
        var runtime = MinutesOf(t.Runtime);
        var people = kind == TitleKind.Show ? Text(t.Writer) ?? Text(t.Director) : Text(t.Director);
        var actors = People(t.Actors);

        return new TitleDetails(id, kind, Text(t.Title) ?? "", start, kind == TitleKind.Show && !open ? end ?? start : null,
            Text(t.Plot), null, OmdbPosters.FromUrl(Text(t.Poster)), runtime, seasons,
            Ongoing: kind == TitleKind.Show && open,
            ImdbId: Text(t.ImdbId),
            ImdbRating: rating?.Value,
            ImdbVotes: rating?.Votes ?? 0,
            Facts: new TitleFacts(Names(t.Genre).ToList(), actors, People(people), LanguageOf(t.Language), runtime)
            {
                // A show's writers are who it credits as the creators, above.
                Writers = kind == TitleKind.Movie && People(t.Writer) is { Count: > 0 } writers ? writers.Take(TitleFacts.MaxWriters).ToList() : null,
                Countries = Names(t.Country).Select(Countries.Code).OfType<string>().ToList() is { Count: > 0 } countries ? countries : null,
                Studios = kind == TitleKind.Movie && Names(t.Production).Select(n => new StudioRef(n)).ToList() is { Count: > 0 } studios ? studios : null,
                AgeRating = AgeRatings.Known(t.Rated),
            },
            From: TitleSource.Omdb,
            Cast: actors.Select(p => new CastMember(p.Id, p.Name)).ToList()) // names only: OMDb gives no roles
        {
            Extras = new TitleExtras
            {
                Released = ReleaseOf(t.Released),
                RottenTomatoes = ScoreOf(t, "Rotten Tomatoes"),
                Metacritic = ScoreOf(t, "Metacritic"),
                Awards = Text(t.Awards),
                BoxOffice = DollarsOf(t.BoxOffice),
                Website = WebAddress.Of(Text(t.Website)),
            },
        };
    }

    // "87%" or "74/100".
    private static int? ScoreOf(OmdbTitle t, string source) =>
        t.Ratings?.Find(r => r.Source == source)?.Value is { } value
        && int.TryParse(value.AsSpan(0, value.AsSpan().IndexOfAny('%', '/') is var end and > 0 ? end : value.Length),
            NumberStyles.None, CultureInfo.InvariantCulture, out var score) && score <= 100
            ? score
            : null;

    // "$292,587,330".
    private static long? DollarsOf(string? text) =>
        Text(text) is ['$', .. var amount] && long.TryParse(amount, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var dollars)
        && dollars > 0
            ? dollars
            : null;

    private static DateOnly? ReleaseOf(string? text) =>
        DateOnly.TryParseExact(Text(text), "d MMM yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    private static TitleKind? KindOf(string? type) => type?.ToUpperInvariant() switch
    {
        "MOVIE" => TitleKind.Movie,
        "SERIES" => TitleKind.Show,
        _ => null,
    };

    private static int? EpisodeNumber(OmdbEpisode episode) =>
        int.TryParse(episode.Episode, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>"N/A" and blanks are no value.</summary>
    private static string? Text(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Trim() == "N/A" ? null : value.Trim();

    // "2010", "2011–2019", or "2022–" for a show still running.
    private static (int? Start, int? End, bool Open) YearsOf(string? text)
    {
        if (Text(text) is not { } years) return (null, null, false);

        var parts = years.Split(YearDashes);
        int? Year(string part) => int.TryParse(part.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var y) ? y : null;

        return parts.Length == 1
            ? (Year(parts[0]), null, false)
            : (Year(parts[0]), Year(parts[1]), string.IsNullOrWhiteSpace(parts[1]));
    }

    private static DateOnly? DateOf(string? text) =>
        DateOnly.TryParseExact(Text(text), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    // "57 min".
    private static int? MinutesOf(string? text)
    {
        if (Text(text) is not { } runtime) return null;

        var digits = new string(runtime.TakeWhile(char.IsAsciiDigit).ToArray());
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) && minutes > 0 ? minutes : null;
    }

    // "Bryan Cranston, Aaron Paul". A writer can carry a role, "Vince Gilligan (creator)".
    private static IEnumerable<string> Names(string? list) =>
        (Text(list) ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Select(name => name.IndexOf('(', StringComparison.Ordinal) is var paren and > 0 ? name[..paren].Trim() : name)
        .Where(name => name.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase);

    private static List<PersonRef> People(string? list) =>
        Names(list).Take(TitleFacts.MaxCast).Select(name => new PersonRef(PersonId(name), name)).ToList();

    /// <summary>OMDb has no people ids. A negative id made from the name keeps a person the same across titles and apart from TMDB's.</summary>
    internal static int PersonId(string name)
    {
        var hash = 2166136261u;
        foreach (var c in name.ToUpperInvariant())
        {
            hash ^= c;
            hash *= 16777619u;
        }

        return -(int)(hash & 0x3FFFFFFF) - 1;
    }

    // The first language OMDb lists ("English, Spanish") as an ISO 639-1 code, as TMDB gives it.
    private static string? LanguageOf(string? list) =>
        Names(list).FirstOrDefault() is { } first && LanguageCodes.Value.TryGetValue(first, out var code) ? code : null;

    private static FrozenDictionary<string, string> BuildLanguageCodes()
    {
        var codes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.NeutralCultures))
        {
            if (culture.TwoLetterISOLanguageName.Length == 2) codes.TryAdd(culture.EnglishName, culture.TwoLetterISOLanguageName);
        }

        return codes.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>"N/A" is OMDb's word for no rating. It is "no rating", not a zero.</summary>
    private static ImdbRating? RatingOf(string? rating, string? votes)
    {
        if (!double.TryParse(rating, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value <= 0) return null;

        var count = int.TryParse(votes?.Replace(",", "", StringComparison.Ordinal), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        return new ImdbRating(value, count);
    }
}

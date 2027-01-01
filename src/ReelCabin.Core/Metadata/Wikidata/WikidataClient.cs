using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using ReelCabin.Core.Activity;

namespace ReelCabin.Core.Metadata.Wikidata;

/// <summary>
/// The only place the app talks to Wikidata and Wikipedia: the title source that needs no key. Titles are keyed by their
/// IMDb number (<see cref="ImdbKeys"/>), so one without an IMDb id is not offered. Nothing is sent while
/// <paramref name="isOn"/> says no. Every request names the app and where its code is, as Wikimedia asks, and carries
/// nothing about the person or their files but the title searched for.
/// </summary>
/// <remarks>
/// Wikidata has no posters, no ratings and no lists of episodes. Its search matches whole words of a name, and has no
/// popularity: the number of languages with an article about a title stands in for it.
/// </remarks>
public sealed class WikidataClient(
    HttpClient http, Func<bool> isOn, ActivityHub hub, ApiBudget? budget = null, TimeProvider? timeProvider = null)
    : IMetadataProvider, ITitleSource
{
    /// <summary>Wikimedia allows 200 a minute.</summary>
    private const int RequestsPerSecond = 3;

    private const int MaxFound = 10;
    private const int MaxWords = 150;
    private const string Api = "https://www.wikidata.org/w/api.php";
    private const string Summary = "https://en.wikipedia.org/api/rest_v1/page/summary/";
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(5);
    private static readonly JsonSerializerOptions Json = new();

    private readonly RequestQueue _queue = new(
        new ServiceGate(ApiService.Wikimedia, RetryAfter, hub, budget, timeProvider), RequestsPerSecond, timeProvider);

    // The names of genres, countries and people, which titles share, and the item of each title a search found.
    private readonly ConcurrentDictionary<string, string> _names = new();
    private readonly ConcurrentDictionary<int, string> _items = new();

    // ---- IMetadataProvider ----------------------------------------------------------------------

    public Task<IReadOnlyList<SearchCandidate>> SearchAsync(string title, int? year, TitleKind kind, CancellationToken ct) =>
        FindAsync(title, year, kind, ct);

    public Task<IReadOnlyList<SearchCandidate>> SearchAnyAsync(string query, CancellationToken ct) => FindAsync(query, null, null, ct);

    public async Task<(int TmdbId, TitleKind Kind)?> FindByImdbIdAsync(string imdbId, CancellationToken ct) =>
        ImdbKeys.FromImdb(imdbId) is { } key && await ItemAsync(key, ct).ConfigureAwait(false) is { Kind: { } kind } ? (key, kind) : null;

    /// <exception cref="MetadataUnavailableException">Also when Wikidata has no item with this IMDb number.</exception>
    public async Task<TitleDetails> GetTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        var item = ImdbKeys.IsImdbKey(tmdbId) ? await ItemAsync(tmdbId, ct).ConfigureAwait(false) : null;
        if (item?.Kind is null)
            throw new MetadataUnavailableException(UnavailableReason.NotFound, "Wikidata has no such title.", service: ApiService.Wikimedia);

        var title = item.Details(tmdbId, await NamesAsync(item.Named(), ct).ConfigureAwait(false));
        try
        {
            return await SummaryAsync(item, ct).ConfigureAwait(false) is { } about
                ? title with { Overview = about.Text, OverviewUrl = about.Address }
                : title;
        }
        catch (MetadataUnavailableException e)
        {
            return title with { Unfilled = e.Problem }; // never the reason a title cannot be read
        }
    }

    /// <summary>
    /// A season without episodes: Wikidata lists none. <see cref="SeasonDetails.From"/> says so, and a file's own numbers
    /// then stand for the episode.
    /// </summary>
    public Task<SeasonDetails> GetSeasonAsync(int showTmdbId, int season, CancellationToken ct) => isOn()
        ? Task.FromResult(new SeasonDetails(season, []) { From = TitleSource.Wikidata })
        : throw Off();

    // ---- as one of the title sources --------------------------------------------------------------

    TitleSource ITitleSource.Id => TitleSource.Wikidata;

    bool ITitleSource.IsOn => isOn();

    bool ITitleSource.Knows(TitleIds ids) => ImdbKeys.FromImdb(ids.ImdbId) is not null;

    Task<TitleDetails> ITitleSource.GetTitleAsync(TitleIds ids, CancellationToken ct) => GetTitleAsync(OwnId(ids), ids.Kind, ct);

    Task<SeasonDetails> ITitleSource.GetSeasonAsync(TitleIds ids, int season, CancellationToken ct) => GetSeasonAsync(OwnId(ids), season, ct);

    private static int OwnId(TitleIds ids) =>
        ImdbKeys.FromImdb(ids.ImdbId) ?? throw new ArgumentException("No IMDb id is known for this title.", nameof(ids));

    // ---- questions --------------------------------------------------------------------------------

    private async Task<IReadOnlyList<SearchCandidate>> FindAsync(string title, int? year, TitleKind? kind, CancellationToken ct)
    {
        if (Words(title) is not { Length: > 0 } words) return [];

        // The year as a word finds the title by its description ("1995 film by Michael Mann"), ahead of others of its name.
        // Not every description has one.
        var found = await CandidatesAsync(year is { } y ? string.Create(CultureInfo.InvariantCulture, $"inlabel:\"{words}\" {y}") : $"inlabel:\"{words}\"", kind, ct)
            .ConfigureAwait(false);
        if (year is null || found.Any(c => c.Year is { } itsYear && Math.Abs(itsYear - year.Value) <= 1)) return found;

        var others = await CandidatesAsync($"inlabel:\"{words}\"", kind, ct).ConfigureAwait(false);
        return found.Concat(others).DistinctBy(c => c.TmdbId).ToList();
    }

    // Only films or shows with an IMDb number: those with a TMDB id, or of the class most have.
    private async Task<IReadOnlyList<SearchCandidate>> CandidatesAsync(string question, TitleKind? kind, CancellationToken ct)
    {
        const string movies = $"{WikidataItem.TmdbMovie}|{WikidataItem.Class}={WikidataItem.Film}";
        const string shows = $"{WikidataItem.TmdbShow}|{WikidataItem.Class}={WikidataItem.Series}";
        var either = kind switch { TitleKind.Movie => movies, TitleKind.Show => shows, _ => $"{movies}|{shows}" };
        var found = await SearchAsync($"{question} haswbstatement:{WikidataItem.ImdbId} haswbstatement:{either}", ct).ConfigureAwait(false);

        var candidates = new List<SearchCandidate>();
        foreach (var item in await ItemsAsync(found, ct).ConfigureAwait(false))
        {
            if (item.Key is not { } key || item.Kind is not { } itsKind || (kind is not null && kind != itsKind)) continue;

            _items[key] = item.Id;
            candidates.Add(new SearchCandidate(key, itsKind, item.Name, item.OwnName, item.Year, item.Articles, null, null, null));
        }

        return candidates;
    }

    // Quotes, colons and stars would be read as part of the question, and a question over 300 characters is refused.
    private static string Words(string title)
    {
        var words = new StringBuilder();
        foreach (var c in title.Take(MaxWords)) words.Append(char.IsLetterOrDigit(c) || c == '\'' ? c : ' ');
        return string.Join(' ', words.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private async Task<WikidataItem?> ItemAsync(int key, CancellationToken ct)
    {
        if (!_items.TryGetValue(key, out var id))
        {
            id = (await SearchAsync($"haswbstatement:{WikidataItem.ImdbId}={ImdbKeys.ToImdb(key)}", ct).ConfigureAwait(false)).FirstOrDefault();
            if (id is null) return null;
        }

        var item = (await ItemsAsync([id], ct).ConfigureAwait(false)).FirstOrDefault();
        if (item?.Id == id) _items[key] = id;
        return item;
    }

    private async Task<IReadOnlyList<string>> SearchAsync(string question, CancellationToken ct)
    {
        var answer = await AskAsync<WikiSearch>(
            [("action", "query"), ("list", "search"), ("srsearch", question), ("srprop", ""), ("srlimit", MaxFound.ToString(CultureInfo.InvariantCulture))],
            ct).ConfigureAwait(false);
        return (answer.Query?.Search ?? []).Select(hit => hit.Title).OfType<string>().ToList();
    }

    private async Task<IReadOnlyList<WikidataItem>> ItemsAsync(IReadOnlyList<string> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];

        var answer = await AskAsync<WikiEntities>(
            [("action", "wbgetentities"), ("ids", string.Join('|', ids)), ("props", "labels|claims|sitelinks"), ("languages", "en|mul")], ct)
            .ConfigureAwait(false);
        return ids.Select(id => answer.Entities?.GetValueOrDefault(id)).OfType<WikiEntity>().Select(entity => new WikidataItem(entity)).ToList();
    }

    private async Task<IReadOnlyDictionary<string, string>> NamesAsync(IReadOnlyList<string> ids, CancellationToken ct)
    {
        var missing = ids.Where(id => !_names.ContainsKey(id)).ToList();
        if (missing.Count > 0)
        {
            var answer = await AskAsync<WikiEntities>(
                [("action", "wbgetentities"), ("ids", string.Join('|', missing)), ("props", "labels"), ("languages", "en|mul")], ct).ConfigureAwait(false);
            foreach (var (id, entity) in answer.Entities ?? [])
            {
                if (WikidataItem.NameOf(entity) is { } name) _names[id] = name;
            }
        }

        return ids.Where(_names.ContainsKey).ToDictionary(id => id, id => _names[id]);
    }

    /// <summary>The first paragraph of the title's English article. Null without one, or when the article is about something else.</summary>
    private async Task<(string Text, string? Address)?> SummaryAsync(WikidataItem item, CancellationToken ct)
    {
        if (item.EnglishArticle is not { Length: > 0 } article) return null;

        var answer = await SendAsync(new Uri($"{Summary}{Uri.EscapeDataString(article.Replace(' ', '_'))}?redirect=true"), ct).ConfigureAwait(false);
        if (answer is null) return null;

        var page = Read<WikiSummary>(answer);
        _queue.Gate.Answered();
        return page is { Type: "standard", Extract: { Length: > 0 } text } summary && summary.Item == item.Id
            ? (text, WebAddress.Of(summary.Addresses?.Desktop?.Page))
            : null;
    }

    // ---- requests -------------------------------------------------------------------------------

    private async Task<T> AskAsync<T>(IReadOnlyList<(string Key, string Value)> question, CancellationToken ct)
        where T : WikiAnswer
    {
        var pairs = question.Concat([("format", "json"), ("formatversion", "2")])
            .Select(p => $"{Uri.EscapeDataString(p.Item1)}={Uri.EscapeDataString(p.Item2)}");
        var answer = Read<T>(await SendAsync(new Uri($"{Api}?{string.Join('&', pairs)}"), ct).ConfigureAwait(false) ?? "{}");
        if (answer.Error is null)
        {
            _queue.Gate.Answered();
            return answer;
        }

        if (answer.Error.Code is "ratelimited" or "maxlag") throw _queue.Gate.Pause();

        // A fault of its own or of its search passes. Any other code is about the question.
        var ownFault = answer.Error.Code is not { } code
            || code.StartsWith("internal_api_error", StringComparison.Ordinal) || code.StartsWith("cirrussearch", StringComparison.Ordinal);
        var message = $"Wikidata answered {answer.Error.Code ?? "with an error"}.";
        _queue.Gate.Log.Failed(message);
        throw new MetadataUnavailableException(
            ownFault ? UnavailableReason.ServerError : UnavailableReason.Refused, message, service: ApiService.Wikimedia);
    }

    private T Read<T>(string body)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(body, Json) ?? throw new JsonException("Empty response.");
        }
        catch (JsonException)
        {
            _queue.Gate.Log.Failed("Wikidata sent an unreadable response.");
            throw new MetadataUnavailableException(UnavailableReason.ServerError, "Wikidata sent an unreadable response.", service: ApiService.Wikimedia);
        }
    }

    // Null for a page that does not exist.
    private async Task<string?> SendAsync(Uri address, CancellationToken ct)
    {
        if (!isOn()) throw Off();

        HttpResponseMessage reply;
        try
        {
            reply = await _queue.SendAsync(http, () => Request(address), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            _queue.Gate.Log.Unreachable(e);
            throw new MetadataUnavailableException(UnavailableReason.Offline, "Wikidata is unreachable.", service: ApiService.Wikimedia);
        }

        using (reply)
        {
            _queue.Gate.Log.Reached();
            if (reply.StatusCode == HttpStatusCode.NotFound) return null;

            if (!reply.IsSuccessStatusCode)
            {
                var message = $"Wikidata answered {(int)reply.StatusCode}.";
                _queue.Gate.Log.Failed(message);
                throw new MetadataUnavailableException(ServiceGate.ReasonFor(reply.StatusCode), message, service: ApiService.Wikimedia);
            }

            return await reply.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
    }

    private static HttpRequestMessage Request(Uri address)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.UserAgent.ParseAdd(AppAgent.Name);
        return request;
    }

    private static MetadataUnavailableException Off() => new(UnavailableReason.NoKey, "Wikidata is not switched on.");
}

using System.Globalization;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Remote;

/// <summary>
/// The palette's search for a viewer. The server asks TMDB with the owner's key, so none reaches this PC. A TMDB
/// answer that can't be had is the same <see cref="OnlineState"/> it is locally, with the reason the server gave, and
/// the library part still shows.
/// </summary>
public sealed class RemoteSearchService(ApiClient client) : ISearchService
{
    private const int MaxKeptSeasons = 300;

    // Only the commands that work for a viewer: a rescan is the owner's, and hidden items never leave their PC.
    private static readonly IReadOnlyList<PaletteCommand> AllCommands = [new("settings", "Open settings")];

    private readonly Dictionary<(int TmdbId, int Season, bool OmdbScores), SeasonDetails> _seasons = [];
    private readonly List<string> _recent = [];

    internal static string LocalRoute(string query, int limit) =>
        string.Create(CultureInfo.InvariantCulture, $"search/local?q={Uri.EscapeDataString(query)}&limit={limit}");

    /// <summary>A server older than a part of the filter ignores it and lists the titles that match the others.</summary>
    internal static string DiscoverRoute(DiscoverQuery asked)
    {
        var filter = asked.Filter;
        var query = new List<string>();
        void Add(string name, string? value)
        {
            if (value is not null) query.Add($"{name}={Uri.EscapeDataString(value)}");
        }

        Add("text", filter.Text);
        Add("genre", filter.Genre);
        Add("actor", filter.Actor);
        Add("director", filter.Director);
        if (filter.Decade is { } decade) Add("decade", decade.ToString(CultureInfo.InvariantCulture));
        if (filter.YearFrom is { } from) Add("yearFrom", from.ToString(CultureInfo.InvariantCulture));
        if (filter.YearTo is { } to) Add("yearTo", to.ToString(CultureInfo.InvariantCulture));
        Add("kind", filter.Kind?.ToString());
        Add("minRating", filter.MinRating?.ToString(CultureInfo.InvariantCulture));
        Add("runtime", filter.Runtime?.ToString());
        Add("language", filter.Language);
        foreach (var tag in filter.Tags) Add("tag", $"{tag.Field}:{tag.Value}");
        if (asked.Order != DiscoverOrder.Popular) Add("order", asked.Order.ToString());
        if (asked.PersonId is { } person and > 0)
        {
            Add("personId", person.ToString(CultureInfo.InvariantCulture));
            Add("acting", asked.Acting ? "true" : "false");
            Add("directing", asked.Directing ? "true" : "false");
        }

        return $"search/discover?{string.Join('&', query)}";
    }

    public async Task<SearchResults> SearchAsync(string query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var text = query.Trim();

        if (text.Length == 0) return new SearchResults([], [], OnlineState.TooShort);
        if (text.Length < SearchService.MinOnlineQueryLength) return new SearchResults(await LocalAsync(text, ct), [], OnlineState.TooShort);

        // The one request answers for both groups. The library's own route is for when it fails.
        try
        {
            return await client.GetAsync<SearchResults>($"search?q={Uri.EscapeDataString(text)}", ct);
        }
        catch (Exception e) when (e is ServerUnreachableException or ApiException)
        {
            return new SearchResults(await LocalAsync(text, ct), [], OnlineState.Offline, Problem: Unreachable);
        }
    }

    public async Task<OnlineAnswer<IReadOnlyList<SearchCandidate>>> DiscoverAsync(DiscoverQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);

        var answer = await TryAsync(() => client.GetAsync<List<SearchCandidate>>(DiscoverRoute(query), ct));
        return new(answer.Value, answer.Problem);
    }

    public async Task<OnlineAnswer<TitleDetails>> GetOnlineDetailsAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        var group = kind == TitleKind.Movie ? "movie" : "tv";
        return await TryAsync(() => client.GetAsync<TitleDetails>(string.Create(CultureInfo.InvariantCulture, $"online/{group}/{tmdbId}"), ct));
    }

    /// <summary>A server older than the full cast ignores <c>cast</c> and answers with the first-billed names only.</summary>
    public async Task<OnlineAnswer<TitleDetails>> GetDetailsWithCastAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        var group = kind == TitleKind.Movie ? "movie" : "tv";
        return await TryAsync(() => client.GetAsync<TitleDetails>(string.Create(CultureInfo.InvariantCulture, $"online/{group}/{tmdbId}?cast=true"), ct));
    }

    public Task<OnlineAnswer<PersonCredits>> GetPersonCreditsAsync(int personId, CancellationToken ct) =>
        TryAsync(() => client.GetAsync<PersonCredits>(string.Create(CultureInfo.InvariantCulture, $"search/people/{personId}"), ct));

    public Task<OnlineAnswer<PersonDetails>> GetPersonAsync(int personId, CancellationToken ct) =>
        TryAsync(() => client.GetAsync<PersonDetails>(string.Create(CultureInfo.InvariantCulture, $"search/people/{personId}/details"), ct));

    public Task<OnlineAnswer<SeasonDetails>> GetOnlineSeasonAsync(int tmdbId, int season, CancellationToken ct) =>
        GetOnlineSeasonAsync(tmdbId, season, omdbScores: false, ct);

    public async Task<OnlineAnswer<SeasonDetails>> GetOnlineSeasonAsync(int tmdbId, int season, bool omdbScores, CancellationToken ct)
    {
        var key = (tmdbId, season, omdbScores);
        lock (_seasons)
        {
            if (_seasons.TryGetValue(key, out var kept)) return new(kept);
        }

        var route = string.Create(CultureInfo.InvariantCulture, $"online/tv/{tmdbId}/seasons/{season}{(omdbScores ? "?omdb=true" : "")}");
        var answer = await TryAsync(() => client.GetAsync<SeasonDetails>(route, ct));
        // One that came without some of its ratings is asked for again: the server may have them by then.
        if (answer.Value is not { RatingsIssue: null } details) return answer;

        lock (_seasons)
        {
            if (_seasons.Count >= MaxKeptSeasons) _seasons.Clear();
            _seasons[key] = details;
        }

        return answer;
    }

    // A viewer never refreshes: the server's refreshes use the owner's request limits.
    public bool CanRefresh => false;

    public Task<RefreshOutcome> RefreshTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct) => NotAllowed;

    public Task<RefreshOutcome> RefreshIfDueAsync(int tmdbId, TitleKind kind, CancellationToken ct) => NotAllowed;

    public Task<RefreshOutcome> ConfirmTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct) => NotAllowed;

    private static Task<RefreshOutcome> NotAllowed => Task.FromResult(new RefreshOutcome(RefreshState.NotAllowed));

    // A viewer's PC has no library database, so its history lasts for the run.
    public IReadOnlyList<string> RecentSearches()
    {
        lock (_recent) return _recent.ToList();
    }

    public void RememberSearch(string query)
    {
        var text = query.Trim();
        if (text.Length == 0) return;

        lock (_recent)
        {
            _recent.RemoveAll(q => string.Equals(q, text, StringComparison.OrdinalIgnoreCase));
            _recent.Insert(0, text);
            if (_recent.Count > RecentSearchStore.Max) _recent.RemoveRange(RecentSearchStore.Max, _recent.Count - RecentSearchStore.Max);
        }
    }

    public IReadOnlyList<PaletteCommand> Commands(string filter) => PaletteCommands.Filter(AllCommands, filter);

    private async Task<IReadOnlyList<TitleCard>> LocalAsync(string text, CancellationToken ct) =>
        await client.GetAsync<List<TitleCard>>(LocalRoute(text, SearchService.MaxLibraryResults), ct);

    // A server that can't be reached reads as offline, as it does in the palette.
    private static MetadataProblem Unreachable => new(UnavailableReason.Offline);

    // The server says why its source gave no answer. A refusal without a reason (the title is not there, the server is
    // busy) comes back with none.
    private static async Task<OnlineAnswer<T>> TryAsync<T>(Func<Task<T>> ask)
        where T : class
    {
        try
        {
            return new(await ask());
        }
        catch (ApiException e)
        {
            return new(null, e.Problem);
        }
        catch (ServerUnreachableException)
        {
            return new(null, Unreachable);
        }
    }
}

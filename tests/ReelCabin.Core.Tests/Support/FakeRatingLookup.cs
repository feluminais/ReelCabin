using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Tests.Support;

/// <summary>In-memory <see cref="IRatingLookup"/> that answers from what the test registered and records every call.</summary>
public sealed class FakeRatingLookup : IRatingLookup
{
    private readonly Dictionary<string, ImdbRating> _titles = [];
    private readonly Dictionary<(string Show, int Season), Dictionary<int, ImdbRating>> _seasons = [];
    private readonly Dictionary<(string Show, int Season), IReadOnlyList<ImdbListedEpisode>> _lists = [];

    public List<string> TitleCalls { get; } = [];
    public List<(string Show, int Season)> SeasonCalls { get; } = [];
    public List<(int Season, bool Background)> ListCalls { get; } = [];

    /// <summary>When set, every call throws <see cref="MetadataUnavailableException"/> with this reason.</summary>
    public UnavailableReason? Unavailable { get; set; }

    /// <summary>For a call that throws: when the source says it can answer again.</summary>
    public DateTimeOffset? RetryAt { get; set; }

    /// <summary>Every season asked for, answered or not, with whether the call was made as background work.</summary>
    public List<(int Season, bool Background)> SeasonAttempts { get; } = [];

    public FakeRatingLookup OnTitle(string imdbId, double rating, int votes = 1000)
    {
        _titles[imdbId] = new ImdbRating(rating, votes);
        return this;
    }

    public FakeRatingLookup OnSeason(string showImdbId, int season, params (int Episode, double Rating)[] episodes)
    {
        _seasons[(showImdbId, season)] = episodes.ToDictionary(e => e.Episode, e => new ImdbRating(e.Rating, 0));
        return this;
    }

    /// <summary>IMDb's episodes of a season as OMDb lists them. A season with none registered has no list (no OMDb key).</summary>
    public FakeRatingLookup OnEpisodeList(string showImdbId, int season, params ImdbListedEpisode[] episodes)
    {
        _lists[(showImdbId, season)] = episodes;
        return this;
    }

    /// <summary>What the file loaded on this PC has for a title. Null while there is no file.</summary>
    public ImdbRating? Local { get; set; }

    public ImdbRating? LocalTitle(string imdbId) => Local;

    public Task<IReadOnlyList<ImdbListedEpisode>?> GetEpisodeListAsync(string showImdbId, int season, CancellationToken ct)
    {
        ThrowIfUnavailable();
        ListCalls.Add((season, ApiBudget.IsBackground));
        return Task.FromResult(_lists.GetValueOrDefault((showImdbId, season)));
    }

    /// <summary>Titles whose request ends in a server error.</summary>
    public HashSet<string> FailingTitles { get; } = [];

    /// <summary>Every title asked for, answered or not.</summary>
    public List<string> TitleAttempts { get; } = [];

    public Task<ImdbRating?> GetTitleAsync(string imdbId, CancellationToken ct)
    {
        TitleAttempts.Add(imdbId);
        ThrowIfUnavailable();
        if (FailingTitles.Contains(imdbId)) throw new MetadataUnavailableException(UnavailableReason.ServerError, "OMDb answered 500.");

        TitleCalls.Add(imdbId);
        return Task.FromResult(_titles.GetValueOrDefault(imdbId));
    }

    public Task<IReadOnlyDictionary<int, ImdbRating>> GetSeasonAsync(string showImdbId, int season, CancellationToken ct)
    {
        SeasonAttempts.Add((season, ApiBudget.IsBackground));
        ThrowIfUnavailable();
        SeasonCalls.Add((showImdbId, season));
        IReadOnlyDictionary<int, ImdbRating> found = _seasons.TryGetValue((showImdbId, season), out var hit)
            ? hit
            : new Dictionary<int, ImdbRating>();
        return Task.FromResult(found);
    }

    private void ThrowIfUnavailable()
    {
        if (Unavailable is { } reason) throw new MetadataUnavailableException(reason, retryAt: RetryAt);
    }
}

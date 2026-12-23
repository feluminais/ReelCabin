using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Tests.Support;

/// <summary>
/// In-memory <see cref="ITitleSource"/> standing in for TMDB, OMDb or Wikidata: it knows titles by the id the real one does, and
/// answers the titles and seasons registered under that id. Asked while it is off, it fails as the real one does
/// without a key. Every call is recorded.
/// </summary>
public sealed class FakeTitleSource(TitleSource id) : ITitleSource
{
    private readonly Dictionary<int, TitleDetails> _titles = [];
    private readonly Dictionary<(int Show, int Season), SeasonDetails> _seasons = [];
    private readonly Dictionary<string, int> _finds = new(StringComparer.Ordinal);

    public TitleSource Id => id;

    public bool IsOn { get; set; } = true;

    /// <summary>When set, every call throws it.</summary>
    public MetadataUnavailableException? Fails { get; set; }

    public List<TitleIds> Resolves { get; } = [];
    public List<TitleIds> TitleAsks { get; } = [];
    public List<(TitleIds Ids, int Season)> SeasonAsks { get; } = [];

    /// <summary>A title, keyed by the id this source knows it by (<see cref="TitleDetails.TmdbId"/>).</summary>
    public FakeTitleSource OnTitle(TitleDetails title)
    {
        _titles[title.TmdbId] = title;
        return this;
    }

    /// <summary>The source no longer has the title.</summary>
    public void Forget(int ownId) => _titles.Remove(ownId);

    public FakeTitleSource OnSeason(int ownId, SeasonDetails season)
    {
        _seasons[(ownId, season.Season)] = season;
        return this;
    }

    /// <summary>The TMDB id this source finds for an IMDb id.</summary>
    public FakeTitleSource OnFind(string imdbId, int tmdbId)
    {
        _finds[imdbId] = tmdbId;
        return this;
    }

    public bool Knows(TitleIds ids) => OwnId(ids) is not null;

    public Task<TitleIds> ResolveAsync(TitleIds ids, CancellationToken ct)
    {
        Resolves.Add(ids);
        ThrowIfItCannotAnswer();

        return Task.FromResult(ids.TmdbId is null && ids.ImdbId is not null && _finds.TryGetValue(ids.ImdbId, out var found)
            ? ids with { TmdbId = found }
            : ids);
    }

    public Task<TitleDetails> GetTitleAsync(TitleIds ids, CancellationToken ct)
    {
        TitleAsks.Add(ids);
        ThrowIfItCannotAnswer();

        return Task.FromResult(OwnId(ids) is { } own && _titles.TryGetValue(own, out var title) ? title : throw NoSuch("title"));
    }

    public Task<SeasonDetails> GetSeasonAsync(TitleIds ids, int season, CancellationToken ct)
    {
        SeasonAsks.Add((ids, season));
        ThrowIfItCannotAnswer();

        return Task.FromResult(OwnId(ids) is { } own && _seasons.TryGetValue((own, season), out var found) ? found : throw NoSuch("season"));
    }

    private void ThrowIfItCannotAnswer()
    {
        if (!IsOn)
        {
            throw new MetadataUnavailableException(UnavailableReason.NoKey, $"No {id} key is set.",
                service: id == TitleSource.Omdb ? ApiService.Omdb : ApiService.Tmdb);
        }

        if (Fails is not null) throw Fails;
    }

    private int? OwnId(TitleIds ids) => id == TitleSource.Tmdb ? ids.TmdbId : ImdbKeys.FromImdb(ids.ImdbId);

    private MetadataUnavailableException NoSuch(string what) =>
        new(UnavailableReason.NotFound, $"{id} has no such {what}.");
}

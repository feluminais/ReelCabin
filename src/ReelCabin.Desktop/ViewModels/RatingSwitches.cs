using ReelCabin.Core.Addons;
using ReelCabin.Core.Settings;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>
/// Which ratings the pages show, following settings.json. It is kept in memory, because pages ask while they build and
/// scroll their cards.
/// </summary>
public sealed class RatingSwitches
{
    private readonly SettingsStore? _settings;
    private volatile AppSettings _current;
    private int _dataRevision;

    /// <param name="mine">The ratings given on this PC. Null where none can be: for a viewer.</param>
    public RatingSwitches(SettingsStore settings, PersonalRatings? mine = null)
    {
        Mine = mine;
        if (mine is not null) mine.Changed += () => Changed?.Invoke();
        _settings = settings;
        _current = settings.Load();
        settings.Changed += saved =>
        {
            var previous = _current;
            _current = saved;
            if (saved.VisibleRatings != previous.VisibleRatings || saved.LeadRating != previous.LeadRating
                || saved.PageLeadRating != previous.PageLeadRating || saved.RateEpisodes != previous.RateEpisodes)
                Changed?.Invoke();
        };
    }

    public RatingVisibility Current => _current.VisibleRatings;

    /// <summary>The ratings given on this PC. Null while none can be: the addon that keeps them is off, or a viewer's app.</summary>
    public PersonalRatings? Mine => field is { IsOn: true } ? field : null;

    /// <summary>The same, for episodes.</summary>
    public PersonalRatings? MineForEpisodes => _current.RateEpisodes ? Mine : null;

    /// <summary>Whether tiles show how many episodes a series has.</summary>
    public bool SeriesEpisodeCounts => _current.ShowSeriesEpisodeCounts;

    /// <summary>The rating shown first on cards.</summary>
    public RatingSource Lead => _current.LeadRating;

    /// <summary>The rating shown first on title pages, in search and in the episode graph.</summary>
    public RatingSource PageLead => _current.PageLeadRating;

    /// <summary>Whose ratings the episode graph colours its cells with.</summary>
    public GridRatings Grid => _current.GridRatings;

    /// <summary>Which sources of the episode graph this PC can show. A viewer shows what the owner's keys bring.</summary>
    public GridSources Sources => _current.Mode == AppMode.Server
        ? GridSources.All
        : new GridSources(_current.HasTmdbKey, _current.HasOmdbKey, _current.ImdbData);

    /// <summary>Goes up whenever stored ratings changed under the pages: the IMDb pack was loaded, or OMDb filled scores in.</summary>
    public int DataRevision => Volatile.Read(ref _dataRevision);

    /// <summary>Other ratings are to be shown now. Raised on the thread that saved the settings or the rating.</summary>
    public event Action? Changed;

    /// <summary>Stored ratings changed. Call from any thread.</summary>
    public void NoteDataChanged() => Interlocked.Increment(ref _dataRevision);

    /// <summary>Keeps the episode graph's source for the next page. False when settings.json could not be written.</summary>
    public bool SaveGrid(GridRatings grid)
    {
        if (_settings is null) return false;

        try
        {
            _settings.Update(s => s with { GridRatings = grid });
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SettingsUnreadableException)
        {
            return false;
        }
    }
}

/// <summary>The sources the episode graph can show on this PC: a TMDB key, an OMDb key, the IMDb pack.</summary>
public sealed record GridSources(bool Tmdb, bool Omdb, bool Pack)
{
    public static GridSources All { get; } = new(true, true, true);

    public bool Has(GridRatings grid) => grid switch
    {
        GridRatings.Tmdb => Tmdb,
        GridRatings.Imdb => Omdb,
        GridRatings.ImdbPack => Pack,
        _ => true,
    };
}

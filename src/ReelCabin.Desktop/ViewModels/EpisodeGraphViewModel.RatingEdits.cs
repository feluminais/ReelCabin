using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;

namespace ReelCabin.Desktop.ViewModels;

/// <summary>An episode the page shows no rating for although its provider should have one.</summary>
public sealed record MissingRating(int Season, int Episode)
{
    public string EpisodeCode => string.Create(CultureInfo.InvariantCulture, $"S{Season:00}E{Episode:00}");
}

// Ratings entered by hand, the episodes left without a rating, and what Activity is told about both.
public sealed partial class EpisodeGraphViewModel
{
    /// <summary>Up to this many missing ratings are listed at once. More start as a count the viewer can open.</summary>
    public const int MissingRatingsShownAtOnce = 3;

    /// <summary>The start of the key of an Activity entry about a show's missing episode ratings.</summary>
    public const string MissingKeyPrefix = "episode-ratings-missing:";

    private IReadOnlyDictionary<EpisodeRatingKey, double> _manualRatings = new Dictionary<EpisodeRatingKey, double>();
    private int _editRevision; // goes up when a save starts and again when it lands. A read that saw neither is current
    private bool _reportedMissing;

    internal EpisodeRatingStore? RatingEdits { get; init; }
    internal Func<NamePrompt, Task<string?>>? AskRating { get; init; }
    internal Action? OpenRatingGuide { get; init; }
    internal int? LibraryTitleId { get; init; }
    internal string? ShowImdbId { get; init; }
    internal RatingSource LeadRating
    {
        get;
        init
        {
            field = value;
            UpdateAutoLabel();
        }
    }

    private string ShowName => _showName ?? "this show";

    public bool HasManualFix => OpenRatingGuide is not null;

    /// <summary>The episodes with no rating to show although their provider should have one, in episode order.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMissingRatings), nameof(HasManyMissingRatings), nameof(ShowMissingRatingLinks), nameof(MissingRatingsSummary))]
    public partial IReadOnlyList<MissingRating> MissingRatings { get; private set; } = [];

    // Virtualize blocks of links while allowing each block to wrap to the graph's width.
    public IReadOnlyList<MissingRating[]> MissingBlocks { get; private set; } = [];

    partial void OnMissingRatingsChanged(IReadOnlyList<MissingRating> value)
    {
        MissingBlocks = value.Chunk(80).ToArray();
        OnPropertyChanged(nameof(MissingBlocks));
    }

    public bool HasMissingRatings => MissingRatings.Count > 0;

    public bool HasManyMissingRatings => MissingRatings.Count > MissingRatingsShownAtOnce;

    public bool ShowMissingRatingLinks => HasMissingRatings && (!HasManyMissingRatings || MissingRatingsExpanded);

    /// <summary>"2 IMDb ratings unavailable". Null when none is missing.</summary>
    public string? MissingRatingsSummary => MissingRatings.Count switch
    {
        0 => null,
        1 => $"1 {ProviderLinks.Name(MissingSource)} rating unavailable",
        var count => string.Create(CultureInfo.InvariantCulture, $"{count} {ProviderLinks.Name(MissingSource)} ratings unavailable"),
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMissingRatingLinks))]
    public partial bool MissingRatingsExpanded { get; set; }

    [RelayCommand]
    private void ManualFix() => OpenRatingGuide?.Invoke();

    [RelayCommand]
    private void LocateRating(MissingRating rating) => Choose(rating.Season, rating.Episode);

    // The sources whose ratings this graph shows, IMDb first. A show read from OMDb has no TMDB rating to show.
    private RatingSource[] ShownSources() =>
        new[] { RatingSource.Imdb, RatingSource.Tmdb }
            .Where(s => _shown.Allows(s) && (s == RatingSource.Imdb || _tmdbRated))
            .ToArray();

    // The source a missing rating is reported for: the one whose rating leads on this graph.
    private RatingSource MissingSource => AutoLead;

    // The source whose rating the Auto view shows first.
    private RatingSource AutoLead =>
        !_tmdbRated || (_visible.Imdb && (!_visible.Tmdb || LeadRating == RatingSource.Imdb))
            ? RatingSource.Imdb
            : RatingSource.Tmdb;

    // Reads the ratings entered by hand again. They can change on the Settings page while this one is away. A loaded
    // season that lost an edit is asked for again, since its provider score may be newer than the one loaded here.
    private async Task ReadRatingEditsAsync(CancellationToken ct)
    {
        if (RatingEdits is not { } store || _tmdbId == 0) return;

        var revision = _editRevision;
        IReadOnlyDictionary<EpisodeRatingKey, double> ratings;
        try
        {
            ratings = await Task.Run(() => store.ForShow(_tmdbId), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _hub?.Log(ActivityLevel.Error, $"Couldn't read the edited ratings of {ShowName}.", e.Message);
            return;
        }

        ct.ThrowIfCancellationRequested();
        if (revision != _editRevision) return; // a save since then knows better

        var same = ratings.Count == _manualRatings.Count
            && ratings.All(pair => _manualRatings.TryGetValue(pair.Key, out var current) && current == pair.Value);
        if (same) return;

        _pending.UnionWith(_manualRatings.Keys
            .Where(key => !ratings.ContainsKey(key) && _loaded.ContainsKey(key.Season))
            .Select(key => key.Season));
        _manualRatings = ratings;
        Rebuild();
    }

    /// <summary>What an episode's right-click menu offers for its rating. Empty where ratings can't be edited.</summary>
    public IReadOnlyList<MenuEntry> RatingMenu(int season, int episode)
    {
        if (RatingEdits is null || AskRating is null || _tmdbId == 0) return [];

        var sources = ShownSources();
        if (sources.Length == 0) return [];

        var entries = new List<MenuEntry>
        {
            sources.Length == 1
                ? new("Edit rating", () => EditRatingAsync(season, episode, sources[0]))
                : new("Edit rating")
                {
                    Submenu = () => sources.Select(s => new MenuEntry(ProviderLinks.Name(s), () => EditRatingAsync(season, episode, s))).ToList(),
                },
        };
        var edited = sources.Select(s => new EpisodeRatingKey(season, episode, s)).Where(_manualRatings.ContainsKey).ToArray();
        if (edited.Length == 1)
            entries.Add(new("Reset rating", () => SaveRatingAsync(edited[0], null)));
        else if (edited.Length > 1)
            entries.Add(new("Reset rating")
            {
                Submenu = () => edited.Select(key => new MenuEntry(ProviderLinks.Name(key.Source), () => SaveRatingAsync(key, null))).ToList(),
            });
        return entries;
    }

    private async Task EditRatingAsync(int season, int episode, RatingSource source)
    {
        var current = Seasons.FirstOrDefault(s => s.Number == season)?.Episodes.FirstOrDefault(e => e.Number == episode);
        if (current is null || AskRating is not { } ask) return;

        var score = current.Ratings?.Where(r => r.Source == source).Select(r => (double?)r.Value).FirstOrDefault();
        var code = new MissingRating(season, episode).EpisodeCode;
        var answer = await ask(new NamePrompt($"Edit {ProviderLinks.Name(source)} rating", score?.ToString("0.0", CultureInfo.CurrentCulture) ?? "", "Save")
        {
            Hint = $"{code} · {current.Name}",
            Placeholder = "1 to 10",
            MaxLength = 4,
            Check = text => ParseRating(text) is null ? "Enter a number from 1 to 10." : null,
        });
        if (answer is not null && ParseRating(answer) is { } value)
            await SaveRatingAsync(new EpisodeRatingKey(season, episode, source), value);
    }

    // A comma or a point marks the decimals, whatever the viewer's culture: a rating from 1 to 10 has no thousands.
    // Kept to one decimal, as ratings are shown.
    internal static double? ParseRating(string text) =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
                CultureInfo.InvariantCulture, out var value)
        && double.IsFinite(value) && value is >= 1 and <= 10
            ? Math.Round(value, 1, MidpointRounding.AwayFromZero)
            : null;

    // Null takes the edit away, and the provider's rating shows again.
    private async Task SaveRatingAsync(EpisodeRatingKey key, double? rating)
    {
        if (RatingEdits is not { } store) return;

        _editRevision++;
        try
        {
            await Task.Run(() => store.Set(_tmdbId, key, rating));
        }
        catch (Exception e)
        {
            _hub?.Log(ActivityLevel.Error, $"Couldn't save the rating of {ShowName} {new MissingRating(key.Season, key.Episode).EpisodeCode}.", e.Message);
            return;
        }
        finally
        {
            _editRevision++;
        }

        var updated = _manualRatings.ToDictionary();
        if (rating is { } value) updated[key] = value;
        else updated.Remove(key);
        _manualRatings = updated;
        Rebuild();
    }

    private IReadOnlyList<RatingPick> RatingsOf(int season, int episode, EpisodeDetails? details)
    {
        var tmdbEdited = _manualRatings.TryGetValue(new EpisodeRatingKey(season, episode, RatingSource.Tmdb), out var tmdb);
        var imdbEdited = _manualRatings.TryGetValue(new EpisodeRatingKey(season, episode, RatingSource.Imdb), out var imdb);
        if (!tmdbEdited && !imdbEdited)
            return details is null ? [] : _shown.Shown(RatingProjection.Of(details.Rating, details.RatingFrom, details.TmdbValue, details.ImdbRating));

        return _shown.Shown(RatingProjection.Both(tmdbEdited ? tmdb : details?.TmdbValue, imdbEdited ? imdb : details?.ImdbRating, LeadRating)
            .Select(r => r with { IsEdited = r.Source == RatingSource.Imdb ? imdbEdited : tmdbEdited }));
    }

    // An episode counts when it shows no rating, its season came complete, and it has aired. One with no air date
    // counts when another source rates it. One whose air date is ahead never does, whatever early votes it has.
    private void UpdateMissingRatings()
    {
        var source = MissingSource;
        var missing = new List<MissingRating>();
        string? showImdbId = null;
        if (_tmdbId != 0 && _visible.Allows(source))
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            foreach (var season in Seasons)
            {
                if (!_loaded.TryGetValue(season.Number, out var details) || details.RatingsIssue is not null) continue;

                showImdbId ??= details.ShowImdbId;
                var expected = details.Episodes
                    .Where(e => e.AirDate is { } aired ? aired < today : e.TmdbValue is > 0 || e.ImdbRating is > 0)
                    .Select(e => e.Number).ToHashSet();
                missing.AddRange(season.Episodes.Where(e => e.Ratings is not { Count: > 0 } && expected.Contains(e.Number))
                    .Select(e => new MissingRating(season.Number, e.Number)));
            }
        }

        if (!MissingRatings.SequenceEqual(missing)) MissingRatings = missing;
        if (!HasManyMissingRatings) MissingRatingsExpanded = false;
        ReportMissing(source, missing, showImdbId ?? ShowImdbId);
    }

    private ActivityLink ShowLink() =>
        (LibraryTitleId is { } id ? new ActivityTarget.LibraryTitle(id) : (ActivityTarget)new ActivityTarget.OnlineShow(_tmdbId))
        .Link("Go to show");

    // One Activity entry per library show and provider, holding the count. It changes with the count and leaves at
    // zero. A show that is only looked at online gets none: its page lists the episodes, and nothing would end the entry.
    // Nothing is reported while a load runs: the count would climb season by season, and start from zero on every
    // visit. A graph that never had every season leaves an entry it did not write alone, since a fuller look wrote it.
    private void ReportMissing(RatingSource source, List<MissingRating> missing, string? showImdbId)
    {
        if (_hub is not { } hub || !IsLibrary || _tmdbId == 0 || _run is not null) return;

        var key = string.Create(CultureInfo.InvariantCulture, $"{MissingKeyPrefix}{_tmdbId}:{source}");
        if (!IsComplete && !_reportedMissing && hub.Find(key) is not null) return;

        if (missing.Count == 0)
        {
            if (IsComplete || _reportedMissing) hub.Resolve(key);
            return;
        }

        _reportedMissing = true;
        var provider = ProviderLinks.Name(source);
        var links = new List<ActivityLink> { ShowLink() };
        if (ProviderLinks.EpisodeList(source, _tmdbId, showImdbId, missing[0].Season) is { } url)
            links.Add(new ActivityTarget.Web(url).Link($"{provider} episode list"));
        if (HasManualFix) links.Add(new ActivityTarget.Guide(GuidePage.EpisodeRatings).Link("Manual fix"));

        var message = missing.Count == 1
            ? $"{ShowName} is missing the {provider} rating of {missing[0].EpisodeCode}."
            : string.Create(CultureInfo.InvariantCulture, $"{ShowName} is missing {missing.Count} {provider} episode ratings.");
        hub.Log(ActivityLevel.Warning, message, WhyMissing(source), key, links);
    }

    // Where the IMDb rating was looked for: the IMDb pack, OMDb or both. A missing TMDB rating has no hint, as TMDB is
    // its only source and the message names it.
    private string? WhyMissing(RatingSource source)
    {
        var sources = Sources;
        if (source == RatingSource.Tmdb) return null;

        return (sources.Pack, sources.Omdb) switch
        {
            (true, true) => "The IMDb pack and OMDb have no rating.",
            (true, false) => "The IMDb pack has no rating.",
            _ => "OMDb sent no rating.",
        };
    }

    // One Activity entry per show for the seasons the last load left out. It leaves when they all arrived.
    private void ReportLoad()
    {
        if (_hub is not { } hub || _tmdbId == 0) return;

        var key = string.Create(CultureInfo.InvariantCulture, $"episode-ratings-load:{_tmdbId}");
        if (IsComplete)
        {
            hub.Resolve(key);
            return;
        }

        var failed = _numbers.Where(_failed.Contains).ToList();
        var noImdb = SeasonsWith(SeasonRatingsIssue.ImdbUnavailable);
        var stored = SeasonsWith(SeasonRatingsIssue.RefreshFailed);
        var parts = new List<string>(4);
        if (failed.Count > 0) parts.Add($"{SeasonList(failed)} didn't load.");
        if (noImdb.Count > 0) parts.Add($"{SeasonList(noImdb)} came without IMDb ratings.");
        if (stored.Count > 0) parts.Add($"{SeasonList(stored)} couldn't be refreshed.");
        if (_lastError is not null) parts.Add(_lastError);
        hub.Log(ActivityLevel.Warning, $"Couldn't load every episode rating for {ShowName}.", string.Join(' ', parts), key, [ShowLink()]);
    }

    private List<int> SeasonsWith(SeasonRatingsIssue issue) =>
        _numbers.Where(n => _pending.Contains(n) && !_failed.Contains(n) && RatingsIssueOf(_loaded.GetValueOrDefault(n)) == issue).ToList();

    // "Season 3", "Seasons 1, 2 and 5", "12 seasons".
    private static string SeasonList(List<int> seasons) => seasons.Count switch
    {
        1 => string.Create(CultureInfo.InvariantCulture, $"Season {seasons[0]}"),
        <= 5 => string.Create(CultureInfo.InvariantCulture, $"Seasons {string.Join(", ", seasons.Take(seasons.Count - 1))} and {seasons[^1]}"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{seasons.Count} seasons"),
    };
}

using System.Text.Json.Serialization;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Library;

/// <summary>A title saved to get or watch later.</summary>
/// <param name="LibraryTitleId">The library title when its files are on this PC ("Downloaded"). Null otherwise.</param>
/// <param name="Facts">Genres and people. Null if they were never fetched.</param>
public sealed record WatchlistEntry(
    int TmdbId,
    TitleKind Kind,
    string Name,
    int? Year,
    int? EndYear,
    string? PosterPath,
    double? Rating,
    DateTime Added,
    int? LibraryTitleId,
    TitleFacts? Facts,
    RatingSource? RatingFrom = null,
    double? TmdbRating = null,
    double? ImdbRating = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int TmdbVotes = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int ImdbVotes = 0);

/// <summary>A title taken off the watchlist, with all it takes to put it back as it was.</summary>
public sealed record RemovedSave(TitleDetails Details, RemovedPlaces Places);

/// <summary>
/// The owner's watchlist, shown as Saved. A saved title leaves the list by the rule in <see cref="SavedRemovalSettings"/>.
/// Everything read here comes from the database, so the list works offline. An edit raises the library's
/// <see cref="ILibrary.Changed"/>.
/// </summary>
public interface IWatchlist
{
    /// <summary>Newest first.</summary>
    IReadOnlyList<WatchlistEntry> Entries();

    /// <summary>On the list and not taken off it by the removal rule.</summary>
    bool Contains(int tmdbId, TitleKind kind);

    /// <summary>
    /// Saves the title and keeps its details, poster and seasons for offline use. The task ends when all of that is
    /// stored. The title is on the list as soon as its details are. One the removal rule took off counts from now.
    /// </summary>
    /// <exception cref="MetadataUnavailableException">The details could not be fetched. Nothing is saved.</exception>
    Task AddAsync(int tmdbId, TitleKind kind, CancellationToken ct);

    /// <returns>What <see cref="Restore"/> puts back. Null when there is nothing to.</returns>
    RemovedSave? Remove(int tmdbId, TitleKind kind);

    /// <summary>Undoes a removal, offline too.</summary>
    void Restore(RemovedSave removed);

    /// <summary>The stored details of a saved title. Null when it is not on the list.</summary>
    TitleDetails? Saved(int tmdbId, TitleKind kind);

    /// <summary>A stored season of a saved show. Null when it is not on the list or the season was never fetched.</summary>
    SeasonDetails? SavedSeason(int showTmdbId, int season);
}

/// <param name="keepImage">Downloads a poster so it shows offline.</param>
/// <param name="removal">When a title leaves by itself. Null keeps every title until it is removed.</param>
public sealed class Watchlist(
    WatchlistStore store,
    MetadataCache cache,
    LocalLibrary library,
    Func<string, CancellationToken, Task>? keepImage = null,
    Func<SavedRemovalSettings>? removal = null) : IWatchlist
{
    public IReadOnlyList<WatchlistEntry> Entries()
    {
        var saved = store.All();
        if (saved.Count == 0) return [];

        var held = library.HeldTitles();
        var rules = Rules();
        var entries = new List<WatchlistEntry>(saved.Count);
        foreach (var item in saved)
        {
            var onDisk = held.GetValueOrDefault((item.TmdbId, item.Kind));
            if (HasLeft(rules.For(item.Kind), item, onDisk)) continue;
            if (cache.Stored(item.TmdbId, item.Kind) is not { } d) continue;

            entries.Add(new WatchlistEntry(item.TmdbId, item.Kind, d.Name, d.Year, d.EndYear, d.PosterPath, d.Rating,
                item.Added, onDisk?.TitleId, d.Facts, d.RatingFrom, d.TmdbValue, d.ImdbRating, d.TmdbVotes, d.ImdbVotes));
        }

        return entries;
    }

    public bool Contains(int tmdbId, TitleKind kind) => store.Find(tmdbId, kind) is { } item && !HasLeft(item);

    public async Task AddAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        var details = await cache.GetFactsAsync(tmdbId, kind, ct).ConfigureAwait(false);
        if (store.Find(tmdbId, kind) is { } item && HasLeft(item)) store.Renew(tmdbId, kind);
        else store.Add(details);
        library.NotifyChanged();

        if (details.PosterPath is { } poster && keepImage is not null) await keepImage(poster, ct).ConfigureAwait(false);

        foreach (var season in details.SeasonNumbers)
        {
            try
            {
                await cache.GetSeasonAsync(tmdbId, season, ct).ConfigureAwait(false);
            }
            catch (MetadataUnavailableException)
            {
                // The title is saved. This season loads the next time its page is opened online.
            }
        }
    }

    public RemovedSave? Remove(int tmdbId, TitleKind kind)
    {
        var details = cache.Stored(tmdbId, kind); // first: once removed, the title is no longer looked for among the kept ones
        var places = store.Remove(tmdbId, kind);
        library.NotifyChanged();
        return details is not null && places is not null ? new RemovedSave(details, places) : null;
    }

    public void Restore(RemovedSave removed)
    {
        store.Restore(removed.Details, removed.Places);
        library.NotifyChanged();
    }

    private SavedRemovalSettings Rules() => removal?.Invoke() ?? new SavedRemovalSettings();

    private bool HasLeft(SavedTitle item)
    {
        var rule = Rules().For(item.Kind);
        return rule != SavedRemoval.Never && HasLeft(rule, item, library.HeldTitles().GetValueOrDefault((item.TmdbId, item.Kind)));
    }

    private static bool HasLeft(SavedRemoval rule, SavedTitle item, HeldTitle? held) => rule switch
    {
        SavedRemoval.Downloaded => held is not null,
        SavedRemoval.Started => held?.Played >= item.Added,
        SavedRemoval.Watched => held is not null && (item.Kind == TitleKind.Movie || held.AllWatched) && held.Watched >= item.Added,
        _ => false,
    };

    public TitleDetails? Saved(int tmdbId, TitleKind kind) => store.Contains(tmdbId, kind) ? cache.Stored(tmdbId, kind) : null;

    public SeasonDetails? SavedSeason(int showTmdbId, int season) =>
        store.Contains(showTmdbId, TitleKind.Show) ? cache.StoredSeason(showTmdbId, season) : null;
}

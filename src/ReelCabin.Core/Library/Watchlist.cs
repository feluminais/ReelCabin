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

/// <summary>
/// The owner's watchlist. A saved title leaves the list once its movie is watched, or its show started, after it was
/// saved. Everything read here comes from the database, so the list works offline. An edit raises the library's
/// <see cref="ILibrary.Changed"/>.
/// </summary>
public interface IWatchlist
{
    /// <summary>Newest first.</summary>
    IReadOnlyList<WatchlistEntry> Entries();

    bool Contains(int tmdbId, TitleKind kind);

    /// <summary>
    /// Saves the title and keeps its details, poster and seasons for offline use. The task ends when all of that is
    /// stored. The title is on the list as soon as its details are.
    /// </summary>
    /// <exception cref="MetadataUnavailableException">The details could not be fetched. Nothing is saved.</exception>
    Task AddAsync(int tmdbId, TitleKind kind, CancellationToken ct);

    void Remove(int tmdbId, TitleKind kind);

    /// <summary>The stored details of a saved title. Null when it is not on the list.</summary>
    TitleDetails? Saved(int tmdbId, TitleKind kind);

    /// <summary>A stored season of a saved show. Null when it is not on the list or the season was never fetched.</summary>
    SeasonDetails? SavedSeason(int showTmdbId, int season);
}

/// <param name="keepImage">Downloads a poster so it shows offline.</param>
public sealed class Watchlist(
    WatchlistStore store,
    MetadataCache cache,
    LocalLibrary library,
    Func<string, CancellationToken, Task>? keepImage = null) : IWatchlist
{
    public IReadOnlyList<WatchlistEntry> Entries()
    {
        var saved = store.All();
        if (saved.Count == 0) return [];

        var held = library.HeldTitles();
        var entries = new List<WatchlistEntry>(saved.Count);
        foreach (var item in saved)
        {
            var onDisk = held.GetValueOrDefault((item.TmdbId, item.Kind));
            if (onDisk is not null && onDisk.LastWatchActivity(item.Kind) >= item.Added) continue;
            if (cache.Stored(item.TmdbId, item.Kind) is not { } d) continue;

            entries.Add(new WatchlistEntry(item.TmdbId, item.Kind, d.Name, d.Year, d.EndYear, d.PosterPath, d.Rating,
                item.Added, onDisk?.TitleId, d.Facts, d.RatingFrom, d.TmdbValue, d.ImdbRating, d.TmdbVotes, d.ImdbVotes));
        }

        return entries;
    }

    public bool Contains(int tmdbId, TitleKind kind) => store.Contains(tmdbId, kind);

    public async Task AddAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        var details = await cache.GetFactsAsync(tmdbId, kind, ct).ConfigureAwait(false);
        store.Add(tmdbId, kind);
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

    public void Remove(int tmdbId, TitleKind kind)
    {
        store.Remove(tmdbId, kind);
        library.NotifyChanged();
    }

    public TitleDetails? Saved(int tmdbId, TitleKind kind) => store.Contains(tmdbId, kind) ? cache.Stored(tmdbId, kind) : null;

    public SeasonDetails? SavedSeason(int showTmdbId, int season) =>
        store.Contains(showTmdbId, TitleKind.Show) ? cache.StoredSeason(showTmdbId, season) : null;
}

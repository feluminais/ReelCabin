using System.Globalization;
using System.Text.Json.Serialization;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Library;

/// <summary>A title saved to get or watch later.</summary>
/// <param name="LibraryTitleId">The library title when its files are on this PC ("Downloaded"). Null otherwise.</param>
/// <param name="Facts">Genres and people. Null if they were never fetched.</param>
/// <param name="Overview">Spares the phone a request for each title it shows more of.</param>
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
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int ImdbVotes = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Overview = null);

/// <summary>A title taken off the watchlist, with all it takes to put it back as it was.</summary>
public sealed record RemovedSave(TitleDetails Details, RemovedPlaces Places);

/// <summary>
/// An account's watchlist, shown as Saved. A saved title leaves the list by the rule in <see cref="SavedRemovalSettings"/>.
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

/// <param name="store">The account's own.</param>
/// <param name="cache">Where the details come from and are kept.</param>
/// <param name="library">The library as the same account sees it, so a title it can't reach isn't named as being there.</param>
/// <param name="keepImage">
/// Downloads a poster. With it, a saved title's poster and seasons are stored too and show offline. Null stores the
/// details alone.
/// </param>
/// <param name="removal">When a title leaves by itself. Null keeps every title until it is removed.</param>
/// <param name="limit">How many titles the list takes. Null is no limit.</param>
public sealed class Watchlist(
    WatchlistStore store,
    MetadataCache cache,
    LocalLibrary library,
    Func<string, CancellationToken, Task>? keepImage = null,
    Func<SavedRemovalSettings>? removal = null,
    int? limit = null) : IWatchlist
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
                item.Added, onDisk?.TitleId, d.Facts, d.RatingFrom, d.TmdbValue, d.ImdbRating, d.TmdbVotes, d.ImdbVotes,
                d.Overview));
        }

        return entries;
    }

    public bool Contains(int tmdbId, TitleKind kind) => store.Find(tmdbId, kind) is { } item && !HasLeft(item);

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">The list has as many titles as it takes.</exception>
    public async Task AddAsync(int tmdbId, TitleKind kind, CancellationToken ct)
    {
        RefuseFull(tmdbId, kind);
        var details = await cache.GetFactsAsync(tmdbId, kind, ct).ConfigureAwait(false);
        if (store.Find(tmdbId, kind) is { } item && HasLeft(item)) store.Renew(tmdbId, kind);
        else store.Add(details);
        library.NotifyProgressChanged();

        if (keepImage is null) return;

        if (details.PosterPath is { } poster) await keepImage(poster, ct).ConfigureAwait(false);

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
        library.NotifyProgressChanged();
        return details is not null && places is not null ? new RemovedSave(details, places) : null;
    }

    public void Restore(RemovedSave removed)
    {
        store.Restore(removed.Details, removed.Places);
        library.NotifyProgressChanged();
    }

    /// <summary><see cref="Restore(RemovedSave)"/> for a caller that kept the places alone.</summary>
    /// <exception cref="MetadataUnavailableException">The details are no longer stored and could not be fetched.</exception>
    /// <exception cref="InvalidOperationException">The list has as many titles as it takes.</exception>
    public async Task RestoreAsync(int tmdbId, TitleKind kind, RemovedPlaces places, CancellationToken ct)
    {
        RefuseFull(tmdbId, kind);
        Restore(new RemovedSave(await cache.GetFactsAsync(tmdbId, kind, ct).ConfigureAwait(false), places));
    }

    private void RefuseFull(int tmdbId, TitleKind kind)
    {
        if (limit is { } most && !store.Contains(tmdbId, kind) && store.All().Count >= most)
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Saved holds at most {most:N0} titles. Remove one to save another."));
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

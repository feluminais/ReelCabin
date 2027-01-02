using System.Globalization;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Remote;

/// <summary>
/// The library of the server a viewer is signed in to, behind the interface the pages already use. Every read waits for
/// the server on the caller's thread, which is why the pages run theirs on the thread pool. Failures are thrown
/// (<see cref="ServerUnreachableException"/>, <see cref="ApiException"/>) for the page's query to show.
/// The edits of <see cref="IOwnerLibrary"/> stay on the owner's PC.
/// </summary>
public sealed class RemoteLibrary : ICollectionLibrary, IDisposable
{
    private const string LibraryChangedEvent = "library-changed";

    private readonly ApiClient _client;
    private readonly ConnectionMonitor _monitor;

    /// <param name="client">The client to read through.</param>
    /// <param name="monitor">Holds the one events connection, so this listens to it and opens none.</param>
    public RemoteLibrary(ApiClient client, ConnectionMonitor monitor)
    {
        _client = client;
        _monitor = monitor;
        monitor.EventReceived += OnEvent;
        monitor.Changed += OnConnectionChanged;
    }

    /// <summary>Raised on the monitor's thread, or on the thread of the caller that made the edit.</summary>
    public event Action? Changed;

    public IReadOnlyList<ContinueItem> ContinueWatching(int limit, TitleKind? kind = null) =>
        Shelf<ContinueItem>("continue", limit, kind, static item => item.Kind);

    // Not found is an error here: a server too old to have the route answers that too, and the title would stay listed.
    public void DismissContinue(int titleId)
    {
        _client.Send(HttpMethod.Post, Route("continue/{0}/dismiss", titleId));
        Changed?.Invoke();
    }

    public void RestoreContinue(int titleId)
    {
        _client.Send(HttpMethod.Delete, Route("continue/{0}/dismiss", titleId));
        Changed?.Invoke();
    }

    public void DismissRecent(int titleId)
    {
        try
        {
            _client.Send(HttpMethod.Post, Route("recent/{0}/dismiss", titleId));
        }
        catch (ApiException e) when (e.Code == ApiErrorCode.NotFound)
        {
            // A title that isn't on the list changes nothing, as it doesn't locally.
            return;
        }

        Changed?.Invoke();
    }

    public void RestoreRecent(int titleId)
    {
        _client.Send(HttpMethod.Delete, Route("recent/{0}/dismiss", titleId));
        Changed?.Invoke();
    }

    public IReadOnlyList<TitleCard> RecentlyAdded(int limit, TitleKind? kind = null) =>
        Shelf<TitleCard>("recent", limit, kind, static item => item.Kind);

    private IReadOnlyList<T> Shelf<T>(string route, int limit, TitleKind? kind, Func<T, TitleKind> kindOf)
    {
        var limited = Limited(route, limit);
        if (kind is not { } wanted) return _client.GetList<T>(limited);

        var items = _client.GetList<T>($"{limited}&kind={wanted}");
        if (items.All(item => kindOf(item) == wanted)) return items;

        // Older servers ignore kind. A full mixed page can have more matches past its limit.
        if (items.Count == limit && limit != int.MaxValue)
            items = _client.GetList<T>(Limited(route, int.MaxValue));
        return [.. items.Where(item => kindOf(item) == wanted).Take(limit)];
    }

    public IReadOnlyList<UpcomingEpisode> Upcoming(DateOnly from, int limit)
    {
        try
        {
            return _client.GetList<UpcomingEpisode>(string.Create(CultureInfo.InvariantCulture, $"{Limited("upcoming", limit)}&from={from:yyyy-MM-dd}"));
        }
        catch (ApiException e) when (e.Code == ApiErrorCode.NotFound)
        {
            // A server from before the row.
            return [];
        }
    }

    // includeHidden is not sent: hidden titles never leave the owner's PC.
    public IReadOnlyList<TitleCard> Titles(TitleKind kind, TitleSort sort, bool includeHidden) =>
        _client.GetList<TitleCard>($"titles?kind={kind}&sort={sort}");

    public TitleDetailsView? Title(int titleId)
    {
        try
        {
            return _client.Get<TitleDetailsView>(Route("titles/{0}", titleId));
        }
        catch (ApiException e) when (e.Code == ApiErrorCode.NotFound)
        {
            return null;
        }
    }

    public IReadOnlyList<TitleCard> SimilarTo(int titleId, int limit)
    {
        try
        {
            // Not kept like the lists of the pages: one for every title opened would push those out.
            return _client.Get<List<TitleCard>>(Limited(Route("titles/{0}/similar", titleId), limit));
        }
        catch (ApiException e) when (e.Code == ApiErrorCode.NotFound)
        {
            // The title is gone, or the server is too old to say what is like it.
            return [];
        }
    }

    // Hidden titles never leave the owner's PC, so includeHidden changes nothing.
    public IReadOnlyList<CollectionView> Collections(bool includeHidden)
    {
        try
        {
            return _client.GetList<CollectionView>("collections");
        }
        catch (ApiException e) when (e.Code == ApiErrorCode.NotFound)
        {
            // A server from before collections were shared.
            return [];
        }
    }

    public int CreateCollection(string name, IReadOnlyCollection<int> titleIds, TitleFilter? filter = null)
    {
        var made = _client.Send<CollectionView>(HttpMethod.Post, "collections", new CreateCollectionRequest(name, [.. titleIds], filter));
        if (filter is { IsEmpty: false } && made.Filter is null)
        {
            // It made one that would stay empty.
            DeleteCollection(made.Id, made.Revision);
            throw NoFilters();
        }

        Changed?.Invoke();
        return made.Id;
    }

    public void SetCollectionFilter(int collectionId, TitleFilter? filter)
    {
        try
        {
            EditCollection(HttpMethod.Put, Route("collections/{0}/filter", collectionId), new CollectionFilterRequest(filter));
        }
        catch (ArgumentException) when (Collections(includeHidden: false).Any(c => c.Id == collectionId))
        {
            // The collection is there, so it was the route that was not found.
            throw NoFilters();
        }
    }

    private static NotSupportedException NoFilters() => new("Update ReelCabin on the owner's PC.");

    public void RenameCollection(int collectionId, string name, int? revision = null) =>
        EditCollection(HttpMethod.Put, Route("collections/{0}", collectionId), new RenameCollectionRequest(name, revision));

    public void DeleteCollection(int collectionId, int? revision = null) =>
        EditCollection(HttpMethod.Delete, string.Create(CultureInfo.InvariantCulture, $"collections/{collectionId}?revision={revision}"));

    public void AddToCollection(int collectionId, IReadOnlyCollection<int> titleIds, int? revision = null) =>
        EditCollection(HttpMethod.Post, Route("collections/{0}/titles", collectionId), new CollectionTitlesRequest([.. titleIds], revision));

    public void RemoveFromCollection(int collectionId, IReadOnlyCollection<int> titleIds, int? revision = null) =>
        EditCollection(HttpMethod.Post, Route("collections/{0}/titles/remove", collectionId), new CollectionTitlesRequest([.. titleIds], revision));

    public void ReorderCollections(IReadOnlyList<int> collectionIds) =>
        EditCollection(HttpMethod.Put, "collections/order", new CollectionOrderRequest(collectionIds));

    public void ReorderCollection(int collectionId, IReadOnlyList<int> titleIds) =>
        EditCollection(HttpMethod.Put, Route("collections/{0}/order", collectionId), new CollectionOrderRequest(titleIds));

    // The refusals are thrown the way this PC's own library throws them.
    private void EditCollection(HttpMethod method, string route, object? body = null)
    {
        try
        {
            _client.Send(method, route, body);
        }
        catch (ApiException e) when (e.Code == ApiErrorCode.CollectionChanged)
        {
            throw new CollectionChangedException();
        }
        catch (ApiException e) when (e.Code == ApiErrorCode.NotFound)
        {
            throw new ArgumentException("There is no such collection.", nameof(route), e);
        }

        Changed?.Invoke();
    }

    public IReadOnlyList<ReviewItem> NeedsReview() => [];

    public int NeedsReviewCount() => 0;

    // Without a row the pages would say the library has no folders. It tells nothing about the owner's disks.
    public IReadOnlyList<FolderRow> Folders() =>
        [new FolderRow(0, string.Empty, Enabled: true, Hidden: false, Unavailable: false, FileCount: 0, IgnoredFolders: [])];

    public IReadOnlyList<TitleCard> SearchLocal(string query, int limit) =>
        _client.Get<List<TitleCard>>(RemoteSearchService.LocalRoute(query, limit));

    public int? NextEpisodeFileId(int titleId)
    {
        try
        {
            return _client.Get<NextReply>(Route("titles/{0}/next", titleId)).FileId;
        }
        catch (ApiException e) when (e.Code == ApiErrorCode.NotFound)
        {
            return null;
        }
    }

    /// <summary>For what changes the server's answers without it saying so, such as this viewer's own progress reaching it.</summary>
    public void NotifyChanged() => Changed?.Invoke();

    public void SetWatched(int fileId, bool watched)
    {
        // No Changed: the page that edits refreshes itself afterwards.
        _client.Send(HttpMethod.Put, Route("files/{0}/watched", fileId), new WatchedRequest(watched));
    }

    public void SetTitleWatched(int titleId, IReadOnlyCollection<int> fileIds, bool watched) =>
        _client.Send(HttpMethod.Put, Route("titles/{0}/watched", titleId), new TitleWatchedRequest(watched, [.. fileIds]));

    public void ResetProgress(int fileId) => _client.Send(HttpMethod.Delete, Route("files/{0}/progress", fileId));

    /// <summary>The server resets one title at a time.</summary>
    public void ResetTitles(IReadOnlyCollection<int> titleIds)
    {
        foreach (var titleId in titleIds.Distinct()) _client.Send(HttpMethod.Delete, Route("titles/{0}/progress", titleId));
        Changed?.Invoke();
    }

    public void SetShowWatched(int titleId, bool watched) =>
        _client.Send(HttpMethod.Put, Route("titles/{0}/show-watched", titleId), new WatchedRequest(watched));

    public void SetShowEpisodesWatched(int titleId, bool watched) =>
        _client.Send(HttpMethod.Put, Route("titles/{0}/episodes-watched", titleId), new WatchedRequest(watched));

    /// <summary>The server marks one title at a time: a show's own mark, or a movie with the files its title page lists.</summary>
    public void MarkWatched(IReadOnlyCollection<int> titleIds, IReadOnlyCollection<int> fileIds, bool watched)
    {
        foreach (var titleId in titleIds)
        {
            if (Title(titleId) is not { } title) continue;

            if (title.Kind == TitleKind.Show)
            {
                if (title.ShowMarkedWatched != watched) SetShowWatched(titleId, watched);
                continue;
            }

            // Every file goes, and the server changes those not that way already: a movie watched on a copy that is
            // gone has no watched file, and unwatching the one left takes its mark back.
            if (title.Watched != watched || title.Files.Any(f => f.Watched != watched))
                SetTitleWatched(titleId, title.Files.Select(f => f.FileId).ToList(), watched);
        }

        foreach (var fileId in fileIds) SetWatched(fileId, watched);
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _monitor.EventReceived -= OnEvent;
        _monitor.Changed -= OnConnectionChanged;
    }

    private static string Route(string format, int id) => string.Format(CultureInfo.InvariantCulture, format, id);

    private static string Limited(string route, int limit) => string.Create(CultureInfo.InvariantCulture, $"{route}?limit={limit}");

    private void OnEvent(ServerEvent happened)
    {
        if (happened.Name == LibraryChangedEvent) Changed?.Invoke();
    }

    // Whatever changed while the link was down went unheard, so coming back is a change too.
    private void OnConnectionChanged()
    {
        if (_monitor.State == ConnectionState.Connected) Changed?.Invoke();
    }
}

using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using ReelCabin.Core.Identification;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Library;

/// <summary>
/// <see cref="IOwnerLibrary"/> over the local database. This half holds the edits and the delete. The queries are in
/// LocalLibrary.Queries.cs.
/// <para>
/// Edits only write to the database, apart from the copy of a chosen poster in the app's data.
/// <see cref="DeleteFromDiskAsync"/> is the one call that touches media files, and it
/// sends them to the Recycle Bin through the injected function (a file Windows would delete for good, or that
/// could not be moved, stays and is reported). Their rows are removed from the library at once
/// rather than left for the next scan to mark missing, so the title leaves as soon as the user confirms. Where it goes is
/// in LocalLibrary.Archive.cs.
/// </para>
/// <para>
/// <see cref="Changed"/> is raised on the calling thread after every edit. When the data changes behind the
/// library's back (a scan, an identification run) the app calls <see cref="NotifyChanged"/>.
/// </para>
/// </summary>
public sealed partial class LocalLibrary : IOwnerLibrary
{
    private readonly LibraryDatabase _db;
    private readonly IMetadataProvider _provider;
    private readonly MetadataCacheStore? _cache;
    private readonly Func<string, RecycleResult> _sendToRecycleBin;
    private readonly Func<string, DriveType> _driveTypeOf;
    private readonly FileStore _files;
    private readonly FolderStore _folders;
    private readonly TitleStore _titles;
    private readonly MatchStore _matches;
    private readonly ProgressStore _progress;
    private readonly OverrideStore _overrides;
    private readonly CollectionStore _collections;
    private readonly TitleOrderStore _titleOrder;
    private readonly CustomPosters? _posters;
    private readonly ArchiveStore _archive;
    private readonly AsideStore _aside;
    private readonly ConcurrentDictionary<int, ScanInfo> _scans;
    private readonly Shared _shared;
    private readonly CurrentLibraryBase _current;
    private readonly Viewer _viewer;
    private readonly bool _usesSharedBase;
    private readonly TimeProvider _time;

    /// <param name="archiveDeleted">Whether a title that lost its last file is archived. True when left out.</param>
    public LocalLibrary(
        LibraryDatabase db,
        IMetadataProvider provider,
        Func<string, RecycleResult>? sendToRecycleBin = null,
        TimeProvider? timeProvider = null,
        Func<string, DriveType>? driveTypeOf = null,
        bool shareSnapshots = false,
        MetadataCacheStore? cache = null,
        CustomPosters? posters = null,
        Func<bool>? archiveDeleted = null)
    {
        _db = db;
        _provider = provider;
        _cache = cache;
        _posters = posters;
        _collections = new CollectionStore(db);
        _titleOrder = new TitleOrderStore(db);
        _sendToRecycleBin = sendToRecycleBin ?? RecycleBin.Send;
        _driveTypeOf = driveTypeOf ?? DriveTypeOf;
        _files = new FileStore(db);
        _folders = new FolderStore(db, timeProvider);
        _titles = new TitleStore(db, timeProvider);
        _matches = new MatchStore(db, timeProvider);
        _progress = new ProgressStore(db, timeProvider);
        _overrides = new OverrideStore(db);
        _scans = new ConcurrentDictionary<int, ScanInfo>();
        _archive = new ArchiveStore(db, timeProvider);
        _aside = new AsideStore(db, _matches, timeProvider ?? TimeProvider.System);
        _shared = new Shared(
            shareSnapshots ? new SharedLibraryBase(db, timeProvider ?? TimeProvider.System) : null, archiveDeleted ?? (() => true));
        _viewer = Viewer.Owner;
        _usesSharedBase = false;
        _current = new CurrentLibraryBase(db);
        _time = timeProvider ?? TimeProvider.System;
    }

    private LocalLibrary(LocalLibrary source, Viewer viewer)
    {
        _db = source._db;
        _provider = source._provider;
        _cache = source._cache;
        _sendToRecycleBin = source._sendToRecycleBin;
        _driveTypeOf = source._driveTypeOf;
        _files = source._files;
        _folders = source._folders;
        _titles = source._titles;
        _matches = source._matches;
        _progress = source._progress;
        _overrides = source._overrides;
        _collections = new CollectionStore(source._db, viewer.UserId);
        _titleOrder = source._titleOrder;
        _posters = source._posters;
        _archive = source._archive;
        _aside = source._aside;
        _scans = source._scans;
        _shared = source._shared;
        _viewer = viewer;
        _usesSharedBase = true;
        _current = source._current;
        _time = source._time;
    }

    /// <summary>
    /// The same library seen by another viewer: their progress and their folders. It shares the stores, the scan
    /// info and <see cref="Changed"/> with this one, so an edit through either reaches everyone listening.
    /// </summary>
    public LocalLibrary ForViewer(Viewer viewer)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        return new LocalLibrary(this, viewer);
    }

    /// <summary>Something this PC's pages show changed: the library, or the owner's own progress or collections.</summary>
    public event Action? Changed
    {
        add => _shared.Changed += value;
        remove => _shared.Changed -= value;
    }

    /// <summary>The library that every viewer shares changed. Progress and collections don't count: they belong to one account.</summary>
    public event Action? ContentChanged
    {
        add => _shared.ContentChanged += value;
        remove => _shared.ContentChanged -= value;
    }

    /// <summary>Raised with the account whose watched marks, positions, dismissals or collections changed.</summary>
    public event Action<int>? ProgressChanged
    {
        add => _shared.ProgressChanged += value;
        remove => _shared.ProgressChanged -= value;
    }

    /// <summary>Tells the library its data changed underneath it (after a scan or an identification run).</summary>
    public void NotifyChanged() => RaiseChanged();

    /// <summary>Tells the library that what only this viewer sees changed, such as their progress. The library itself is as it was.</summary>
    public void NotifyProgressChanged() => _shared.RaiseProgress(_viewer.UserId);

    /// <summary>
    /// Keeps what a scan found that the database does not: the non-media folders it skipped and whether the folder
    /// could be read. The app calls this with every scan result. It also raises <see cref="Changed"/>.
    /// </summary>
    public void RecordScan(int folderId, ScanResult result)
    {
        _scans.AddOrUpdate(
            folderId,
            _ => new ScanInfo(result.IgnoredFolders, result.FolderUnavailable),
            // An unreadable folder reports no listing, so the last list of skipped folders stays.
            (_, previous) => new ScanInfo(result.FolderUnavailable ? previous.IgnoredFolders : result.IgnoredFolders, result.FolderUnavailable));
        RaiseChanged();
    }

    // ---- Edits ----

    public void Rename(TargetKind kind, int id, string? displayName)
    {
        if (kind == TargetKind.Folder) throw new ArgumentException("A folder has no display name to change.", nameof(kind));

        _overrides.SetDisplayName(kind, id, displayName);
        RaiseChanged();
    }

    public void SetHidden(TargetKind kind, int id, bool hidden)
    {
        _overrides.SetHidden(kind, id, hidden);
        RaiseChanged();
    }

    public void SetWatched(int fileId, bool watched)
    {
        RequireFile(fileId);
        _progress.SetWatched(_viewer.UserId, fileId, watched);
        NotifyProgressChanged();
    }

    public void ResetProgress(int fileId)
    {
        RequireFile(fileId);
        _progress.ResetProgress(_viewer.UserId, fileId);
        NotifyProgressChanged();
    }

    /// <summary>A title that is not in the library is left alone.</summary>
    public void ResetTitles(IReadOnlyCollection<int> titleIds)
    {
        var snapshot = Snapshot();
        var titles = titleIds.Where(snapshot.Titles.ContainsKey).Distinct().ToList();
        if (titles.Count == 0) return;

        _progress.ResetTitles(_viewer.UserId, titles);
        NotifyProgressChanged();
    }

    public void SetShowWatched(int titleId, bool watched) => MarkShow(titleId, watched);

    /// <summary>What <see cref="SetShowWatched"/> does. A show already that way is left alone.</summary>
    /// <returns>Whether the mark changed.</returns>
    /// <exception cref="ArgumentException">The viewer has no show with this id.</exception>
    public bool MarkShow(int titleId, bool watched)
    {
        var snapshot = Snapshot();
        RequireShow(snapshot, titleId);
        if (snapshot.MarkedShows.ContainsKey(titleId) == watched) return false;

        _progress.SetShowWatched(_viewer.UserId, titleId, watched);
        NotifyProgressChanged();
        return true;
    }

    public void SetShowEpisodesWatched(int titleId, bool watched) => MarkShowEpisodes(titleId, watched);

    /// <summary>What <see cref="SetShowEpisodesWatched"/> does. A file already that way is left alone.</summary>
    /// <returns>How many files changed.</returns>
    /// <exception cref="ArgumentException">The viewer has no show with this id.</exception>
    public int MarkShowEpisodes(int titleId, bool watched)
    {
        var snapshot = Snapshot();
        RequireShow(snapshot, titleId);
        var changing = snapshot.FilesByTitle[titleId].Where(f => f.Watched != watched).Select(f => f.Id).ToList();
        if (changing.Count == 0) return 0;

        _progress.SetWatched(_viewer.UserId, changing, watched);
        NotifyProgressChanged();
        return changing.Count;
    }

    private static void RequireShow(LibrarySnapshot snapshot, int titleId)
    {
        if (!snapshot.Titles.TryGetValue(titleId, out var title) || title.Kind != TitleKind.Show)
            throw new ArgumentException($"There is no show with id {titleId}.", nameof(titleId));
    }

    public void SetTitleWatched(int titleId, IReadOnlyCollection<int> fileIds, bool watched) => MarkTitle(titleId, fileIds, watched);

    /// <summary>What <see cref="SetTitleWatched"/> does. A file that isn't this title's, or is already that way, is left alone.</summary>
    /// <returns>How many files changed.</returns>
    public int MarkTitle(int titleId, IReadOnlyCollection<int> fileIds, bool watched)
    {
        var snapshot = Snapshot();
        if (!snapshot.Titles.ContainsKey(titleId)) return 0;

        if (ChangesOwnMark(snapshot, titleId, watched))
        {
            _progress.SetWatched(_viewer.UserId, [], watched, [titleId]);
            NotifyProgressChanged();
            return 0;
        }

        var named = fileIds.ToHashSet();
        var files = snapshot.FilesByTitle[titleId].Where(f => named.Contains(f.Id)).ToList();
        var changing = files.Where(f => f.Watched != watched).Select(f => f.Id)
            .Concat(watched ? [] : MarkedMovieFile(snapshot, titleId, files))
            .Distinct().ToList();
        if (changing.Count == 0) return 0;

        _progress.SetWatched(_viewer.UserId, changing, watched);
        NotifyProgressChanged();
        return changing.Count;
    }

    // A movie is marked through its files. One with none, as in the Archive, has only the mark itself.
    private static bool ChangesOwnMark(LibrarySnapshot snapshot, int titleId, bool watched) =>
        snapshot.Titles[titleId].Kind == TitleKind.Movie && snapshot.FilesByTitle[titleId].Count == 0
        && snapshot.WatchedMovies.Contains(titleId) != watched;

    // A movie watched on a copy that is gone keeps its mark with no watched file here. Unwatching one of its files is
    // what takes the mark back, so one of the given files goes along.
    private static IEnumerable<int> MarkedMovieFile(LibrarySnapshot snapshot, int titleId, IEnumerable<FileEntry> files) =>
        snapshot.WatchedMovies.Contains(titleId) ? files.Take(1).Select(f => f.Id) : [];

    public IReadOnlyList<int> LeaveUnmatched(int fileId, IReadOnlyCollection<int>? include = null, bool separate = false)
    {
        var file = RequireFile(fileId);
        var name = string.IsNullOrWhiteSpace(file.Parsed.Title) ? Path.GetFileNameWithoutExtension(file.RelPath) : file.Parsed.Title;
        var left = _matches.KeepReviewTitle(fileId, include, separate && file.Parsed.Kind == MediaKind.Episode ? name : null);
        if (left.Count > 0) RaiseChanged();
        return left;
    }

    public IReadOnlyList<int> FileIdsOf(int titleId) =>
        _files.OfTitle(titleId).Where(f => _viewer.CanReach(f.FolderId)).Select(f => f.Id).ToList();

    public IReadOnlyList<string> FilePaths(IReadOnlyCollection<int> fileIds)
    {
        var folders = _folders.All().ToDictionary(f => f.Id, f => f.Path);
        return fileIds.Distinct()
            .Select(_files.Get)
            .Where(f => f is not null && _viewer.CanReach(f.FolderId))
            .Select(f => InsideLibrary(folders, f!.FolderId, f.RelPath))
            .OfType<string>()
            .ToList();
    }

    /// <summary>
    /// The disk is asked again for every file, whatever its row says: a file that is back, or whose folder can't be
    /// read right now, keeps its row.
    /// </summary>
    public int RemoveMissing(TargetKind kind, int id)
    {
        var gone = GoneOf(kind, [id]);
        if (gone.Count == 0) return 0;

        var departure = _archive.RemoveFiles(gone, ArchivesDeleted, onlyMissing: true);
        if (departure.Files > 0) Settle(departure, ArchiveReason.FilesDeleted);
        return departure.Files;
    }

    public AfterFiles AfterRemovingMissing(TargetKind kind, IReadOnlyCollection<int> ids) =>
        _archive.After(GoneOf(kind, ids), ArchivesDeleted);

    private List<int> GoneOf(TargetKind kind, IReadOnlyCollection<int> ids)
    {
        var snapshot = Snapshot();
        return GoneAmong(snapshot, kind switch
        {
            TargetKind.Title => ids.SelectMany(id => snapshot.FilesByTitle.GetValueOrDefault(id) ?? []),
            TargetKind.Episode => snapshot.Files.Where(f => f.Episodes.Any(e => ids.Contains(e.EpisodeId))),
            TargetKind.File => ids.Where(snapshot.FilesById.ContainsKey).Select(id => snapshot.FilesById[id]),
            _ => throw new ArgumentException("Only a title, an episode or a file has missing files to remove.", nameof(kind)),
        });
    }

    public int MarkMissingReviewFiles()
    {
        var snapshot = Snapshot();
        var folders = snapshot.Folders.ToDictionary(f => f.Id, f => f.Path);
        var gone = snapshot.Files
            .Where(f => f.Status == "review" && !f.Missing && !f.Hidden
                        && folders.TryGetValue(f.FolderId, out var folder)
                        && FilePresence.IsGone(folder, f.RelPath))
            .Select(f => f.Id)
            .ToList();
        var marked = gone.Count == 0 ? 0 : _files.MarkMissing(gone);
        if (marked > 0) RaiseChanged();
        return marked;
    }

    /// <summary>A title or file that is not in the library, or already that way, is left alone.</summary>
    public void MarkWatched(IReadOnlyCollection<int> titleIds, IReadOnlyCollection<int> fileIds, bool watched)
    {
        var snapshot = Snapshot();
        var titles = titleIds.Distinct().Where(snapshot.Titles.ContainsKey).ToLookup(id => snapshot.Titles[id].Kind);

        // A show gets its own mark, which leaves its episodes as they are. A movie is its files, if it has any.
        var marked = titles[TitleKind.Show].Where(id => snapshot.MarkedShows.ContainsKey(id) != watched)
            .Concat(titles[TitleKind.Movie].Where(id => ChangesOwnMark(snapshot, id, watched))).ToList();
        var named = titles[TitleKind.Movie].SelectMany(id => snapshot.FilesByTitle[id])
            .Concat(fileIds.Where(snapshot.FilesById.ContainsKey).Select(id => snapshot.FilesById[id]));
        var changing = named.Where(f => f.Watched != watched).Select(f => f.Id)
            .Concat(watched ? [] : titles[TitleKind.Movie].SelectMany(id => MarkedMovieFile(snapshot, id, snapshot.FilesByTitle[id])))
            .Distinct().ToList();
        if (changing.Count == 0 && marked.Count == 0) return;

        _progress.SetWatched(_viewer.UserId, changing, watched, marked);
        NotifyProgressChanged();
    }

    public void SetTitlesHidden(IReadOnlyCollection<int> titleIds, bool hidden)
    {
        if (titleIds.Count == 0) return;

        _overrides.SetHidden(TargetKind.Title, titleIds, hidden);
        RaiseChanged();
    }

    // ---- Collections ----

    public int CreateCollection(string name, IReadOnlyCollection<int> titleIds, TitleFilter? filter = null)
    {
        var id = _collections.Create(name, titleIds, filter);
        NotifyProgressChanged();
        return id;
    }

    public void SetCollectionFilter(int collectionId, TitleFilter? filter)
    {
        _collections.SetFilter(collectionId, filter);
        NotifyProgressChanged();
    }

    public void RenameCollection(int collectionId, string name, int? revision = null)
    {
        _collections.Rename(collectionId, name, revision);
        NotifyProgressChanged();
    }

    public void DeleteCollection(int collectionId, int? revision = null)
    {
        if (_collections.Delete(collectionId, revision) is { } poster) _posters?.Delete(poster);
        NotifyProgressChanged();
    }

    public void SetCollectionImage(int collectionId, byte[]? png)
    {
        var posters = _posters ?? throw new InvalidOperationException("This library has nowhere to keep pictures.");
        var path = png is null ? null : posters.Save(png);
        string? previous;
        try
        {
            previous = _collections.SetPoster(collectionId, path);
        }
        catch
        {
            if (path is not null) posters.Delete(path);
            throw;
        }

        if (previous is not null) posters.Delete(previous);
        NotifyProgressChanged();
    }

    public void SetCollectionLook(int collectionId, CollectionLook look)
    {
        _collections.SetLook(collectionId, look);
        NotifyProgressChanged();
    }

    public void AddToCollection(int collectionId, IReadOnlyCollection<int> titleIds, int? revision = null)
    {
        _collections.Add(collectionId, titleIds, revision, MatchesOf(collectionId));
        NotifyProgressChanged();
    }

    public void RemoveFromCollection(int collectionId, IReadOnlyCollection<int> titleIds, int? revision = null)
    {
        _collections.Remove(collectionId, titleIds, revision, MatchesOf(collectionId));
        NotifyProgressChanged();
    }

    public void AddSavedToCollection(int collectionId, int tmdbId, TitleKind kind)
    {
        _collections.AddSaved(collectionId, tmdbId, kind);
        NotifyProgressChanged();
    }

    public void RemoveSavedFromCollection(int collectionId, int tmdbId, TitleKind kind)
    {
        _collections.RemoveSaved(collectionId, tmdbId, kind);
        NotifyProgressChanged();
    }

    public void ReorderCollections(IReadOnlyList<int> collectionIds)
    {
        _collections.Reorder(collectionIds);
        NotifyProgressChanged();
    }

    public void ReorderCollection(int collectionId, IReadOnlyList<int> titleIds)
    {
        _collections.ReorderTitles(collectionId, titleIds);
        NotifyProgressChanged();
    }

    public void ReorderSavedInCollection(int collectionId, IReadOnlyList<SavedRef> saved)
    {
        _collections.ReorderSaved(collectionId, saved.Select(s => (s.TmdbId, s.Kind)).ToList());
        NotifyProgressChanged();
    }

    public void ReorderTitles(IReadOnlyList<int> titleIds)
    {
        _titleOrder.Reorder(titleIds);
        RaiseChanged();
    }

    // ---- Posters ----

    public PosterState? Poster(int titleId)
    {
        var snapshot = Snapshot();
        return snapshot.Titles.TryGetValue(titleId, out var title)
            ? new PosterState(title.Id, title.Kind, title.TmdbId, snapshot.PosterPath(title), title.PosterPath ?? title.FilePoster)
            : null;
    }

    public void SetPoster(int titleId, string? posterPath)
    {
        var title = RequireTitle(titleId);

        // The default poster needs no override, so a newer one TMDB picks later still arrives.
        if (posterPath == (title.PosterPath ?? title.FilePoster))
        {
            ReplacePoster(titleId, null);
            return;
        }

        if (posterPath is not null && !(posterPath is ['/', .. var name] && TmdbImageName.IsValid(name) && !CustomPosters.IsCustom(posterPath)))
            throw new ArgumentException($"\"{posterPath}\" is not a TMDB poster.", nameof(posterPath));

        ReplacePoster(titleId, posterPath);
    }

    public void SetPosterImage(int titleId, byte[] png)
    {
        var posters = _posters ?? throw new InvalidOperationException("This library has nowhere to keep pictures.");
        RequireTitle(titleId);
        var path = posters.Save(png);
        try
        {
            ReplacePoster(titleId, path);
        }
        catch
        {
            posters.Delete(path);
            throw;
        }
    }

    // The copy the title showed before belongs to nothing once the override moves on.
    private void ReplacePoster(int titleId, string? posterPath)
    {
        var previous = _overrides.SetPoster(titleId, posterPath);
        if (previous is not null && previous != posterPath) _posters?.Delete(previous);
        RaiseChanged();
    }

    private TitleRow RequireTitle(int titleId) =>
        Snapshot().Titles.TryGetValue(titleId, out var title)
            ? title
            : throw new ArgumentException($"There is no title with id {titleId}.", nameof(titleId));

    /// <summary>
    /// Everything TMDB has to say is fetched first and stored after, so a failed lookup leaves the file as it was.
    /// An episode gets a rule for its show folder and parsed title. The match, the rule and the other files of
    /// that show waiting in review or offline (set back to pending) are written in one transaction, and the next
    /// identification run applies the rule to those files. A movie, or a file outside a show folder, gets no rule.
    /// </summary>
    public Task FixMatchAsync(int fileId, int tmdbId, TitleKind kind, CancellationToken ct) =>
        FixMatchAsync(fileId, tmdbId, kind, withRule: true, ct);

    public Task FixFileMatchAsync(int fileId, int tmdbId, TitleKind kind, CancellationToken ct) =>
        FixMatchAsync(fileId, tmdbId, kind, withRule: false, ct);

    public async Task KeepUnderShowAsync(int fileId, int tmdbId, CancellationToken ct)
    {
        RequireFile(fileId);
        var titleId = _titles.ByTmdb(tmdbId, TitleKind.Show)?.Id
            ?? _titles.Upsert(await _provider.GetTitleAsync(tmdbId, TitleKind.Show, ct).ConfigureAwait(false));
        _matches.SetUserMatch(fileId, titleId, [], null);
        _titles.DeleteUnkeptProvisional();
        RaiseChanged();
    }

    public void SetEpisode(int fileId, int episodeId, int? part)
    {
        RequireFile(fileId);
        if (part is < 1) throw new ArgumentOutOfRangeException(nameof(part), part, "Parts are counted from 1.");

        var titleId = _matches.TitleOfEpisode(episodeId)
                      ?? throw new ArgumentException($"There is no episode with id {episodeId}.", nameof(episodeId));
        _matches.SetUserMatch(fileId, titleId, [episodeId], rule: null, part);
        _titles.DeleteUnkeptProvisional();
        RaiseChanged();
    }

    public NamedParts PartsNamedLike(int fileId)
    {
        var file = RequireFile(fileId);
        if (EpisodeResolver.NamedPart(file.Parsed) is not { } own) return NamedParts.None;

        var snapshot = Snapshot();
        if (!snapshot.FilesById.TryGetValue(fileId, out var entry) || entry.TitleId is not { } titleId) return new NamedParts(own.Number, []);

        var folder = FolderOf(file.RelPath);
        var story = snapshot.FilesByTitle[titleId]
            .Where(f => f.Id != fileId && f.FolderId == file.FolderId && !f.Missing
                        && string.Equals(FolderOf(f.RelPath), folder, StringComparison.OrdinalIgnoreCase))
            .Select(f => (File: f, Named: _files.Get(f.Id) is { } row ? EpisodeResolver.NamedPart(row.Parsed) : null))
            .Where(f => f.Named is { } named && named.Story == own.Story)
            .ToList();
        var placed = story.Where(f => f.File.Episodes.Count == 1).Select(f => f.File.Episodes[0].EpisodeId).Distinct().ToList();
        var others = story
            .Where(f => f.File.Episodes.Count == 0 && f.Named!.Value.Number != own.Number)
            .Select(f => (f.File.Id, f.Named))
            .GroupBy(f => f.Named!.Value.Number)
            .Where(sameNumber => sameNumber.Count() == 1)
            .Select(sameNumber => new PartFile(sameNumber.Single().Id, sameNumber.Key))
            .OrderBy(p => p.Part)
            .ToList();
        return new NamedParts(own.Number, others, placed.Count == 1 ? placed[0] : null);

        static string FolderOf(string relPath) => relPath[..(relPath.LastIndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) + 1)];
    }

    private async Task FixMatchAsync(int fileId, int tmdbId, TitleKind kind, bool withRule, CancellationToken ct)
    {
        var file = RequireFile(fileId);
        var parsed = file.Parsed;

        var details = await _provider.GetTitleAsync(tmdbId, kind, ct).ConfigureAwait(false);
        var seasons = new List<SeasonDetails>();
        var match = EpisodeMatch.None;
        if (kind == TitleKind.Show) (match, seasons) = await ResolveEpisodesAsync(file, details, ct).ConfigureAwait(false);

        var titleId = _titles.Upsert(details);
        foreach (var season in seasons) _titles.StoreSeason(titleId, season, match.Episodes);
        var episodeIds = _titles.EpisodeIds(titleId, match.Episodes.Select(e => (e.Season, e.Number)));

        var rule = withRule && kind == TitleKind.Show ? RuleOf(file) : null;
        _matches.SetUserMatch(fileId, titleId, episodeIds, rule, match.Part);

        _titles.DeleteUnkeptProvisional();
        RaiseChanged();
    }

    private static MatchRule? RuleOf(MediaFileRow file) =>
        file.Parsed is { Kind: MediaKind.Episode, ShowFolder.Length: > 0 } parsed && !string.IsNullOrWhiteSpace(parsed.Title)
            ? new MatchRule(file.FolderId, parsed.ShowFolder, parsed.Title)
            : null;

    // The files a show chosen for one of them is looked for among: those waiting for a decision.
    private static bool IsWaiting(MediaFileRow file) => file.Status is "review" or "offline" or "pending";

    /// <summary>
    /// The files waiting in the chosen file's show folder (its own folder when it is in none) whose names give the
    /// same show, or no show, are read against the
    /// show's episodes the way a match reads them, by the season and episode numbers in their names. Nothing is stored.
    /// A file whose name has no number, or one TMDB has no episode for, is listed as left in review. The chosen file
    /// is always matched, with the episodes found for it, if any.
    /// </summary>
    public async Task<FolderMatchProposal> ProposeFolderMatchAsync(int fileId, int tmdbId, CancellationToken ct)
    {
        var file = RequireFile(fileId);
        var details = await _provider.GetTitleAsync(tmdbId, TitleKind.Show, ct).ConfigureAwait(false);
        var folder = file.Parsed.ShowFolder is { Length: > 0 } showFolder ? showFolder : DirectoryOf(file.RelPath);

        // With no folder to go by, only the other episodes at the top that name no show either belong together.
        var nearby = folder.Length > 0
            ? _files.Below(file.FolderId, folder)
            : IsNameless(file) ? _files.ByFolder(file.FolderId).Where(f => !f.Missing && DirectoryOf(f.RelPath).Length == 0 && IsNameless(f)) : [];
        var around = nearby
            .Where(f => f.Id != fileId && IsWaiting(f) && SameShowName(file, f))
            .OrderBy(f => f.RelPath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var seasons = new Dictionary<int, SeasonDetails?>();
        var matches = new List<FolderMatchFile>();
        var skipped = new List<FolderMatchSkipped>();

        foreach (var candidate in new[] { file }.Concat(around))
        {
            var (match, _) = await ResolveEpisodesAsync(candidate, details, ct, seasons).ConfigureAwait(false);
            if (match.Episodes.Count > 0 || candidate.Id == fileId)
            {
                matches.Add(new FolderMatchFile(
                    candidate.Id, candidate.RelPath, [.. match.Episodes.Select(e => new EpisodeNumber(e.Season, e.Number))],
                    match.Episodes.Count == 0 ? null : EpisodeLabel(match.Episodes), match.Part));
            }
            else
            {
                skipped.Add(new FolderMatchSkipped(candidate.Id, candidate.RelPath, WhyNone(candidate.Parsed)));
            }
        }

        return new FolderMatchProposal(
            fileId, tmdbId, details.Name, details.Year, folder,
            matches, [.. skipped.OrderBy(s => s.RelPath, StringComparer.OrdinalIgnoreCase)]);
    }

    /// <summary>
    /// Stores a previewed proposal as the viewer's own matches, with the folder rule of the chosen file when it is to be remembered. A file that is no
    /// longer waiting (matched, marked or removed since the preview) is left as it is. Returns the files matched.
    /// </summary>
    public async Task<IReadOnlyList<int>> ApplyFolderMatchAsync(FolderMatchProposal proposal, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        var chosen = RequireFile(proposal.FileId);
        var details = await _provider.GetTitleAsync(proposal.TmdbId, TitleKind.Show, ct).ConfigureAwait(false);
        var seasons = new List<SeasonDetails>();
        foreach (var number in proposal.Matches.SelectMany(m => m.Episodes).Select(e => e.Season).Distinct())
        {
            if (await TryGetSeasonAsync(proposal.TmdbId, number, ct).ConfigureAwait(false) is { } season) seasons.Add(season);
        }

        var titleId = _titles.Upsert(details);
        foreach (var season in seasons.Where(s => !s.IsUnlisted)) _titles.UpsertEpisodes(titleId, season);

        var applied = new List<int>();
        foreach (var entry in proposal.Matches)
        {
            var file = entry.FileId == chosen.Id ? chosen : _files.Get(entry.FileId);
            if (file is null || file.Missing || (file.Id != chosen.Id && !IsWaiting(file))) continue;

            foreach (var season in seasons.Where(s => s.IsUnlisted)) _titles.StoreSeason(titleId, season, EpisodeResolver.AsNumbered(file.Parsed));

            var episodeIds = _titles.EpisodeIds(titleId, entry.Episodes.Select(e => (e.Season, e.Number)));
            _matches.SetUserMatch(file.Id, titleId, episodeIds, file.Id == chosen.Id && proposal.Remember ? RuleOf(chosen) : null, entry.Part);
            applied.Add(file.Id);
        }

        _titles.DeleteUnkeptProvisional();
        RaiseChanged();
        return applied;
    }

    private static bool IsNameless(MediaFileRow file) =>
        file.Parsed.Kind == MediaKind.Episode && string.IsNullOrWhiteSpace(file.Parsed.Title);

    // A show folder such as "TV" or "Downloads" can hold several shows: a neighbour belongs with the chosen file only
    // when its name gives no show, or the same show.
    private static bool SameShowName(MediaFileRow chosen, MediaFileRow neighbour) =>
        string.IsNullOrWhiteSpace(neighbour.Parsed.Title)
        || TitleNormalizer.Normalize(neighbour.Parsed.Title) == TitleNormalizer.Normalize(chosen.Parsed.Title);

    private static string DirectoryOf(string relPath)
    {
        var cut = relPath.LastIndexOfAny(['\\', '/']);
        return cut < 0 ? "" : relPath[..cut];
    }

    // "S01E03 · Pilot", "S01E03-E04".
    private static string EpisodeLabel(IReadOnlyList<EpisodeDetails> episodes)
    {
        var label = NumbersLabel([.. episodes.Select(e => (e.Season, e.Number))]);
        return episodes.Count == 1 && !string.IsNullOrWhiteSpace(episodes[0].Name) ? $"{label} \u00b7 {episodes[0].Name}" : label;
    }

    /// <summary>
    /// The numbers of a file's episodes, given in order: "S01E03", "S01E03-E05" for a run, "S09E03, E07" with a gap and
    /// "S08E50, S09E01" across seasons.
    /// </summary>
    internal static string NumbersLabel(IReadOnlyList<(int Season, int Number)> episodes)
    {
        var label = new StringBuilder();
        for (var i = 0; i < episodes.Count; i++)
        {
            // Of a run only the ends are written.
            if (Follows(i) && Follows(i + 1)) continue;

            var (season, number) = episodes[i];
            if (i > 0) label.Append(Follows(i) ? "-" : ", ");
            if (i == 0 || episodes[i - 1].Season != season) label.Append(CultureInfo.InvariantCulture, $"S{season:00}");
            label.Append(CultureInfo.InvariantCulture, $"E{number:00}");
        }

        return label.ToString();

        bool Follows(int i) => i > 0 && i < episodes.Count && episodes[i] == (episodes[i - 1].Season, episodes[i - 1].Number + 1);
    }

    private static string WhyNone(ParsedMedia parsed)
    {
        if (parsed.Episodes.Count == 0) return "No episode number in the name";

        var number = $"S{(parsed.Season ?? 1).ToString("00", CultureInfo.InvariantCulture)}E{parsed.Episodes[0].ToString("00", CultureInfo.InvariantCulture)}";
        return $"TMDB has no {number}";
    }

    public IReadOnlyList<int> ForgetMatch(int titleId)
    {
        var queued = _matches.ForgetMatches(titleId);
        if (queued.Count > 0) RaiseChanged();
        return queued;
    }

    public IReadOnlyList<int> ForgetFileMatches(IReadOnlyCollection<int> fileIds)
    {
        var queued = _matches.ForgetFileMatches(fileIds);
        if (queued.Count > 0) RaiseChanged();
        return queued;
    }

    public int? TitleOfFile(int fileId) => _matches.TitleOf(fileId);

    /// <summary>
    /// The episodes the file holds in the chosen show, found the way identification finds them (titles and
    /// numbers, the other seasons for a release numbered differently. See <see cref="EpisodeResolver.ResolveAsync"/>).
    /// When that cannot decide, the numbers parsed from the name are used as they are. A title that names no episode
    /// TMDB has links none, not the one at the number. The seasons returned for
    /// storing are the file's own, the specials and those its episodes are in, not every season looked through.
    /// </summary>
    private async Task<(EpisodeMatch Match, List<SeasonDetails> Seasons)> ResolveEpisodesAsync(
        MediaFileRow file, TitleDetails show, CancellationToken ct, Dictionary<int, SeasonDetails?>? known = null)
    {
        var parsed = file.Parsed;
        var fetched = new List<SeasonDetails>();
        if (parsed.Episodes.Count == 0 && parsed.EpisodeTitles.Count == 0) return (EpisodeMatch.None, fetched);

        async Task<SeasonDetails?> Season(int number)
        {
            // Files read one after another (a preview) ask TMDB for each season once.
            if (known is null || !known.TryGetValue(number, out var season))
            {
                season = await TryGetSeasonAsync(show.TmdbId, number, ct).ConfigureAwait(false);
                if (known is not null) known[number] = season;
            }

            if (season is not null) fetched.Add(season);
            return season;
        }

        var own = parsed.Season ?? 1;
        var context = ContextFor(file, show, ct);
        var resolved = await EpisodeResolver.ResolveAsync(parsed, Season, () => Task.FromResult(show.SeasonNumbers), context)
                           .ConfigureAwait(false)
                       ?? new EpisodeMatch(
                           fetched.FirstOrDefault(s => s.Season == own)?.Episodes
                               .Where(e => parsed.Episodes.Contains(e.Number)).OrderBy(e => e.Number).ToList()
                           ?? []);
        var keep = fetched.Where(s => s.Season == own || s.Season == 0 || resolved.Episodes.Any(e => e.Season == s.Season)).ToList();
        return (resolved, keep);
    }

    /// <summary>A season TMDB does not have is not an error: the file is matched without episodes.</summary>
    private async Task<SeasonDetails?> TryGetSeasonAsync(int tmdbId, int season, CancellationToken ct)
    {
        try
        {
            return await _provider.GetSeasonAsync(tmdbId, season, ct).ConfigureAwait(false);
        }
        catch (MetadataUnavailableException e) when (e.Reason == UnavailableReason.NotFound)
        {
            return null;
        }
    }

    // ---- Delete from disk ----

    public DeletePreview PreviewDelete(int titleId)
    {
        var snapshot = Snapshot();
        return snapshot.Titles.TryGetValue(titleId, out var title)
            ? Preview(titleId, snapshot.TitleName(title), FilesToDelete(snapshot, titleId))
            : new DeletePreview(titleId, "", []);
    }

    private DeletePreview Preview(int titleId, string name, IReadOnlyList<DeleteFile> files) =>
        new(titleId, name, files, _archive.After(files.Select(f => f.FileId).ToList(), ArchivesDeleted));

    /// <summary>
    /// With one title that has files, the preview is that title's own. With several, it names how many titles they are
    /// and belongs to none of them (<see cref="DeletePreview.TitleId"/> is 0).
    /// </summary>
    public DeletePreview PreviewDelete(IReadOnlyCollection<int> titleIds)
    {
        var snapshot = Snapshot();
        var found = titleIds.Distinct().Where(snapshot.Titles.ContainsKey)
            .Select(id => (Title: snapshot.Titles[id], Files: FilesToDelete(snapshot, id)))
            .Where(t => t.Files.Count > 0)
            .OrderBy(t => SortKey(snapshot.TitleName(t.Title)), StringComparer.Ordinal)
            .ToList();
        var files = found.SelectMany(t => t.Files).ToList();
        return found.Count == 1
            ? Preview(found[0].Title.Id, snapshot.TitleName(found[0].Title), files)
            : Preview(0, $"{found.Count} titles", files);
    }

    public DeletePreview PreviewDeleteFiles(IReadOnlyCollection<int> fileIds, string name)
    {
        var folders = _folders.All().ToDictionary(f => f.Id, f => f.Path);
        return Preview(0, name, [.. Reachable(fileIds).Select(_files.Get).OfType<MediaFileRow>().Where(f => !f.Missing)
            .Select(f => ToDelete(folders, f.Id, f.FolderId, f.RelPath, f.Size)).OfType<DeleteFile>()]);
    }

    private List<DeleteFile> FilesToDelete(LibrarySnapshot snapshot, int titleId)
    {
        var folders = snapshot.Folders.ToDictionary(f => f.Id, f => f.Path);
        return [.. snapshot.FilesByTitle[titleId].Where(f => !f.Missing).OrderBy(f => f.RelPath, StringComparer.OrdinalIgnoreCase)
            .Select(f => ToDelete(folders, f.Id, f.FolderId, f.RelPath, f.Size)).OfType<DeleteFile>()];
    }

    private DeleteFile? ToDelete(Dictionary<int, string> folders, int id, int folderId, string relPath, long knownSize)
    {
        if (InsideLibrary(folders, folderId, relPath) is not { } path) return null;

        var info = new FileInfo(path);
        var (size, lastWriteUtc) = info.Exists ? (info.Length, (DateTime?)info.LastWriteTimeUtc) : (knownSize, null);
        return new DeleteFile(id, path, size, _driveTypeOf(path) != DriveType.Fixed, lastWriteUtc);
    }

    /// <summary>
    /// The paths come from the database again, not from the preview, and a file that does not resolve to a place
    /// below one of the library folders is refused. A file that cannot be sent keeps its row. The rest are removed.
    /// </summary>
    public Task<DeleteResult> DeleteFromDiskAsync(DeletePreview preview) => Task.Run(() => DeleteFiles(preview));

    private DeleteResult DeleteFiles(DeletePreview preview)
    {
        var folders = _folders.All().ToDictionary(f => f.Id, f => f.Path);
        var deleted = new List<string>();
        var failed = new List<DeleteFailure>();
        var gone = new List<int>();

        foreach (var entry in preview.Files)
        {
            var file = _files.Get(entry.FileId);
            if (file is null)
            {
                failed.Add(new DeleteFailure(entry.Path, "The file is no longer in the library."));
                continue;
            }

            if (InsideLibrary(folders, file.FolderId, file.RelPath) is not { } path)
            {
                failed.Add(new DeleteFailure(entry.Path, "The file is not inside a library folder, so it was left alone."));
                continue;
            }

            if (!string.Equals(path, entry.Path, StringComparison.OrdinalIgnoreCase))
            {
                failed.Add(new DeleteFailure(entry.Path, "The file moved since you opened the dialog. Try again."));
                continue;
            }

            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    failed.Add(new DeleteFailure(path, "The file was not found on disk."));
                    continue;
                }

                if (info.Length != entry.Size || (entry.LastWriteUtc is { } expected && info.LastWriteTimeUtc != expected))
                {
                    failed.Add(new DeleteFailure(path, "The file changed since you opened the dialog. Try again."));
                    continue;
                }

                var result = _sendToRecycleBin(path);
                switch (result.Outcome)
                {
                    case RecycleOutcome.Recycled:
                        deleted.Add(path);
                        gone.Add(file.Id);
                        break;
                    case RecycleOutcome.Declined:
                        failed.Add(new DeleteFailure(path, "It can't go to the Recycle Bin.", Declined: true));
                        break;
                    default:
                        failed.Add(new DeleteFailure(path, result.Detail ?? "Windows couldn't move the file to the Recycle Bin."));
                        break;
                }
            }
            catch (Exception e)
            {
                failed.Add(new DeleteFailure(path, e.Message));
            }
        }

        if (gone.Count > 0) Settle(_archive.RemoveFiles(gone, ArchivesDeleted), ArchiveReason.FilesDeleted);
        return new DeleteResult(deleted, failed);
    }

    /// <summary>The file's full path, or null when it does not lie below its library folder (a ".." or rooted path).</summary>
    internal static string? InsideLibrary(Dictionary<int, string> folders, int folderId, string relPath)
    {
        if (!folders.TryGetValue(folderId, out var folder) || string.IsNullOrWhiteSpace(relPath) || Path.IsPathRooted(relPath)) return null;

        var full = Path.GetFullPath(Path.Combine(folder, relPath));
        var prefix = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && full.Length > prefix.Length ? full : null;
    }

    // ---- Helpers ----

    /// <summary>UNC paths have no drive letter. They and anything Windows cannot classify count as not fixed.</summary>
    private static DriveType DriveTypeOf(string path)
    {
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root)) return DriveType.Unknown;
        if (root.StartsWith(@"\\", StringComparison.Ordinal)) return DriveType.Network;

        try
        {
            return new DriveInfo(root).DriveType;
        }
        catch (ArgumentException)
        {
            return DriveType.Unknown;
        }
    }

    // A file the viewer can't reach is as good as unknown to them.
    private MediaFileRow RequireFile(int fileId) =>
        _files.Get(fileId) is { } file && _viewer.CanReach(file.FolderId)
            ? file
            : throw new ArgumentException($"There is no file with id {fileId}.", nameof(fileId));

    private void RaiseChanged() => _shared.Raise();

    /// <summary>
    /// Another viewer's copy reads the library part of the snapshot from the shared base when there is one (see
    /// <c>shareSnapshots</c>), which can be a few seconds behind a write nobody reported. The owner's own instance is the
    /// one edits and tests write around, so it reads the library part again after every write and keeps it until the next.
    /// </summary>
    internal LibrarySnapshot Snapshot() => _usesSharedBase
        ? LibrarySnapshot.Load(_db, _viewer, _shared.Base, today: Today)
        : LibrarySnapshot.Load(_db, _viewer, known: _current.Get(), today: Today);

    private DateOnly Today => DateOnly.FromDateTime(_time.GetUtcNow().UtcDateTime);

    /// <inheritdoc />
    public int FilesBehindLinks()
    {
        // Links are read from the disk and a base remembers the answer, so the owner reads one for this question alone.
        var snapshot = _usesSharedBase ? Snapshot() : LibrarySnapshot.Load(_db, _viewer, today: Today);
        var behindLinks = snapshot.Library.BehindLinks(new FolderLinks());
        return snapshot.Files.Count(f => !f.Hidden && behindLinks.Contains(f.Id));
    }

    public IReadOnlyList<ShowLooseFiles> ShowsWithLooseFiles()
    {
        var snapshot = Snapshot();
        return snapshot.Titles.Values
            .Where(t => t is { Kind: TitleKind.Show, TmdbId: not null } && snapshot.IsListed(t) && !snapshot.IsTitleHidden(t.Id))
            .Select(t => new ShowLooseFiles(
                t.Id, snapshot.TitleName(t), snapshot.FilesByTitle[t.Id].Count(f => f.Episodes.Count == 0 && !f.Missing && !f.Hidden)))
            .Where(s => s.Count > 0)
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Lets go of what the sharing server kept, for when it stops listening.</summary>
    public void ForgetSnapshot() => _shared.Base?.Invalidate();

    /// <summary>For <see cref="ViewerAccess"/>, so a check by id reads the same base the lists do.</summary>
    internal SharedLibraryBase? SharedBase => _shared.Base;

    /// <summary>What every viewer's copy of the library shares: the listeners and the count of changes that outdates a search index.</summary>
    private sealed class Shared(SharedLibraryBase? sharedBase, Func<bool> archivesDeleted)
    {
        private int _version;

        public SharedLibraryBase? Base { get; } = sharedBase;

        public event Action? Changed;

        public event Action? ContentChanged;

        public event Action<int>? ProgressChanged;

        public event Action<ArchiveMove>? TitlesMoved;

        public Func<bool> ArchivesDeleted { get; } = archivesDeleted;

        public void RaiseMoved(ArchiveMove move) => TitlesMoved?.Invoke(move);

        public int Version => Volatile.Read(ref _version);

        public void Raise()
        {
            // The base goes first: a search that reads the new version must not be handed the old base.
            Base?.Invalidate();
            Interlocked.Increment(ref _version);
            Changed?.Invoke();
            ContentChanged?.Invoke();
        }

        // The base holds no progress, so it stays, and a viewer's edit is nothing to this PC's pages: left to reload here,
        // one viewer's clicks would cost every other viewer a full read of the library.
        public void RaiseProgress(int userId)
        {
            if (userId == LibraryDatabase.OwnerId)
            {
                Interlocked.Increment(ref _version);
                Changed?.Invoke();
            }

            ProgressChanged?.Invoke(userId);
        }
    }

    private sealed record ScanInfo(IReadOnlyList<string> IgnoredFolders, bool Unavailable);
}

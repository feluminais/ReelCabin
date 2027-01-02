using Dapper;
using ReelCabin.Core.Identification;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Library;

/// <summary>A title with files on disk, and when it was last watched or played.</summary>
/// <param name="Watched">The latest play of a watched file. Null if none is.</param>
/// <param name="Played">The latest play of a watched or half-played file. Null if there is none.</param>
/// <param name="AllWatched">Every file of it on disk is watched.</param>
internal sealed record HeldTitle(int TitleId, DateTime? Watched, DateTime? Played, bool AllWatched);

public sealed partial class LocalLibrary
{
    /// <summary>A title's best fuzzy match must score at least this (see <see cref="TitleSimilarity"/>).</summary>
    private const double FuzzyThreshold = 0.6;

    private readonly object _indexGate = new();
    private SearchEntry[]? _searchIndex;
    private int _indexBuiltAt;
    private long _indexGeneration;

    // ---- Home rows and grids ----

    public IReadOnlyList<ContinueItem> ContinueWatching(int limit, TitleKind? kind = null)
    {
        if (limit <= 0) return [];

        var snapshot = Snapshot();
        var unread = UnreadFolders();
        var items = new List<ContinueItem>();
        foreach (var (titleId, title) in snapshot.Titles)
        {
            if ((kind is not null && title.Kind != kind) || !snapshot.IsListed(title) || snapshot.IsTitleHidden(titleId)) continue;
            if (ResumePoint(snapshot, title, snapshot.FilesByTitle[titleId]) is not { } point) continue;
            // Only ever looked at for a moment. The title page still resumes it.
            if (!point.IsNext && point.File.IsGlance) continue;
            // A show marked watched is done with until something of it is played after the mark.
            if (snapshot.MarkedShows.TryGetValue(titleId, out var markedAt) && point.LastPlayed <= markedAt) continue;
            if (snapshot.ContinueDismissed.TryGetValue(titleId, out var dismissedAt) && point.LastPlayed <= dismissedAt) continue;
            items.Add(ContinueItemOf(snapshot, title, point, unread));
        }

        return items.OrderByDescending(i => i.LastPlayed).ThenBy(i => i.TitleName, StringComparer.OrdinalIgnoreCase).Take(limit).ToList();
    }

    public IReadOnlyList<TitleCard> RecentlyAdded(int limit, TitleKind? kind = null)
    {
        if (limit <= 0) return [];

        var snapshot = Snapshot();
        return Cards(snapshot, includeHidden: false, kind)
            .Where(c => c.Kind != TitleKind.Show || snapshot.Titles[c.TitleId].TmdbId is not null)
            // A file that needs review is listed there, and one left without a match was seen there. One still waiting to
            // be looked up stays.
            .Where(c => !c.Offline || snapshot.FilesByTitle[c.TitleId].Any(f => f.Status != "review" && !f.PickedByHand))
            // Removed by the user. It returns when a file of the title is added later.
            .Where(c => !snapshot.RecentDismissed.TryGetValue(c.TitleId, out var dismissedAt) || c.DateAdded > dismissedAt)
            .OrderByDescending(c => c.DateAdded).ThenBy(c => SortKey(c.Name), StringComparer.Ordinal)
            .Take(limit).ToList();
    }

    public IReadOnlyList<UpcomingEpisode> Upcoming(DateOnly from, int limit)
    {
        if (limit <= 0) return [];

        var snapshot = Snapshot();
        var next = new Dictionary<int, (DateOnly Day, List<(int Season, int Number)> Episodes)>();
        foreach (var episode in _titles.EpisodesBetween(from, from.AddDays(UpcomingEpisode.Days)))
        {
            if (!snapshot.Titles.TryGetValue(episode.TitleId, out var title) || !snapshot.IsListed(title)) continue;
            if (IsEpisodeHidden(snapshot, episode.TitleId, episode.Id, episode.Season)) continue;
            if (snapshot.FilesByTitle[episode.TitleId].Any(f => f.Episodes.Any(e => e.EpisodeId == episode.Id))) continue;

            // They come by day, so the first day a show turns up with is its next one.
            if (!next.TryGetValue(episode.TitleId, out var first))
                next[episode.TitleId] = (episode.Day, [(episode.Season, episode.Number)]);
            else if (first.Day == episode.Day)
                first.Episodes.Add((episode.Season, episode.Number));
        }

        return Cards(snapshot, includeHidden: false, listed: title => next.ContainsKey(title.Id))
            .Select(card => new UpcomingEpisode(card, NumbersLabel(next[card.TitleId].Episodes), next[card.TitleId].Day))
            .OrderBy(u => u.AirDate).ThenBy(u => SortKey(u.Show.Name), StringComparer.Ordinal)
            .Take(limit).ToList();
    }

    public void DismissContinue(int titleId)
    {
        if (ContinueWatching(int.MaxValue).FirstOrDefault(i => i.TitleId == titleId) is not { } item) return;

        _progress.DismissContinue(_viewer.UserId, titleId, item.LastPlayed);
        NotifyProgressChanged();
    }

    public void RestoreContinue(int titleId)
    {
        _progress.RestoreContinue(_viewer.UserId, titleId);
        NotifyProgressChanged();
    }

    public void DismissRecent(int titleId)
    {
        var snapshot = Snapshot();
        if (Cards(snapshot, includeHidden: false).FirstOrDefault(c => c.TitleId == titleId) is not { } card) return;

        _progress.DismissRecent(_viewer.UserId, titleId, card.DateAdded);
        NotifyProgressChanged();
    }

    public void RestoreRecent(int titleId)
    {
        _progress.RestoreRecent(_viewer.UserId, titleId);
        NotifyProgressChanged();
    }

    public IReadOnlyList<TitleCard> Titles(TitleKind kind, TitleSort sort, bool includeHidden)
    {
        var snapshot = Snapshot();
        var cards = Cards(snapshot, includeHidden).Where(c => c.Kind == kind);
        if (sort != TitleSort.Custom) return Sorted(cards, sort).ToList();

        // Never placed first, newest first. Then the placed ones by place.
        var places = snapshot.Library.TitlePlaces;
        return Sorted(cards, TitleSort.DateAdded)
            .OrderBy(c => places.TryGetValue(c.TitleId, out var place) ? place : int.MinValue).ToList();
    }

    // ---- Watchlist ----

    /// <summary>The TMDB titles with at least one file on disk, for marking watchlist entries.</summary>
    internal Dictionary<(int TmdbId, TitleKind Kind), HeldTitle> HeldTitles()
    {
        var snapshot = Snapshot();
        var held = new Dictionary<(int, TitleKind), HeldTitle>();
        foreach (var (titleId, title) in snapshot.Titles)
        {
            if (title.TmdbId is not { } tmdbId) continue;
            var files = snapshot.FilesByTitle[titleId];
            if (files.All(f => f.Missing)) continue;

            held[(tmdbId, title.Kind)] = new HeldTitle(titleId,
                LastPlayedOf(files.Where(f => f.Watched)), LastPlayedOf(files.Where(f => f.WasPlayed)),
                files.Where(f => !f.Missing).All(f => f.Watched));
        }

        return held;
    }

    private static DateTime? LastPlayedOf(IEnumerable<FileEntry> files) => files.Max(f => (DateTime?)f.Progress!.LastPlayed);

    // ---- Collections ----

    public IReadOnlyList<CollectionView> Collections(bool includeHidden)
    {
        // A small query first: a library without collections isn't read whole to say so.
        var rows = _collections.All();
        if (rows.Count == 0) return [];

        var members = _collections.Members().ToLookup(m => m.CollectionId);
        var byHand = _collections.Matches().ToLookup(m => m.CollectionId);
        var snapshot = Snapshot();
        var cards = Sorted(Cards(snapshot, includeHidden && _viewer.SeesHidden, listed: _ => true), TitleSort.DateAdded).ToList();
        var subjects = rows.Any(c => c.Filter is not null) ? Listed(snapshot, cards) : [];

        return rows
            .OrderBy(c => c.Position).ThenBy(c => SortKey(c.Name), StringComparer.Ordinal).ThenBy(c => c.Id)
            .Select(c =>
            {
                // A title of the library or the Archive is its card, left out when this account can't see it. Any other
                // is named by its key, and shows where the caller knows it: the watchlist does.
                var places = new Dictionary<int, int>();
                var saved = new List<SavedRef>();
                foreach (var member in members[c.Id].OrderBy(m => m.Position))
                {
                    if (member.InLibrary || snapshot.Titles.ContainsKey(member.TitleId)) places[member.TitleId] = member.Position;
                    else if (member.Key is { } key) saved.Add(new SavedRef(key, member.Kind));
                }

                // A match that was dragged has its place among the ones above. The others go after them all.
                if (c.Filter is { } filter)
                {
                    var moved = byHand[c.Id].ToDictionary(m => m.TitleId);
                    foreach (var (titleId, subject) in subjects)
                    {
                        if (places.ContainsKey(titleId) || !filter.Matches(subject)) continue;

                        var match = moved.GetValueOrDefault(titleId);
                        if (match?.LeftOut != true) places[titleId] = match?.Position ?? int.MaxValue;
                    }
                }

                // The cards are newest first, and the sort keeps that order among equal places.
                var titles = cards.Where(card => places.ContainsKey(card.TitleId)).OrderBy(card => places[card.TitleId]).ToList();
                return new CollectionView(c.Id, c.Name, titles, saved)
                {
                    PosterPath = c.PosterPath, Look = c.Look, Revision = c.Revision, Filter = c.Filter,
                };
            })
            .ToList();
    }

    // What a collection's filter is asked about: the titles in the library, so neither the Archive's nor one that only a
    // collection keeps.
    private static List<(int TitleId, FilterSubject Subject)> Listed(LibrarySnapshot snapshot, IEnumerable<TitleCard> cards) =>
        cards.Where(card => snapshot.IsListed(snapshot.Titles[card.TitleId])).Select(card => (card.TitleId, FilterSubject.Of(card))).ToList();

    // The titles the collection's filter matches now, those taken out included. None without a filter.
    private HashSet<int> MatchesOf(int collectionId)
    {
        if (_collections.All().FirstOrDefault(c => c.Id == collectionId)?.Filter is not { } filter) return [];

        var snapshot = Snapshot();
        return Listed(snapshot, Cards(snapshot, _viewer.SeesHidden)).Where(t => filter.Matches(t.Subject)).Select(t => t.TitleId).ToHashSet();
    }

    private static IEnumerable<TitleCard> Sorted(IEnumerable<TitleCard> cards, TitleSort sort) => sort switch
    {
        TitleSort.Year => cards.OrderByDescending(c => c.Year ?? int.MinValue).ThenBy(c => SortKey(c.Name), StringComparer.Ordinal),
        TitleSort.DateAdded => cards.OrderByDescending(c => c.DateAdded).ThenBy(c => SortKey(c.Name), StringComparer.Ordinal),
        _ => cards.OrderBy(c => SortKey(c.Name), StringComparer.Ordinal),
    };

    // ---- Title page ----

    public TitleDetailsView? Title(int titleId)
    {
        var snapshot = Snapshot();
        if (!snapshot.Titles.TryGetValue(titleId, out var title)) return null;

        var files = snapshot.FilesByTitle[titleId];
        var unread = UnreadFolders();
        var filesByEpisode = new Dictionary<int, List<FileEntry>>();
        foreach (var file in files)
        {
            foreach (var episode in file.Episodes)
            {
                if (!filesByEpisode.TryGetValue(episode.EpisodeId, out var list)) filesByEpisode[episode.EpisodeId] = list = [];
                list.Add(file);
            }
        }

        var seasonNames = title.TmdbId is { } cachedShowId
            ? _cache?.GetTitle(CacheScope.Library, cachedShowId, TitleKind.Show)?.Details.SeasonNames
            : null;
        var last = LastPlayed(files);
        var seasons = new List<SeasonView>();
        foreach (var group in _titles.Episodes(titleId).GroupBy(e => e.Season))
        {
            // The owner's local page lists the whole regular run. Specials and shared views still need a file or watch history.
            var includeUnownedSeason = snapshot.SeesHidden && group.Key > 0;
            if (!includeUnownedSeason && !group.Any(e => filesByEpisode.ContainsKey(e.Id) || snapshot.WatchedEpisodes.Contains(e.Id))) continue;

            // An episode the viewer may not see is not listed, not even as an empty row with its name.
            var rows = group.Where(e => snapshot.SeesHidden || !snapshot.IsHidden(TargetKind.Episode, e.Id))
                .Select(e => EpisodeRowOf(snapshot, e, filesByEpisode.GetValueOrDefault(e.Id), last, unread)).ToList();
            var id = LibraryIds.Season(titleId, group.Key);
            var customName = seasonNames?.TryGetValue(group.Key, out var cachedName) == true
                ? cachedName
                : title.TmdbId is { } showTmdbId
                    ? _cache?.GetSeason(CacheScope.Library, showTmdbId, group.Key)?.Details.Name
                    : null;
            var fallbackName = SeasonDetails.FormatSeasonName(group.Key, customName);
            seasons.Add(new SeasonView(
                id, group.Key, snapshot.NameOverride(TargetKind.Season, id) ?? fallbackName,
                snapshot.IsHidden(TargetKind.Season, id), rows));
        }

        var loose = files.Where(f => f.Episodes.Count == 0).OrderBy(f => f.RelPath, StringComparer.OrdinalIgnoreCase)
            .Select(f => FileViewOf(snapshot, f, unread))
            .ToList();

        return new TitleDetailsView(
            title.Id, title.Kind, snapshot.TitleName(title), title.TmdbId, title.Year, title.EndYear, title.Overview,
            title.Rating, snapshot.PosterPath(title), title.TmdbId is null, snapshot.IsTitleHidden(titleId),
            files.Count > 0 && files.All(f => f.Missing),
            seasons, loose, UpdatedOf(title), title.TmdbRating, title.ImdbRating, title.RatingFrom,
            files.Any(f => f.PickedByHand), snapshot.MarkedShows.ContainsKey(titleId), CanRemove(files, unread),
            snapshot.MarkedShows.ContainsKey(titleId) || IsTitleWatched(snapshot, title, files), RuntimeOf(title, files),
            title.Facts, title.TmdbVotes, title.ImdbVotes, ArchiveOf(title, files, unread),
            snapshot.SeesHidden ? [.. snapshot.Library.ExtrasByTitle[titleId]] : null);
    }

    private static ArchiveState? ArchiveOf(TitleRow title, List<FileEntry> files, HashSet<int> unread) =>
        title.ArchivedAt is { } since ? new ArchiveState(since, files.Count > 0 && !CanRemove(files, unread)) : null;

    // A movie's length: the source's runtime, else its longest played file's, in whole minutes.
    private static int? RuntimeOf(TitleRow title, List<FileEntry> files)
    {
        if (title.Kind != TitleKind.Movie) return null;
        if (title.Facts?.RuntimeMin is { } listed and > 0) return listed;

        var seconds = files.Select(f => f.Progress?.DurationS ?? 0).DefaultIfEmpty().Max();
        return seconds >= 60 ? (int)Math.Round(seconds / 60) : null;
    }

    // When the title's data last came from the source: the cache's time, else when the library row itself was written.
    private DateTimeOffset? UpdatedOf(TitleRow title)
    {
        if (title.TmdbId is { } tmdbId && _cache?.GetTitle(CacheScope.Library, tmdbId, title.Kind) is { } cached) return cached.FetchedAt;

        // The snapshot's row does not carry the time, so it is read here.
        return _titles.Get(title.Id)?.FetchedAt is { } at ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) : null;
    }

    private static FileView FileViewOf(LibrarySnapshot snapshot, FileEntry f, HashSet<int> unread) => new(
        f.Id, snapshot.NameOverride(TargetKind.File, f.Id) ?? f.Name, f.RelPath, f.Hidden, f.Watched,
        f.Progress?.PositionS ?? 0, f.Progress?.DurationS ?? 0, f.Missing, CanRemove([f], unread), f.Part);

    /// <summary>
    /// One file stands for an episode held by several (<see cref="EpisodeCopies.Preferred"/>). An episode in parts with no
    /// whole file is stood for by the first part not watched yet (the first part once all are), and lists its parts.
    /// </summary>
    /// <param name="last">The title's file played last, whose version goes on.</param>
    private static EpisodeRow EpisodeRowOf(
        LibrarySnapshot snapshot, StoredEpisode episode, List<FileEntry>? held, FileEntry? last, HashSet<int> unread)
    {
        var name = snapshot.NameOverride(TargetKind.Episode, episode.Id)
                   ?? (string.IsNullOrWhiteSpace(episode.Name) ? $"Episode {episode.Number}" : episode.Name);
        var hidden = snapshot.IsHidden(TargetKind.Episode, episode.Id) || (held is { Count: > 0 } && held.All(f => f.Hidden));

        // Of two copies of a part, one stands for it, the same way.
        var parts = (held ?? []).Where(f => f.Part is not null).GroupBy(f => f.Part).OrderBy(g => g.Key)
            .Select(g => EpisodeCopies.Preferred(g, last)!).ToList();
        var whole = EpisodeCopies.Preferred((held ?? []).Where(f => f.Part is null), last);
        var file = whole ?? parts.FirstOrDefault(f => !f.Watched && !f.Missing) ?? parts.FirstOrDefault();
        var watched = snapshot.WatchedEpisodes.Contains(episode.Id);

        return new EpisodeRow(
            episode.Id, episode.Season, episode.Number, name, episode.AirDate, episode.RuntimeMin, hidden,
            file?.Id, watched, file?.Progress?.PositionS ?? 0, file?.Progress?.DurationS ?? 0,
            file?.Missing ?? false, held is not null && CanRemove(held, unread),
            [.. parts.Select(f => FileViewOf(snapshot, f, unread))]);
    }

    /// <summary>The folders the last scan found unavailable. Their missing files may only be on a drive that is not connected.</summary>
    private HashSet<int> UnreadFolders() => _scans.Where(s => s.Value.Unavailable).Select(s => s.Key).ToHashSet();

    /// <summary>"Remove from library" applies: every one of the files is missing, and none from a folder that could not be read.</summary>
    private static bool CanRemove(List<FileEntry> files, HashSet<int> unread) =>
        files.Count > 0 && files.All(f => f.Missing && !unread.Contains(f.FolderId));

    public IReadOnlyList<TitleCard> SimilarTo(int titleId, int limit)
    {
        if (limit <= 0) return [];

        var snapshot = Snapshot();
        if (!snapshot.Titles.TryGetValue(titleId, out var title)) return [];

        var listed = snapshot.Titles.Values.Where(t => snapshot.IsListed(t) && !snapshot.IsTitleHidden(t.Id));
        var similar = SimilarTitles.To(title, listed, limit);
        // A card costs more than a comparison, so only the titles found get one.
        var found = similar.ToHashSet();
        var cards = Cards(snapshot, includeHidden: false, listed: t => found.Contains(t.Id)).ToDictionary(c => c.TitleId);
        return [.. similar.Select(id => cards[id])];
    }

    // ---- Needs review and folders ----

    /// <summary>
    /// One COUNT query: a file is left out when it is missing from disk, when it or its folder is hidden, when its
    /// folder is disabled (the same rules as the snapshot), or when it lies in a folder the viewer may not reach.
    /// </summary>
    public int NeedsReviewCount()
    {
        using var connection = _db.Open();
        return connection.ExecuteScalar<int>(
            """
            SELECT COUNT(*) FROM files f
            WHERE f.status = 'review'
              AND f.missing = 0
              AND (@all OR f.folder_id IN @allowed)
              AND NOT EXISTS (SELECT 1 FROM folders d WHERE d.id = f.folder_id AND d.enabled = 0)
              AND NOT EXISTS (SELECT 1 FROM file_overrides o WHERE o.file_id = f.id AND o.hidden = 1)
              AND NOT EXISTS (SELECT 1 FROM folder_overrides o WHERE o.folder_id = f.folder_id AND o.hidden = 1)
            """,
            new { all = _viewer.AllowedFolderIds is null, allowed = _viewer.AllowedFolderIds ?? new HashSet<int>() });
    }

    public IReadOnlyList<ReviewItem> NeedsReview()
    {
        var snapshot = Snapshot();
        var visible = snapshot.Files.Where(f => f.Status == "review" && !f.Hidden && !f.Missing).ToDictionary(f => f.Id);
        if (visible.Count == 0) return [];

        Dictionary<int, List<ReviewCandidate>> candidates;
        using (var connection = _db.Open())
        {
            candidates = connection.Query<CandidateDto>(
                    "SELECT file_id AS FileId, tmdb_id AS TmdbId, kind, name, year FROM review_candidates ORDER BY file_id, score DESC")
                .GroupBy(c => (int)c.FileId)
                .ToDictionary(
                    g => g.Key,
                    g => g.Select(c => new ReviewCandidate(
                        (int)c.TmdbId, c.Kind == "show" ? TitleKind.Show : TitleKind.Movie, c.Name, (int?)c.Year)).ToList());
        }

        var folders = snapshot.Folders.ToDictionary(f => f.Id, f => f.Path);
        return _files.ByStatus("review")
            .Where(f => visible.ContainsKey(f.Id))
            .OrderBy(f => f.RelPath, StringComparer.OrdinalIgnoreCase)
            .Select(f => new ReviewItem(
                f.Id, Path.GetFileName(f.RelPath), f.RelPath, f.Parsed.Title, f.Parsed.Year, f.Parsed.Kind, f.Parsed.Season,
                f.Parsed.Episodes, f.Missing, candidates.GetValueOrDefault(f.Id) ?? [], f.Parsed.ShowFolder, visible[f.Id].TitleId,
                visible[f.Id].TitleId is { } id && snapshot.Titles.GetValueOrDefault(id) is { Kind: TitleKind.Show, TmdbId: not null } show
                    ? show.Name : null)
            {
                Directory = Path.GetDirectoryName(Path.Combine(folders[f.FolderId], f.RelPath)) ?? "",
            })
            .ToList();
    }

    public IReadOnlyList<FolderRow> Folders()
    {
        var snapshot = Snapshot();
        var counts = snapshot.FileCountByFolder;
        var aside = _files.NotMedia();
        var notMedia = aside.Where(f => !f.IsInMarkedFolder)
            .ToLookup(f => f.FolderId, f => new NotMediaFile(f.Id, f.RelPath, f.IsExtra, f.IsFromCamera, f.IsOther));
        var inMarked = aside.Where(f => f.IsInMarkedFolder).ToLookup(f => f.FolderId, f => f.RelPath);
        var marks = _aside.Marks().ToLookup(m => m.FolderId);
        return snapshot.Folders.Select(folder =>
        {
            var scan = _scans.GetValueOrDefault(folder.Id);
            var (shows, movies) = snapshot.TitleCountByFolder.GetValueOrDefault(folder.Id);
            return new FolderRow(
                folder.Id, folder.Path, folder.Enabled, snapshot.IsHidden(TargetKind.Folder, folder.Id),
                (scan?.Unavailable ?? false) || !Directory.Exists(folder.Path), counts.GetValueOrDefault(folder.Id),
                scan?.IgnoredFolders ?? [], shows, movies, notMedia[folder.Id].ToList(), Marked(marks[folder.Id].ToList(), inMarked[folder.Id]));
        }).ToList();
    }

    // A file counts for the mark nearest to it, as it does for a scan.
    private static List<MarkedFolder> Marked(List<FolderMark> marks, IEnumerable<string> files)
    {
        var counts = files.CountBy(path => FolderMarks.For(marks, path)?.RelPath ?? "", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(StringComparer.OrdinalIgnoreCase);
        return marks.ConvertAll(m => new MarkedFolder(m.RelPath, m.Contents, counts.GetValueOrDefault(m.RelPath)));
    }

    // ---- Next episode ----

    public int? NextEpisodeFileId(int titleId)
    {
        var snapshot = Snapshot();
        if (!snapshot.Titles.TryGetValue(titleId, out var title)) return null;

        return NextToPlay(snapshot, title, snapshot.FilesByTitle[titleId])?.Id;
    }

    /// <summary>
    /// The file of the episode after this file's in the show's play order, watched or not, passing over hidden files.
    /// Of several copies of that episode, one on disk wins, then the one most like this file. When every copy is missing, a
    /// missing one is the answer as it is, so a caller that can't play it stops there. Null after the last episode, for a
    /// film, and for a file this viewer can't reach.
    /// </summary>
    public int? NextEpisodeFileAfter(int fileId)
    {
        var snapshot = Snapshot();
        if (!snapshot.FilesById.TryGetValue(fileId, out var file) || file.TitleId is not { } titleId) return null;
        if (!snapshot.Titles.TryGetValue(titleId, out var title) || title.Kind != TitleKind.Show) return null;

        return EpisodeCopies.MostLike(FirstInPlayOrder(snapshot.FilesByTitle[titleId].Where(f => !f.Hidden && ComesAfter(f, file, []))), file)?.Id;
    }

    private static FileEntry? NextToPlay(LibrarySnapshot snapshot, TitleRow title, List<FileEntry> all)
    {
        if (ResumePoint(snapshot, title, all) is { File.Missing: false } point) return point.File;

        // Nothing started, or what was started leads nowhere: the first episode not watched yet, else the first
        // one again. Specials only count when the title has nothing else.
        var playable = all.Where(f => !f.Hidden && !f.Missing).ToList();
        var regular = playable.Where(f => !f.OnlySpecials).ToList();
        if (regular.Count == 0) regular = playable;
        var last = LastPlayed(all);
        return EpisodeCopies.Preferred(FirstInPlayOrder(regular.Where(f => !IsWatched(f, snapshot.WatchedEpisodes))), last)
               ?? EpisodeCopies.Preferred(FirstInPlayOrder(regular), last);
    }

    private static CardState StateOf(LibrarySnapshot snapshot, TitleRow title, FileEntry? next, bool resumes, HashSet<int> unread)
    {
        var files = snapshot.FilesByTitle[title.Id];
        var movieWatched = title.Kind == TitleKind.Movie && snapshot.WatchedMovies.Contains(title.Id);
        return new CardState(
            next is not null, resumes,
            movieWatched || (files.Count > 0
                ? files.Any(f => f.Watched)
                : VisibleAired(snapshot, title.Id).Any(e => snapshot.WatchedEpisodes.Contains(e.Id))),
            movieWatched || (files.Count > 0 && files.All(f => f.Watched)),
            files.Any(f => !f.Missing),
            snapshot.IsHidden(TargetKind.Title, title.Id), snapshot.MarkedShows.ContainsKey(title.Id),
            files.Any(f => snapshot.IsHidden(TargetKind.File, f.Id)), CanRemove(files, unread));
    }

    private readonly record struct Resume(FileEntry File, bool IsNext, DateTime LastPlayed);

    /// <summary>
    /// Where the user would pick up. Looks at the file played last: left half-way, it is the answer. Finished, a
    /// show moves on to the next episode that has a file and is not watched. A movie that was finished has none.
    /// A file opened for a moment (<see cref="FileEntry.IsGlance"/>) counts only when nothing was played for longer.
    /// </summary>
    private static Resume? ResumePoint(LibrarySnapshot snapshot, TitleRow title, List<FileEntry> allFiles)
    {
        var files = allFiles.Where(f => !f.Hidden).ToList();
        if (LastPlayed(files) is not { } played) return null;
        if (played.InProgress) return new Resume(played, false, played.Progress!.LastPlayed);
        if (title.Kind != TitleKind.Show) return null;

        return NextAfter(files, snapshot.WatchedEpisodes, played) is { } next
            ? new Resume(next, true, played.Progress!.LastPlayed)
            : null;
    }

    /// <summary>The file played last that is not hidden. One opened for a moment counts only without any other.</summary>
    private static FileEntry? LastPlayed(List<FileEntry> files) =>
        files.Where(f => f.WasPlayed && !f.Hidden)
            .OrderBy(f => f.IsGlance).ThenByDescending(f => f.Progress!.LastPlayed).ThenBy(f => f.Id).FirstOrDefault();

    /// <summary>The first file after the last episode of <paramref name="played"/> that is present and not watched.</summary>
    private static FileEntry? NextAfter(List<FileEntry> files, HashSet<int> watchedEpisodes, FileEntry played) =>
        EpisodeCopies.Preferred(FirstInPlayOrder(files.Where(candidate =>
            !candidate.Missing && !candidate.Hidden && !IsWatched(candidate, watchedEpisodes) && ComesAfter(candidate, played, watchedEpisodes))), played);

    /// <param name="passedOver">Episodes that don't count toward <paramref name="candidate"/> coming after.</param>
    private static bool ComesAfter(FileEntry candidate, FileEntry played, HashSet<int> passedOver)
    {
        if (candidate == played) return false;

        // Files nobody placed in an episode follow the order of their names.
        if (played.Episodes.Count == 0)
            return candidate.Episodes.Count == 0 && string.Compare(candidate.RelPath, played.RelPath, StringComparison.OrdinalIgnoreCase) > 0;

        // Specials are not "next" after a regular episode.
        if (candidate.OnlySpecials && !played.OnlySpecials) return false;

        // The later parts of the episode the played file is a part of.
        if (candidate.Part is { } part && played.Part is { } at && candidate.Episodes[0].EpisodeId == played.Episodes[0].EpisodeId)
            return part > at;
        return candidate.Episodes.Any(e => e.Key > played.LastKey && !passedOver.Contains(e.EpisodeId));
    }

    /// <summary>By episode, an episode's parts in their order.</summary>
    private static IEnumerable<FileEntry> InPlayOrder(IEnumerable<FileEntry> files) =>
        files.OrderBy(f => f.FirstKey).ThenBy(f => f.Part ?? 0).ThenBy(f => f.RelPath, StringComparer.OrdinalIgnoreCase);

    /// <summary>The first file by episode, with the other copies of that episode. A file nobody placed in one has no copies.</summary>
    private static IEnumerable<FileEntry> FirstInPlayOrder(IEnumerable<FileEntry> files)
    {
        var all = files.ToList();
        return InPlayOrder(all).FirstOrDefault() switch
        {
            null => [],
            { Episodes.Count: 0 } loose => [loose],
            var first => all.Where(f => f.FirstKey == first.FirstKey && f.SamePartAs(first)),
        };
    }

    /// <summary>
    /// The file was played to the end, or every episode it holds is watched (on any copy, with or without a file
    /// now). A part counts by its own play, since its episode is watched only once every part is.
    /// </summary>
    private static bool IsWatched(FileEntry file, HashSet<int> watchedEpisodes) =>
        file.Watched || (file.Episodes.Count > 0 && file.Episodes.All(e => watchedEpisodes.Contains(e.EpisodeId)));

    private static ContinueItem ContinueItemOf(LibrarySnapshot snapshot, TitleRow title, Resume point, HashSet<int> unread)
    {
        var file = point.File;
        var episodes = file.Episodes.OrderBy(e => e.Key).ToList();
        string? episodeName = episodes.Count > 0
            ? string.Join(" & ", episodes.Select(e => EpisodeName(snapshot, e)))
            : title.Kind == TitleKind.Show ? snapshot.NameOverride(TargetKind.File, file.Id) ?? file.Name : null;

        // The card plays the file it shows, so that file decides whether it plays and resumes.
        return new ContinueItem(
            title.Id, file.Id, title.Kind, snapshot.TitleName(title), EpisodeLabel(episodes), episodeName, snapshot.PosterPath(title),
            point.IsNext ? 0 : file.Progress?.PositionS ?? 0, file.Progress?.DurationS ?? 0, point.IsNext, file.Missing,
            point.LastPlayed, StateOf(snapshot, title, file.Missing ? null : file, file.InProgress, unread), title.Rating, title.RatingFrom,
            title.TmdbRating, title.ImdbRating, title.Facts?.EpisodeCount, title.TmdbVotes, title.ImdbVotes)
        {
            TmdbId = title.TmdbId,
            Year = title.Year,
        };
    }

    private static string EpisodeName(LibrarySnapshot snapshot, EpisodeRef episode) =>
        snapshot.NameOverride(TargetKind.Episode, episode.EpisodeId)
        ?? (string.IsNullOrWhiteSpace(episode.Name) ? $"Episode {episode.Number}" : episode.Name);

    internal static string? EpisodeLabel(List<EpisodeRef> episodes) =>
        episodes.Count == 0 ? null : NumbersLabel([.. episodes.Select(e => (e.Season, e.Number))]);

    // ---- Cards ----

    /// <param name="listed">Which titles get a card. Those in the library when left out.</param>
    private IEnumerable<TitleCard> Cards(
        LibrarySnapshot snapshot, bool includeHidden, TitleKind? kind = null, Func<TitleRow, bool>? listed = null)
    {
        listed ??= snapshot.IsListed;
        var unread = UnreadFolders();
        foreach (var (titleId, title) in snapshot.Titles)
        {
            if ((kind is not null && title.Kind != kind) || !listed(title)) continue;
            var files = snapshot.FilesByTitle[titleId];
            var hidden = snapshot.IsTitleHidden(titleId);
            if (hidden && !includeHidden) continue;

            var next = NextToPlay(snapshot, title, files);
            yield return new TitleCard(
                titleId, title.Kind, snapshot.TitleName(title), title.Year, title.EndYear, snapshot.PosterPath(title), title.Rating,
                title.TmdbId is null, hidden, files.Count > 0 && files.All(f => f.Missing),
                files.Count > 0 ? files.Max(f => f.FirstSeen) : title.ArchivedAt ?? DateTime.MinValue, title.Facts,
                snapshot.MarkedShows.ContainsKey(titleId) || IsTitleWatched(snapshot, title, files),
                title.TmdbId, StateOf(snapshot, title, next, next is { InProgress: true }, unread),
                title.RatingFrom, title.TmdbRating, title.ImdbRating, title.TmdbVotes, title.ImdbVotes,
                title.TmdbId is null && files.Count > 0 && files.All(f => f.PickedByHand), ArchiveOf(title, files, unread),
                files.Count == 0);
        }
    }

    /// <summary>
    /// A movie by its mark. A show when every regular episode that has aired, and is not hidden itself or by its
    /// season, is watched. A show with none such stored (one known only by its files, or one whose air dates are
    /// unknown) when every file of it is.
    /// </summary>
    private static bool IsTitleWatched(LibrarySnapshot snapshot, TitleRow title, List<FileEntry> files)
    {
        if (title.Kind == TitleKind.Movie) return snapshot.WatchedMovies.Contains(title.Id);

        var aired = VisibleAired(snapshot, title.Id);
        return aired.Count > 0
            ? aired.All(e => snapshot.WatchedEpisodes.Contains(e.Id))
            : files.Count > 0 && files.All(f => IsWatched(f, snapshot.WatchedEpisodes));
    }

    // The show's regular episodes that have aired and are not hidden.
    private static List<(int Id, int Season)> VisibleAired(LibrarySnapshot snapshot, int titleId) =>
        snapshot.AiredEpisodes.GetValueOrDefault(titleId)?.Where(e => !IsEpisodeHidden(snapshot, titleId, e.Id, e.Season)).ToList() ?? [];

    // Hidden itself, or by its season.
    private static bool IsEpisodeHidden(LibrarySnapshot snapshot, int titleId, int episodeId, int season) =>
        snapshot.IsHidden(TargetKind.Episode, episodeId)
        || (LibraryIds.TrySeason(titleId, season) is { } seasonId && snapshot.IsHidden(TargetKind.Season, seasonId));

    /// <summary>Sorts "The Sopranos" under S, like the search does.</summary>
    private static string SortKey(string name) => TitleNormalizer.Normalize(name);

    // ---- Local search ----

    /// <summary>
    /// A match is, best first: the whole name, the start of the name, a piece of the name, or every typed word
    /// starting some word of the name. Only when nothing matches that way does a typo-tolerant comparison run, so the
    /// common search never pays for it. The visible titles are kept in memory until something changes.
    /// </summary>
    public IReadOnlyList<TitleCard> SearchLocal(string query, int limit) => Search(query, limit, archived: false);

    private IReadOnlyList<TitleCard> Search(string query, int limit, bool archived)
    {
        var normalized = TitleNormalizer.Normalize(query ?? "");
        if (normalized.Length == 0 || limit <= 0) return [];

        var index = SearchIndex().Where(e => e.Card.Archive is not null == archived);
        var typed = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        var hits = new List<(int Rank, double Score, SearchEntry Entry)>();
        foreach (var entry in index)
        {
            var rank = entry.Keys.Min(key => Rank(normalized, typed, key));
            if (rank != NoMatch) hits.Add((rank, 1.0, entry));
        }

        if (hits.Count == 0)
        {
            var typedLetters = Letters(normalized);
            foreach (var entry in index)
            {
                var score = 0.0;
                for (var i = 0; i < entry.Keys.Length; i++)
                {
                    if (CanReachThreshold(normalized, typedLetters, entry.Keys[i], entry.Letters[i]))
                        score = Math.Max(score, TitleSimilarity.ScoreNormalized(normalized, entry.Keys[i], numbersMustAgree: false));
                }

                if (score >= FuzzyThreshold) hits.Add((NoMatch, score, entry));
            }
        }

        return hits.OrderBy(h => h.Rank).ThenByDescending(h => h.Score).ThenBy(h => h.Entry.Keys[0], StringComparer.Ordinal)
            .Take(limit).Select(h => h.Entry.Card).ToList();
    }

    private const int NoMatch = int.MaxValue;

    private static int Rank(string query, string[] typed, string key)
    {
        if (key == query) return 0;
        if (key.StartsWith(query, StringComparison.Ordinal)) return 1;
        if (key.Contains(query, StringComparison.Ordinal)) return 2;

        var words = key.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return typed.All(t => words.Any(w => w.StartsWith(t, StringComparison.Ordinal))) ? 3 : NoMatch;
    }

    /// <param name="Keys">Normalized names to match against: the display name first, then the TMDB name when it differs.</param>
    /// <param name="Letters">Per key, how often each letter bucket occurs (see <see cref="Letters"/>).</param>
    private sealed record SearchEntry(TitleCard Card, string[] Keys, int[][] Letters);

    private const int LetterBuckets = 64;

    private static int[] Letters(string text)
    {
        var counts = new int[LetterBuckets];
        foreach (var ch in text) counts[ch % LetterBuckets]++;
        return counts;
    }

    /// <summary>
    /// A cheap test that never rejects a title <see cref="TitleSimilarity"/> would accept. The score is
    /// TitleSortShare * sortRatio + TitleSetShare * setRatio with both ratios at most 1, so reaching the threshold
    /// needs a sortRatio of (threshold - TitleSetShare) / TitleSortShare. The sortRatio is 1 - edits / longer, and
    /// edits are at least longer - (letters the two have in common), so the letters in common must be that share of
    /// the longer text. Letters are counted in 64 buckets, which can only add to the overlap.
    /// </summary>
    private static bool CanReachThreshold(string typed, int[] typedLetters, string key, int[] keyLetters)
    {
        var longer = Math.Max(typed.Length, key.Length);
        var common = 0;
        for (var i = 0; i < LetterBuckets; i++) common += Math.Min(typedLetters[i], keyLetters[i]);

        const double neededSortRatio = (FuzzyThreshold - ScoringWeights.TitleSetShare) / ScoringWeights.TitleSortShare;
        return common >= neededSortRatio * longer;
    }

    private SearchEntry[] SearchIndex()
    {
        int version;
        lock (_indexGate)
        {
            // Built from a shared base, it goes with that base: a write nobody reported shows up within the same bound.
            if (_searchIndex is { } cached && _indexBuiltAt == _shared.Version
                && (_indexGeneration == 0 || _shared.Base?.IsCurrent(_indexGeneration) == true)) return cached;
            version = _shared.Version;
        }

        var snapshot = Snapshot();
        var built = Cards(snapshot, includeHidden: false, listed: t => snapshot.IsListed(t) || t.ArchivedAt is not null)
            .Select(card =>
            {
                var tmdbName = snapshot.Titles[card.TitleId].Name;
                string[] keys = [SortKey(card.Name), SortKey(tmdbName)];
                if (keys[0] == keys[1]) keys = [keys[0]];
                return new SearchEntry(card, keys, keys.Select(Letters).ToArray());
            })
            .ToArray();

        // A change that landed while the list was being built leaves it stale. The next search builds it again.
        lock (_indexGate)
        {
            if (version == _shared.Version)
            {
                _searchIndex = built;
                _indexBuiltAt = version;
                _indexGeneration = _usesSharedBase ? snapshot.Library.Generation : 0;
            }
        }

        return built;
    }

    private sealed class CandidateDto
    {
        public long FileId { get; set; }
        public long TmdbId { get; set; }
        public string Kind { get; set; } = "";
        public string Name { get; set; } = "";
        public long? Year { get; set; }
    }
}

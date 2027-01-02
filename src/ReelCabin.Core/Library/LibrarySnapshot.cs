using System.Globalization;
using Dapper;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Library;

/// <param name="Part">The file is this part of the episode. Null when it holds the episode whole.</param>
internal readonly record struct EpisodeRef(int EpisodeId, int Season, int Number, string? Name, int? Part = null)
{
    /// <summary>Orders episodes by season and number, with specials (season 0) after the regular seasons.</summary>
    public long Key => EpisodeKey(Season, Number);

    public static long EpisodeKey(int season, int number) => (season == 0 ? 1_000L : season) * 100_000L + number;
}

internal sealed class FileEntry
{
    public required int Id { get; init; }
    public required int FolderId { get; init; }
    public required string RelPath { get; init; }
    public required long Size { get; init; }
    public required DateTime FirstSeen { get; init; }
    public required bool Missing { get; init; }
    public int? TitleId { get; init; }

    /// <summary>Waits in Needs review (<see cref="FileStore.Waits"/>).</summary>
    public bool Waits { get; init; }

    /// <summary>The title was picked in "Fix match", for this file or by the rule such a pick left for its show folder.</summary>
    public bool PickedByHand { get; init; }

    public Progress? Progress { get; set; }

    public List<EpisodeRef> Episodes { get; } = [];

    /// <summary>The file itself or its folder is hidden.</summary>
    public bool Hidden { get; set; }

    public bool Watched => Progress is { Watched: true };

    /// <summary>Played, not finished, and past the first second (a row left by a player that opened and closed at once is not).</summary>
    public bool InProgress => Progress is { Watched: false, PositionS: > LibrarySnapshot.MinProgressSeconds };

    public bool WasPlayed => InProgress || Watched;

    /// <summary>
    /// Opened and left again with little of it seen: under three minutes, and under a twentieth of a file whose length is
    /// known. Its position is kept.
    /// </summary>
    public bool IsGlance => InProgress && Progress!.PositionS < (Progress.DurationS > 0
        ? Math.Min(LibrarySnapshot.GlanceSeconds, Progress.DurationS * LibrarySnapshot.GlanceShare)
        : LibrarySnapshot.GlanceSeconds);

    public string Name => Path.GetFileNameWithoutExtension(RelPath);

    public long FirstKey => Episodes.Count == 0 ? long.MaxValue : Episodes.Min(e => e.Key);

    public long LastKey => Episodes.Count == 0 ? long.MaxValue : Episodes.Max(e => e.Key);

    public bool OnlySpecials => Episodes.Count > 0 && Episodes.All(e => e.Season == 0);

    /// <summary>The file is this part of its one episode. Null for a file that holds its episodes whole.</summary>
    public int? Part => Episodes is [{ Part: { } part }] ? part : null;

    /// <summary>The same part of the same episode as <paramref name="other"/>, or both hold their episodes whole.</summary>
    public bool SamePartAs(FileEntry other) =>
        Part == other.Part && (Part is null || Episodes[0].EpisodeId == other.Episodes[0].EpisodeId);

    /// <summary>The same file for another reader: episodes and hide kept, no progress, so one viewer's can't reach another's.</summary>
    public FileEntry CopyWithoutProgress()
    {
        var copy = new FileEntry
        {
            Id = Id, FolderId = FolderId, RelPath = RelPath, Size = Size, FirstSeen = FirstSeen,
            Missing = Missing, Waits = Waits, TitleId = TitleId, PickedByHand = PickedByHand, Hidden = Hidden,
        };
        copy.Episodes.AddRange(Episodes);
        return copy;
    }
}

/// <summary>What the Folders page counts of a folder.</summary>
/// <param name="Files">Its files, without those that wait.</param>
/// <param name="Shows">The shows those files belong to.</param>
/// <param name="Movies">The movies those files belong to.</param>
/// <param name="Waiting">Its files that wait in Needs review and are on disk.</param>
internal readonly record struct FolderCounts(int Files, int Shows, int Movies, int Waiting);

/// <summary>
/// The library as it is at one moment: folders, files with their progress and episodes, titles and overrides,
/// read in a handful of queries (never one per row) and shared by the query methods.
/// </summary>
internal sealed class LibrarySnapshot
{
    internal const double MinProgressSeconds = 1.0;
    internal const double GlanceSeconds = 180;
    internal const double GlanceShare = 0.05;

    private readonly Dictionary<(TargetKind Kind, int Id), OverrideRow> _overrides;

    private LibrarySnapshot(
        LibraryBase library,
        IReadOnlyList<LibraryFolder> folders,
        List<FileEntry> files,
        Dictionary<int, FolderCounts> countsByFolder,
        Dictionary<int, TitleRow> titles,
        Dictionary<(TargetKind, int), OverrideRow> overrides,
        Dictionary<int, DateTime> recentDismissed,
        Dictionary<int, DateTime> continueDismissed,
        Dictionary<int, DateTime> markedShows,
        HashSet<int> watchedEpisodes,
        HashSet<int> watchedMovies,
        Dictionary<int, List<(int Id, int Season)>> airedEpisodes,
        HashSet<int> collected,
        bool seesHidden)
    {
        Library = library;
        SeesHidden = seesHidden;
        RecentDismissed = recentDismissed;
        ContinueDismissed = continueDismissed;
        MarkedShows = markedShows;
        WatchedEpisodes = watchedEpisodes;
        WatchedMovies = watchedMovies;
        AiredEpisodes = airedEpisodes;
        Folders = folders;
        Waiting = files.Where(f => f.Waits).ToList();
        Files = files.Where(f => !f.Waits).ToList();
        CountsByFolder = countsByFolder;
        _overrides = overrides;
        FilesById = Files.ToDictionary(f => f.Id);

        var byTitle = new Dictionary<int, List<FileEntry>>();
        foreach (var file in Files)
        {
            if (file.TitleId is not { } titleId || !titles.ContainsKey(titleId)) continue;
            if (!byTitle.TryGetValue(titleId, out var list)) byTitle[titleId] = list = [];
            list.Add(file);
        }

        if (seesHidden)
        {
            // A title that is only the name of files that wait has nothing to show until they are reviewed.
            var namesOfWaiting = Waiting.Select(f => f.TitleId).OfType<int>()
                .Where(id => titles.GetValueOrDefault(id) is { TmdbId: null }).ToHashSet();
            foreach (var title in titles.Values.Where(t => t.ArchivedAt is not null || (collected.Contains(t.Id) && !namesOfWaiting.Contains(t.Id))))
                byTitle.TryAdd(title.Id, []);
        }

        FilesByTitle = byTitle;
        Titles = titles.Where(t => byTitle.ContainsKey(t.Key)).ToDictionary(t => t.Key, t => t.Value);
    }

    /// <summary>The base this snapshot was built from, so a cache made from it can tell when that base is gone.</summary>
    public LibraryBase Library { get; }

    /// <summary>False for a viewer who may not see hidden items: the files a hide covers are not in this snapshot at all.</summary>
    public bool SeesHidden { get; }

    public IReadOnlyList<LibraryFolder> Folders { get; }

    /// <summary>
    /// Every file that is media (not marked "not a movie or show"), linked to a title or not, in the folders that are
    /// switched on and the viewer may reach. A disabled folder's files are not here, so none of the queries see them. Progress and edits stay
    /// in the database and everything is back when the folder is enabled. The files that wait are in <see cref="Waiting"/>.
    /// </summary>
    public List<FileEntry> Files { get; }

    /// <summary>
    /// The files that wait in Needs review, in the same folders. They are on no title here, so no list shows them and no
    /// viewer reaches them until they are reviewed.
    /// </summary>
    public List<FileEntry> Waiting { get; }

    /// <summary>What each folder holds, disabled folders included (the Folders page still counts them).</summary>
    public Dictionary<int, FolderCounts> CountsByFolder { get; }

    public Dictionary<int, FileEntry> FilesById { get; }

    /// <summary>
    /// The titles that have a file among <see cref="Files"/>. For the owner at this PC also those with none that the
    /// Archive or a collection keeps.
    /// The library lists only the ones <see cref="IsListed"/> says.
    /// </summary>
    public Dictionary<int, TitleRow> Titles { get; }

    /// <summary>The files of each of <see cref="Titles"/>. Empty for a title with none.</summary>
    public Dictionary<int, List<FileEntry>> FilesByTitle { get; }

    /// <summary>The title is in the library: it has a file and is not archived.</summary>
    public bool IsListed(TitleRow title) => title.ArchivedAt is null && FilesByTitle[title.Id].Count > 0;

    /// <summary>Titles removed from Recently added, with the date added they showed then.</summary>
    public Dictionary<int, DateTime> RecentDismissed { get; }

    /// <summary>Titles removed from Continue watching, with the play they showed then.</summary>
    public Dictionary<int, DateTime> ContinueDismissed { get; }

    /// <summary>Shows marked watched as a whole, with when each was marked. Their episodes keep their own progress.</summary>
    public Dictionary<int, DateTime> MarkedShows { get; }

    /// <summary>The episodes the viewer watched, with or without a file now.</summary>
    public HashSet<int> WatchedEpisodes { get; }

    /// <summary>The movies the viewer watched.</summary>
    public HashSet<int> WatchedMovies { get; }

    /// <summary>Per show, its regular episodes (season above 0) whose air date has passed.</summary>
    public Dictionary<int, List<(int Id, int Season)>> AiredEpisodes { get; }

    public string? NameOverride(TargetKind kind, int id) =>
        _overrides.TryGetValue((kind, id), out var row) ? row.DisplayName : null;

    public bool IsHidden(TargetKind kind, int id) => _overrides.TryGetValue((kind, id), out var row) && row.Hidden;

    /// <summary>Display name precedence: the user's name, then TMDB's, then the name made from the file (provisional titles).</summary>
    public string TitleName(TitleRow title) => NameOverride(TargetKind.Title, title.Id) ?? title.Name;

    /// <summary>The poster chosen for the title, else TMDB's (or OMDb's), else the picture found in its files.</summary>
    public string? PosterPath(TitleRow title) =>
        (_overrides.TryGetValue((TargetKind.Title, title.Id), out var row) ? row.PosterPath : null) ?? title.PosterPath ?? title.FilePoster;

    /// <summary>Hidden itself, or every file of it is hidden (its folder is, or the file is).</summary>
    public bool IsTitleHidden(int titleId) =>
        IsHidden(TargetKind.Title, titleId) || (FilesByTitle[titleId] is { Count: > 0 } files && files.All(f => f.Hidden));

    /// <param name="shared">The base kept for the sharing server, or null to read it fresh.</param>
    /// <param name="today">The day an episode has aired by, in UTC: today by the system clock when left out.</param>
    public static LibrarySnapshot Load(
        LibraryDatabase db, Viewer viewer, SharedLibraryBase? shared = null, LibraryBase? known = null, DateOnly? today = null)
    {
        var library = known ?? shared?.Get() ?? LibraryBase.Read(db);
        var allFolders = library.Folders;
        // Only the owner sees every folder, switched off ones included. A viewer's list holds what they can play.
        var folders = viewer.SeesHidden ? allFolders : allFolders.Where(f => f.Enabled && viewer.CanReach(f.Id)).ToList();
        var overrides = library.Overrides;
        var titles = library.Titles;
        var files = library.Files.Where(f => viewer.CanReach(f.FolderId)).Select(f => f.CopyWithoutProgress()).ToList();

        var countsByFolder = CountByFolder(files, titles);

        var disabled = allFolders.Where(f => !f.Enabled).Select(f => f.Id).ToHashSet();
        if (disabled.Count > 0) files = files.Where(f => !disabled.Contains(f.FolderId)).ToList();
        var byId = files.ToDictionary(f => f.Id);

        using var connection = db.Open();
        foreach (var row in connection.Query<ProgressDto>(
                     "SELECT file_id AS FileId, position_s AS PositionS, duration_s AS DurationS, watched, last_played AS LastPlayed " +
                     "FROM progress WHERE user_id = @UserId AND " + ProgressStore.ShowsProgress, new { viewer.UserId }))
        {
            if (!byId.TryGetValue((int)row.FileId, out var file)) continue;
            file.Progress = new Progress(
                file.Id, row.PositionS, row.DurationS, row.Watched != 0,
                row.LastPlayed is null ? DateTime.MinValue : FileStore.ParseTime(row.LastPlayed));
        }

        if (!viewer.SeesHidden)
        {
            var folderHidden = folders.Where(f => overrides.TryGetValue((TargetKind.Folder, f.Id), out var o) && o.Hidden)
                .Select(f => f.Id).ToHashSet();
            var behindLinks = library.BehindLinks(shared?.Links ?? new FolderLinks());
            // A hide at any level blocks the viewer, so the queries never see the file and agree with ViewerAccess.
            files = files.Where(f => !f.Hidden && !behindLinks.Contains(f.Id) && !IsHiddenByTitleSeasonOrEpisode(f, overrides)).ToList();
            folders = folders.Where(f => !folderHidden.Contains(f.Id)).ToList();
            countsByFolder = CountByFolder(files, titles);
        }

        var recentDismissed = Dismissed("SELECT title_id AS TitleId, added_at AS At FROM recent_dismissed WHERE user_id = @UserId");
        var continueDismissed = Dismissed("SELECT title_id AS TitleId, played_at AS At FROM continue_dismissed WHERE user_id = @UserId");

        Dictionary<int, DateTime> Dismissed(string sql) =>
            connection.Query<DismissedDto>(sql, new { viewer.UserId }).ToDictionary(r => (int)r.TitleId, r => FileStore.ParseTime(r.At));

        var markedShows = new Dictionary<int, DateTime>();
        var watchedMovies = new HashSet<int>();
        foreach (var row in connection.Query<MarkedDto>(
                     "SELECT w.title_id AS TitleId, t.kind AS Kind, w.watched_at AS MarkedAt " +
                     "FROM title_watched w JOIN titles t ON t.id = w.title_id WHERE w.user_id = @UserId", new { viewer.UserId }))
        {
            if (row.Kind == "show") markedShows[(int)row.TitleId] = FileStore.ParseTime(row.MarkedAt);
            else watchedMovies.Add((int)row.TitleId);
        }

        var watchedEpisodes = connection.Query<int>(
            "SELECT episode_id FROM episode_watched WHERE user_id = @UserId", new { viewer.UserId }).ToHashSet();

        var airedEpisodes = new Dictionary<int, List<(int Id, int Season)>>();
        foreach (var (titleId, episodeId, season) in connection.Query<(int, int, int)>(
                     "SELECT title_id, id, season FROM episodes WHERE season > 0 AND air_date IS NOT NULL AND air_date <= @today",
                     new { today = (today ?? DateOnly.FromDateTime(DateTime.UtcNow)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }))
        {
            if (!airedEpisodes.TryGetValue(titleId, out var list)) airedEpisodes[titleId] = list = [];
            list.Add((episodeId, season));
        }

        // A saved title shows as saved in its collections. One that is only in a collection has nothing else to show it.
        var collected = viewer.SeesHidden
            ? connection.Query<int>(
                """
                SELECT m.title_id FROM collection_titles m JOIN collections c ON c.id = m.collection_id
                WHERE c.user_id = @UserId AND NOT EXISTS (SELECT 1 FROM watchlist w WHERE w.title_id = m.title_id AND w.user_id = @UserId)
                """,
                new { viewer.UserId }).ToHashSet()
            : [];

        return new LibrarySnapshot(library, folders, files, countsByFolder, titles, overrides,
            recentDismissed, continueDismissed, markedShows, watchedEpisodes, watchedMovies, airedEpisodes, collected, viewer.SeesHidden);
    }

    private static bool IsHiddenByTitleSeasonOrEpisode(FileEntry file, Dictionary<(TargetKind, int), OverrideRow> overrides)
    {
        bool Hidden(TargetKind kind, int id) => overrides.TryGetValue((kind, id), out var row) && row.Hidden;

        if (file.TitleId is { } titleId && Hidden(TargetKind.Title, titleId)) return true;
        foreach (var episode in file.Episodes)
        {
            if (Hidden(TargetKind.Episode, episode.EpisodeId)) return true;
            if (file.TitleId is { } id && LibraryIds.TrySeason(id, episode.Season) is { } season && Hidden(TargetKind.Season, season)) return true;
        }

        return false;
    }

    private static Dictionary<int, FolderCounts> CountByFolder(List<FileEntry> files, Dictionary<int, TitleRow> titles) =>
        files.GroupBy(f => f.FolderId).ToDictionary(g => g.Key, g =>
        {
            var kinds = g.Where(f => !f.Waits && f.TitleId is { } id && titles.ContainsKey(id)).Select(f => f.TitleId!.Value).Distinct()
                .Select(id => titles[id].Kind).ToList();
            return new FolderCounts(
                g.Count(f => !f.Waits), kinds.Count(k => k == TitleKind.Show), kinds.Count(k => k == TitleKind.Movie),
                g.Count(f => f.Waits && !f.Missing));
        });

    private sealed class ProgressDto
    {
        public long FileId { get; set; }
        public double PositionS { get; set; }
        public double DurationS { get; set; }
        public long Watched { get; set; }
        public string? LastPlayed { get; set; }
    }

    private sealed class DismissedDto
    {
        public long TitleId { get; set; }
        public string At { get; set; } = "";
    }

    private sealed class MarkedDto
    {
        public long TitleId { get; set; }
        public string Kind { get; set; } = "";
        public string MarkedAt { get; set; } = "";
    }
}

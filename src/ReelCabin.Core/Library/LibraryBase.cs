using Dapper;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Library;

/// <summary>
/// What a snapshot holds that no viewer's own data changes: the folders, files with their episodes and hides, titles,
/// and overrides. Read-only once built. Progress, the dismissed list and collections are the viewer's and never come
/// from here.
/// </summary>
internal sealed class LibraryBase
{
    private readonly Lazy<ILookup<int, ExtraVideo>> _extrasByTitle;
    private HashSet<int>? _behindLinks;

    private LibraryBase(
        IReadOnlyList<LibraryFolder> folders, List<FileEntry> files, Dictionary<int, TitleRow> titles,
        Dictionary<(TargetKind, int), OverrideRow> overrides, IReadOnlyDictionary<int, int> titlePlaces,
        IReadOnlyList<SetAsideFile> extras)
    {
        _extrasByTitle = new Lazy<ILookup<int, ExtraVideo>>(() => ExtraOwners.Find(extras, files));
        TitlePlaces = titlePlaces;
        Folders = folders;
        Files = files;
        Titles = titles;
        Overrides = overrides;
    }

    public IReadOnlyList<LibraryFolder> Folders { get; }

    public List<FileEntry> Files { get; }

    public Dictionary<int, TitleRow> Titles { get; }

    public Dictionary<(TargetKind, int), OverrideRow> Overrides { get; }

    /// <summary>Each placed title's place in the custom order of the Movies and Shows pages, by title id.</summary>
    public IReadOnlyDictionary<int, int> TitlePlaces { get; }

    /// <summary>The extras on disk by the title they go with, each title's by path. One that goes with no title is in none.</summary>
    public ILookup<int, ExtraVideo> ExtrasByTitle => _extrasByTitle.Value;

    /// <summary>
    /// The files a link brings into their folder. Worked out once per base and only when asked, because it reads the disk,
    /// and the owner at this PC never needs it.
    /// </summary>
    public HashSet<int> BehindLinks(FolderLinks links) => LazyInitializer.EnsureInitialized(ref _behindLinks, () =>
    {
        var folders = Folders.ToDictionary(f => f.Id, f => f.Path);
        return Files.Where(f => folders.TryGetValue(f.FolderId, out var folder) && links.IsThroughLink(folder, f.RelPath))
            .Select(f => f.Id).ToHashSet();
    });

    /// <summary>Which read of <see cref="SharedLibraryBase"/> made this, or 0 for one made outside it. A cache keeps the number, not the base.</summary>
    public long Generation { get; set; }

    public static LibraryBase Read(LibraryDatabase db)
    {
        using var connection = db.Open();
        var folders = connection.Query<FolderRowDto>("SELECT id, path, enabled FROM folders ORDER BY id")
            .Select(r => new LibraryFolder((int)r.Id, r.Path, r.Enabled != 0)).ToList();
        var overrides = new OverrideStore(db).All().ToDictionary(o => (o.Kind, o.TargetId));

        var files = connection.Query<FileDto>(
                $"""
                SELECT f.id, f.folder_id AS FolderId, f.rel_path AS RelPath, f.size, f.first_seen AS FirstSeen,
                       f.missing, {FileStore.Waits} AS Waits, ft.title_id AS TitleId, ft.source
                FROM files f LEFT JOIN file_titles ft ON ft.file_id = f.id
                WHERE f.status <> 'not_media'
                """)
            .Select(r => new FileEntry
            {
                Id = (int)r.Id,
                FolderId = (int)r.FolderId,
                RelPath = r.RelPath,
                Size = r.Size,
                Waits = r.Waits != 0,
                FirstSeen = FileStore.ParseTime(r.FirstSeen),
                Missing = r.Missing != 0,
                TitleId = (int?)r.TitleId,
                PickedByHand = r.Source is "user" or "rule",
            })
            .ToList();
        var episodeCounts = connection.Query<(long TitleId, int Count)>(
                "SELECT title_id, COUNT(*) FROM episodes WHERE season > 0 GROUP BY title_id")
            .ToDictionary(r => (int)r.TitleId, r => r.Count);

        var titles = connection.Query<TitleDto>(
                """
                SELECT t.id, t.tmdb_id AS TmdbId, t.kind, t.name, t.year, t.end_year AS EndYear, t.overview,
                       t.rating, t.poster_path AS PosterPath, t.facts, t.tmdb_rating AS TmdbRating,
                       t.imdb_rating AS ImdbRating, t.rating_source AS RatingSource, t.file_poster AS FilePoster, t.archived_at AS ArchivedAt,
                       CASE WHEN json_valid(c.json) THEN json_extract(c.json, '$.tmdbVotes') END AS TmdbVotes,
                       CASE WHEN json_valid(c.json) THEN json_extract(c.json, '$.imdbVotes') END AS ImdbVotes
                FROM titles t
                LEFT JOIN title_cache c ON c.scope = 'library' AND c.kind = t.kind AND c.tmdb_id = t.tmdb_id
                """)
            .Select(r =>
            {
                var id = (int)r.Id;
                var kind = r.Kind == "show" ? TitleKind.Show : TitleKind.Movie;
                var facts = WithFallbackEpisodeCount(kind, FactsJson.Read(r.Facts), id, episodeCounts);
                return new TitleRow(
                    id, (int?)r.TmdbId, kind, r.Name, (int?)r.Year,
                    (int?)r.EndYear, r.Overview, r.Rating, r.PosterPath, null, facts,
                    r.TmdbRating, r.ImdbRating, TitleStore.ParseSource(r.RatingSource))
                {
                    TmdbVotes = r.TmdbVotes, ImdbVotes = r.ImdbVotes, FilePoster = r.FilePoster,
                    ArchivedAt = r.ArchivedAt is null ? null : FileStore.ParseTime(r.ArchivedAt),
                };
            })
            .ToDictionary(t => t.Id);

        var byId = files.ToDictionary(f => f.Id);
        foreach (var row in connection.Query<FileEpisodeDto>(
                     """
                     SELECT fe.file_id AS FileId, e.id AS EpisodeId, e.season, e.number, e.name, fe.part
                     FROM file_episodes fe JOIN episodes e ON e.id = fe.episode_id
                     """))
        {
            if (byId.TryGetValue((int)row.FileId, out var file))
                file.Episodes.Add(new EpisodeRef((int)row.EpisodeId, (int)row.Season, (int)row.Number, row.Name, (int?)row.Part));
        }

        var folderHidden = folders.Where(f => overrides.TryGetValue((TargetKind.Folder, f.Id), out var o) && o.Hidden)
            .Select(f => f.Id).ToHashSet();
        foreach (var file in files)
        {
            file.Hidden = folderHidden.Contains(file.FolderId)
                          || (overrides.TryGetValue((TargetKind.File, file.Id), out var o) && o.Hidden);
        }

        var extras = connection.Query<(long Id, long FolderId, string RelPath)>(
                """
                SELECT f.id, f.folder_id, f.rel_path FROM files f JOIN folders d ON d.id = f.folder_id
                WHERE f.status = 'not_media' AND f.extra = 1 AND f.missing = 0 AND d.enabled = 1
                """)
            .Select(r => new SetAsideFile((int)r.Id, (int)r.FolderId, r.RelPath)).ToList();
        return new LibraryBase(folders, files, titles, overrides, new TitleOrderStore(db).All(), extras);
    }

    private static TitleFacts? WithFallbackEpisodeCount(
        TitleKind kind, TitleFacts? facts, int titleId, Dictionary<int, int> episodeCounts)
    {
        if (kind != TitleKind.Show || facts?.EpisodeCount is > 0) return facts;
        if (!episodeCounts.TryGetValue(titleId, out var count) || count <= 0) return facts;
        return facts is null ? new TitleFacts([], [], [], EpisodeCount: count) : facts with { EpisodeCount = count };
    }

    private sealed class FolderRowDto
    {
        public long Id { get; set; }
        public string Path { get; set; } = "";
        public long Enabled { get; set; }
    }

    private sealed class FileDto
    {
        public long Id { get; set; }
        public long FolderId { get; set; }
        public string RelPath { get; set; } = "";
        public long Size { get; set; }
        public string FirstSeen { get; set; } = "";
        public long Missing { get; set; }
        public long Waits { get; set; }
        public long? TitleId { get; set; }
        public string? Source { get; set; }
    }

    private sealed class FileEpisodeDto
    {
        public long FileId { get; set; }
        public long EpisodeId { get; set; }
        public long Season { get; set; }
        public long Number { get; set; }
        public string? Name { get; set; }
        public long? Part { get; set; }
    }

    private sealed class TitleDto
    {
        public long Id { get; set; }
        public long? TmdbId { get; set; }
        public string Kind { get; set; } = "";
        public string Name { get; set; } = "";
        public long? Year { get; set; }
        public long? EndYear { get; set; }
        public string? Overview { get; set; }
        public double? Rating { get; set; }
        public string? PosterPath { get; set; }
        public string? Facts { get; set; }
        public double? TmdbRating { get; set; }
        public double? ImdbRating { get; set; }
        public string? RatingSource { get; set; }
        public string? FilePoster { get; set; }
        public string? ArchivedAt { get; set; }
        public int TmdbVotes { get; set; }
        public int ImdbVotes { get; set; }
    }
}

/// <summary>
/// The owner's <see cref="LibraryBase"/>, kept for as long as nothing is written to the database: one refresh of the
/// shell asks several questions at once and each would read every row. It never hands out a base older than a write
/// that has finished, reported or not, which <see cref="SharedLibraryBase"/> does for up to its <c>MaxAge</c>.
/// </summary>
internal sealed class CurrentLibraryBase(LibraryDatabase db)
{
    private readonly Lock _gate = new();
    private LibraryBase? _kept;
    private long _keptAt;

    public LibraryBase Get()
    {
        var writes = db.Writes;
        lock (_gate)
        {
            if (_kept is { } kept && _keptAt == writes) return kept;
        }

        var fresh = LibraryBase.Read(db);
        lock (_gate)
        {
            // A commit that started during the read, or one whose connection is still open, may be missing from it:
            // the read answers this call and is not kept.
            if (db.Writes == writes && !db.HasOpenWriter)
            {
                _kept = fresh;
                _keptAt = writes;
            }
        }

        return fresh;
    }
}

/// <summary>
/// A <see cref="LibraryBase"/> kept between requests, for the sharing server, where five viewers ask for the same
/// 5,000 titles. It is dropped on every change the library reports, and after <see cref="MaxAge"/> for a write that
/// reported nothing.
/// </summary>
/// <param name="read">How the base is read. Tests pass their own to land a change in the middle of a read.</param>
internal sealed class SharedLibraryBase(LibraryDatabase db, TimeProvider time, Func<LibraryDatabase, LibraryBase>? read = null)
{
    internal static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(5);

    // Longer than the base's own life: reading every directory each time would cost more than the base saves. Lists can
    // lag by this much, and ViewerAccess checks the disk again before it hands out a file.
    private static readonly TimeSpan LinksMaxAge = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();
    private readonly Lock _build = new();
    private readonly Func<LibraryDatabase, LibraryBase> _read = read ?? LibraryBase.Read;
    private LibraryBase? _kept;
    private long _builtAt;
    private FolderLinks? _links;
    private long _linksAt;
    private int _version;
    private long _generation;

    /// <summary>Whether a base is kept and still young enough to hand out.</summary>
    public bool Holds => Kept() is not null;

    /// <summary>What was read about links on disk, shared by the bases of the next minute.</summary>
    public FolderLinks Links
    {
        get
        {
            lock (_gate)
            {
                if (_links is null || time.GetElapsedTime(_linksAt) >= LinksMaxAge)
                {
                    _links = new FolderLinks();
                    _linksAt = time.GetTimestamp();
                }

                return _links;
            }
        }
    }

    /// <summary>Drops the base, and makes a read that is running now unfit to keep.</summary>
    public void Invalidate()
    {
        lock (_gate)
        {
            _version++;
            _kept = null;
        }
    }

    /// <summary>Whether the base kept now is the one <paramref name="generation"/> names, for a cache made from it.</summary>
    public bool IsCurrent(long generation) => Kept() is { } kept && kept.Generation == generation;

    public LibraryBase Get()
    {
        if (Kept() is { } kept) return kept;

        // One build at a time: viewers arriving together wait for it instead of each reading the library.
        lock (_build)
        {
            if (Kept() is { } built) return built;

            int version;
            lock (_gate) version = _version;
            var fresh = _read(db);
            fresh.Generation = Interlocked.Increment(ref _generation);
            lock (_gate)
            {
                // A change that landed during the read outdates it. The next request reads again.
                if (version == _version)
                {
                    _kept = fresh;
                    _builtAt = time.GetTimestamp();
                }
            }

            return fresh;
        }
    }

    // An old base is let go here, so it doesn't sit in memory until the next change.
    private LibraryBase? Kept()
    {
        lock (_gate)
        {
            if (_kept is null) return null;
            if (time.GetElapsedTime(_builtAt) < MaxAge) return _kept;

            _kept = null;
            return null;
        }
    }
}

using System.Globalization;
using Dapper;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Probing;
using ReelCabin.Core.Scanning;

namespace ReelCabin.Core.Storage;

/// <param name="RelPath">Path below the library folder, with backslashes.</param>
/// <param name="FirstSeen">When the scanner first saw the file, in UTC.</param>
/// <param name="Tags">What the file's own tags say. Null until ffprobe read them.</param>
public sealed record MediaFileRow(
    int Id,
    int FolderId,
    string RelPath,
    long Size,
    DateTime FirstSeen,
    bool Missing,
    ParsedMedia Parsed,
    string Status,
    double? DurationS,
    FileTags? Tags = null,
    bool IsExtra = false)
{
    /// <summary>The mark on its folder keeps it out of the library.</summary>
    public bool IsInMarkedFolder { get; init; }

    /// <summary>A scan kept it out of the library by its name.</summary>
    public bool IsFromCamera { get; init; }

    /// <summary>The Other media page lists it.</summary>
    public bool IsOther { get; init; }
}

/// <summary>
/// Read access to the files table. The scanner owns the writes. Besides it, rows go only when files leave the library
/// (<see cref="ArchiveStore"/>) and when a new copy takes a missing file's place (<see cref="MatchStore"/>).
/// </summary>
public sealed class FileStore(LibraryDatabase db)
{
    /// <summary>
    /// The file <c>f</c> waits in Needs review, so nothing else lists it. Needs review leaves a hidden one out, so that one
    /// doesn't wait: it stays among the hidden items, where it can be shown again.
    /// </summary>
    internal const string Waits =
        """
        (f.status = 'review'
          AND NOT EXISTS (SELECT 1 FROM file_overrides hf WHERE hf.file_id = f.id AND hf.hidden = 1)
          AND NOT EXISTS (SELECT 1 FROM folder_overrides hd WHERE hd.folder_id = f.folder_id AND hd.hidden = 1))
        """;

    private const string Select =
        "SELECT id, folder_id AS FolderId, rel_path AS RelPath, size, first_seen AS FirstSeen, missing, " +
        "parsed_json AS ParsedJson, status, duration_s AS DurationS, tags, extra, other FROM files";

    public MediaFileRow? Get(int id)
    {
        using var connection = db.Open();
        return connection.QuerySingleOrDefault<Row>($"{Select} WHERE id = @id", new { id })?.ToRow();
    }

    /// <summary>The title a file belongs to. Null for a file nobody has matched.</summary>
    public int? TitleOf(int fileId)
    {
        using var connection = db.Open();
        return connection.ExecuteScalar<int?>("SELECT title_id FROM file_titles WHERE file_id = @fileId", new { fileId });
    }

    /// <summary>
    /// The file at this absolute path, when it sits in a library folder that is switched on. Null otherwise. The
    /// comparison ignores case, as Windows does.
    /// </summary>
    public MediaFileRow? FindByPath(string fullPath)
    {
        string path;
        try
        {
            path = Path.GetFullPath(fullPath);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        using var connection = db.Open();
        var folders = connection.Query<(long Id, string Path)>("SELECT id, path FROM folders WHERE enabled = 1")
            .OrderByDescending(f => f.Path.Length);
        foreach (var folder in folders)
        {
            var root = Path.TrimEndingDirectorySeparator(folder.Path) + Path.DirectorySeparatorChar;
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;

            var row = connection.QuerySingleOrDefault<Row>(
                $"{Select} WHERE folder_id = @folderId AND rel_path = @relPath COLLATE NOCASE",
                new { folderId = folder.Id, relPath = path[root.Length..].Replace('/', '\\') });
            if (row is not null) return row.ToRow();
        }

        return null;
    }

    /// <summary>
    /// The absolute path of the one file whose name, without its extension, is <paramref name="name"/>: for a player
    /// that names what it plays by a title. Only files that are there, in folders that are switched on, count. Null
    /// when none or several have the name. The comparison ignores case.
    /// </summary>
    public string? PathByName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;

        using var connection = db.Open();
        var named = connection.Query<(string Folder, string RelPath)>(
                "SELECT fo.path, f.rel_path FROM files f JOIN folders fo ON fo.id = f.folder_id " +
                "WHERE fo.enabled = 1 AND f.missing = 0 AND f.rel_path LIKE @pattern ESCAPE '^'",
                new { pattern = "%" + name.Replace("^", "^^").Replace("%", "^%").Replace("_", "^_") + ".%" })
            .Where(f => string.Equals(Path.GetFileNameWithoutExtension(f.RelPath), name, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToList();
        return named.Count == 1 ? Path.Combine(named[0].Folder, named[0].RelPath) : null;
    }

    /// <summary>Every file with this status, missing ones included.</summary>
    public IReadOnlyList<MediaFileRow> ByStatus(string status)
    {
        using var connection = db.Open();
        return connection.Query<Row>($"{Select} WHERE status = @status ORDER BY id", new { status })
            .Select(r => r.ToRow()).ToList();
    }

    /// <summary>Every file with this status in a folder that is switched on, missing ones included.</summary>
    public IReadOnlyList<MediaFileRow> ByStatusInEnabledFolders(string status)
    {
        using var connection = db.Open();
        return connection.Query<Row>(
                $"{Select} WHERE status = @status AND folder_id IN (SELECT id FROM folders WHERE enabled = 1) ORDER BY id",
                new { status })
            .Select(r => r.ToRow()).ToList();
    }

    /// <summary>The file is still in the library and its folder is switched on (it may have been removed or disabled since it was read).</summary>
    public bool IsActive(int id)
    {
        using var connection = db.Open();
        return connection.ExecuteScalar<int>(
            "SELECT EXISTS (SELECT 1 FROM files JOIN folders ON folders.id = files.folder_id WHERE files.id = @id AND folders.enabled = 1)",
            new { id }) != 0;
    }

    public IReadOnlyList<MediaFileRow> ByFolder(int folderId)
    {
        using var connection = db.Open();
        return connection.Query<Row>($"{Select} WHERE folder_id = @folderId ORDER BY id", new { folderId })
            .Select(r => r.ToRow()).ToList();
    }

    /// <summary>The files that are there below a directory of a library folder, at any depth, by path.</summary>
    public IReadOnlyList<MediaFileRow> Below(int folderId, string directory)
    {
        using var connection = db.Open();
        return connection.Query<Row>(
                $"{Select} WHERE folder_id = @folderId AND missing = 0 AND substr(rel_path, 1, length(@prefix)) = @prefix COLLATE NOCASE ORDER BY rel_path",
                new { folderId, prefix = directory + "\\" })
            .Select(r => r.ToRow()).ToList();
    }

    /// <summary>Stores how long the video is, which takes reading it.</summary>
    public void SetDuration(int id, double seconds)
    {
        using var connection = db.Open();
        connection.Execute("UPDATE files SET duration_s = @seconds WHERE id = @id", new { id, seconds });
    }

    /// <summary>Stores what ffprobe read from the file's tags, so it is read once.</summary>
    public void SetTags(int id, FileTags tags)
    {
        using var connection = db.Open();
        connection.Execute("UPDATE files SET tags = @json WHERE id = @id", new { id, json = FileTagsJson.Serialize(tags) });
    }

    /// <summary>
    /// Forgets files that were on no title, after they left the library. A file of a title goes through
    /// <see cref="ArchiveStore"/>, which decides what becomes of the title. Nothing on disk is touched.
    /// </summary>
    public void Remove(IEnumerable<int> ids)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        foreach (var id in ids) connection.Execute("DELETE FROM files WHERE id = @id", new { id }, transaction);
        transaction.Commit();
    }

    /// <summary>Marks these files missing where they are not already missing. Returns how many rows changed.</summary>
    public int MarkMissing(IEnumerable<int> ids)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var marked = 0;
        foreach (var id in ids)
            marked += connection.Execute("UPDATE files SET missing = 1 WHERE id = @id AND missing = 0", new { id }, transaction);

        transaction.Commit();
        return marked;
    }

    /// <summary>
    /// The files marked "not a movie or show" and those the scans set aside, by folder and path. One of those that is gone
    /// from the disk is left out: nobody marked it, so nobody has to clear it up.
    /// </summary>
    public IReadOnlyList<MediaFileRow> NotMedia() => ByStatus("not_media")
        .Where(f => !(f.Missing && (f.IsExtra || f.IsInMarkedFolder || f.IsFromCamera)))
        .OrderBy(f => f.FolderId).ThenBy(f => f.RelPath, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Every file linked to the title, missing ones and those in a folder that is switched off included.</summary>
    public IReadOnlyList<(int Id, int FolderId)> OfTitle(int titleId)
    {
        using var connection = db.Open();
        return connection.Query<(long Id, long FolderId)>(
                "SELECT f.id, f.folder_id FROM files f JOIN file_titles ft ON ft.file_id = f.id WHERE ft.title_id = @titleId ORDER BY f.id",
                new { titleId })
            .Select(r => ((int)r.Id, (int)r.FolderId)).ToList();
    }

    /// <summary>The file's absolute path on disk.</summary>
    public string FullPath(MediaFileRow file) =>
        TryFullPath(file) ?? throw new InvalidOperationException($"Folder {file.FolderId} is no longer in the library.");

    /// <summary>The file's absolute path on disk, or null when its folder was removed.</summary>
    public string? TryFullPath(MediaFileRow file)
    {
        using var connection = db.Open();
        var folder = connection.QuerySingleOrDefault<string>("SELECT path FROM folders WHERE id = @FolderId", new { file.FolderId });
        return folder is null ? null : Path.Combine(folder, file.RelPath);
    }

    internal static string FormatTime(DateTimeOffset time) =>
        time.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

    internal static DateTime ParseTime(string text) =>
        DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private sealed class Row
    {
        public long Id { get; set; }
        public long FolderId { get; set; }
        public string RelPath { get; set; } = "";
        public long Size { get; set; }
        public string FirstSeen { get; set; } = "";
        public long Missing { get; set; }
        public string ParsedJson { get; set; } = "";
        public string Status { get; set; } = "";
        public double? DurationS { get; set; }
        public string? Tags { get; set; }
        public long? Extra { get; set; }
        public long Other { get; set; }

        public MediaFileRow ToRow() => new(
            (int)Id, (int)FolderId, RelPath, Size, ParseTime(FirstSeen), Missing != 0,
            Storage.ParsedJson.Deserialize(ParsedJson), Status, DurationS, FileTagsJson.Deserialize(Tags), IsAsideBy(AsideBy.Extra))
        {
            IsInMarkedFolder = IsAsideBy(AsideBy.Folder),
            IsFromCamera = IsAsideBy(AsideBy.Camera),
            IsOther = Status == "not_media" && Other != 0,
        };

        private bool IsAsideBy(long what) => Status == "not_media" && Extra == what;
    }
}

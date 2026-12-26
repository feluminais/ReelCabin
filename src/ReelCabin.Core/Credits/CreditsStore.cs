using System.Text.Json;
using Dapper;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Credits;

/// <summary>A video in the library, as the credits are looked for.</summary>
/// <param name="Season">The same for videos that are compared with each other. Null for a film.</param>
/// <param name="Mtime">When the file was last written, in milliseconds since 1970.</param>
/// <param name="Due">It hasn't been read, or it changed since.</param>
/// <param name="Undecided">It was read, but the app closed before an answer was worked out.</param>
public sealed record CreditsFile(
    int FileId, string FullPath, (int TitleId, int FolderId, string Directory)? Season, long Size, long Mtime, bool Due, bool Undecided)
{
    /// <summary>The same for videos whose answers are worked out together: a season, or a film alone.</summary>
    public ((int TitleId, int FolderId, string Directory)? Season, int Film) Group => (Season, Season is null ? FileId : 0);
}

/// <summary>
/// The credits table: what each file's index said, the answer that gives, and the time a person set, which wins. Any
/// thread may call these.
/// </summary>
public sealed class CreditsStore(LibraryDatabase db) : ICreditsLookup
{
    /// <summary>The version of <see cref="CreditsDetector.Measure"/>. A higher one reads every file again.</summary>
    public const int Reader = 1;

    private const string NoAnswer = "None";

    public double? StartOf(int fileId)
    {
        using var connection = db.Open();
        // The file may have been replaced since it was read. The person's own time stays theirs to change.
        return connection.QuerySingleOrDefault<double?>(
            """
            SELECT COALESCE(c.own_s, CASE WHEN c.confidence = 'High' AND c.size = f.size AND c.mtime = f.mtime THEN c.start_s END)
            FROM credits c JOIN files f ON f.id = c.file_id
            WHERE c.file_id = @fileId
            """,
            new { fileId });
    }

    /// <summary>The time was set by a person.</summary>
    public bool HasOwn(int fileId)
    {
        using var connection = db.Open();
        return connection.QuerySingleOrDefault<double?>("SELECT own_s FROM credits WHERE file_id = @fileId", new { fileId }) is not null;
    }

    /// <summary>Sets a person's own time, or with null goes back to the one that was found.</summary>
    /// <returns>False when there is no such file, or the time is not within the video.</returns>
    public bool SetOwn(int fileId, double? startS)
    {
        if (startS is { } time && !(time > 0 && time <= ProgressEntry.MaxSeconds)) return false;

        using var connection = db.Open();
        return connection.Execute(
            """
            INSERT INTO credits(file_id, own_s)
            SELECT id, @startS FROM files WHERE id = @fileId AND (@startS IS NULL OR duration_s IS NULL OR @startS < duration_s)
            ON CONFLICT(file_id) DO UPDATE SET own_s = excluded.own_s
            """,
            new { fileId, startS }) == 1;
    }

    /// <summary>
    /// The videos of films and shows that are on disk, in folders that are switched on. The ones played or added last
    /// come first, with the other episodes of their season beside them in the order they are watched.
    /// </summary>
    public IReadOnlyList<CreditsFile> Files()
    {
        using var connection = db.Open();
        var files = connection.Query<FileRow>(
                """
                SELECT f.id AS Id, f.folder_id AS FolderId, d.path AS FolderPath, f.rel_path AS RelPath, f.size AS Size, f.mtime AS Mtime,
                       MIN(CASE WHEN t.kind = 'show' THEN t.id END) AS ShowId,
                       c.size IS NULL OR c.size <> f.size OR c.mtime <> f.mtime OR c.reader <> @Reader AS Due,
                       c.signs IS NOT NULL AND c.confidence IS NULL AS Undecided,
                       COALESCE((SELECT MAX(p.last_played) FROM progress p WHERE p.file_id = f.id), f.first_seen) AS Used
                FROM files f
                JOIN folders d ON d.id = f.folder_id AND d.enabled = 1
                JOIN file_titles ft ON ft.file_id = f.id
                JOIN titles t ON t.id = ft.title_id
                LEFT JOIN credits c ON c.file_id = f.id
                WHERE f.missing = 0
                GROUP BY f.id
                """,
                new { Reader })
            .Select(r => (Row: r, File: r.ToFile()));
        return files.GroupBy(f => f.File.Group)
            .OrderByDescending(season => season.Max(f => f.Row.Used), StringComparer.Ordinal)
            .SelectMany(season => season.OrderBy(f => f.File.FullPath, StringComparer.OrdinalIgnoreCase))
            .Select(f => f.File)
            .ToList();
    }

    /// <summary>What was read from these files, for those that are still as they were read.</summary>
    public IReadOnlyDictionary<int, CreditsMeasurement> Measurements(IEnumerable<int> fileIds)
    {
        using var connection = db.Open();
        return connection.Query<(long Id, string Signs)>(
                """
                SELECT c.file_id, c.signs FROM credits c JOIN files f ON f.id = c.file_id AND f.size = c.size AND f.mtime = c.mtime
                WHERE c.signs IS NOT NULL AND c.reader = @Reader AND c.file_id IN (SELECT value FROM json_each(@ids))
                """,
                new { Reader, ids = JsonSerializer.Serialize(fileIds) })
            .Select(r => (Id: (int)r.Id, Signs: JsonSerializer.Deserialize<CreditsMeasurement>(r.Signs)))
            .Where(r => r.Signs is not null)
            .ToDictionary(r => r.Id, r => r.Signs!);
    }

    /// <summary>Keeps what a file's index said. Null for a file with none it can read, so it isn't opened again.</summary>
    public void SaveMeasurement(CreditsFile file, CreditsMeasurement? signs)
    {
        ArgumentNullException.ThrowIfNull(file);

        // No page shows any of this, so the pages don't read the library again.
        using var connection = db.OpenUncounted();
        connection.Execute(
            """
            INSERT INTO credits(file_id, size, mtime, reader, signs) SELECT id, @Size, @Mtime, @Reader, @signs FROM files WHERE id = @FileId
            ON CONFLICT(file_id) DO UPDATE SET size = excluded.size, mtime = excluded.mtime, reader = excluded.reader,
                signs = excluded.signs, start_s = NULL, method = NULL, confidence = NULL
            """,
            new { file.FileId, file.Size, file.Mtime, Reader, signs = signs is null ? null : JsonSerializer.Serialize(signs) });
    }

    /// <summary>Keeps the answers for files that were read, null where there is none. A person's own time stays.</summary>
    public void SaveAnswers(IEnumerable<(int FileId, CreditsAnswer? Answer)> answers)
    {
        ArgumentNullException.ThrowIfNull(answers);

        using var connection = db.OpenUncounted();
        using var transaction = connection.BeginTransaction(deferred: false);
        foreach (var (fileId, answer) in answers)
        {
            connection.Execute(
                "UPDATE credits SET start_s = @StartS, method = @method, confidence = @confidence WHERE file_id = @fileId",
                new { fileId, answer?.StartS, method = answer?.Method.ToString(), confidence = answer?.Confidence.ToString() ?? NoAnswer }, transaction);
        }

        transaction.Commit();
    }

    private sealed class FileRow
    {
        public long Id { get; set; }
        public long FolderId { get; set; }
        public string FolderPath { get; set; } = "";
        public string RelPath { get; set; } = "";
        public long Size { get; set; }
        public long Mtime { get; set; }
        public long? ShowId { get; set; }
        public long Due { get; set; }
        public long Undecided { get; set; }
        public string Used { get; set; } = "";

        public CreditsFile ToFile() => new(
            (int)Id, Path.Combine(FolderPath, RelPath),
            ShowId is { } show ? ((int)show, (int)FolderId, (Path.GetDirectoryName(RelPath) ?? "").ToUpperInvariant()) : null,
            Size, Mtime, Due != 0, Undecided != 0);
    }
}

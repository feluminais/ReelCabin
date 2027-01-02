using System.Globalization;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Library;
using ReelCabin.Core.Parsing;

namespace ReelCabin.Core.Storage;

/// <summary>A title that moved between the library and the Archive.</summary>
/// <param name="Name">The name it shows, the one given to it by hand first.</param>
/// <param name="Hidden">The title is hidden, so its name is not to be written anywhere.</param>
public sealed record MovedTitle(int Id, string Name, bool Hidden);

/// <summary>What became of the titles whose files left the library.</summary>
/// <param name="Files">How many file rows went.</param>
/// <param name="Archived">The titles that are in the Archive now and were not before.</param>
/// <param name="Posters">The poster paths of titles that were deleted. A picture kept for one is nobody's now.</param>
internal sealed record Departure(int Files, IReadOnlyList<MovedTitle> Archived, IReadOnlyList<string> Posters)
{
    public static Departure None { get; } = new(0, [], []);
}

/// <summary>A row whose file a scan did not find.</summary>
internal sealed record MissingFile(int Id, string RelPath, DateTime FirstSeen, ParsedMedia Parsed);

/// <summary>
/// How a title leaves the library and comes back: every write that takes the last file from a title, and the ones that
/// archive a title by hand. A title that loses its last file is archived or forgotten in the transaction that deletes the
/// file's row, so none is ever left with neither. Forgetting deletes the title with its watch history, unless it is
/// saved or in a collection, where it goes on showing.
/// </summary>
internal sealed class ArchiveStore(LibraryDatabase db, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <summary>Deletes the rows of these files.</summary>
    /// <param name="archive">Titles left with no file are archived. Otherwise they are forgotten.</param>
    /// <param name="onlyMissing">A row that is no longer marked missing stays.</param>
    public Departure RemoveFiles(IReadOnlyCollection<int> fileIds, bool archive, bool onlyMissing = false)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var leaving = onlyMissing
            ? connection.Query<int>($"SELECT id FROM files WHERE id IN {Listed} AND missing = 1", new { ids = Json(fileIds) }, transaction).ToList()
            : fileIds;
        var departure = Remove(connection, transaction, leaving, archive);
        transaction.Commit();
        return departure;
    }

    /// <summary>What <see cref="RemoveFiles"/> would do to the titles of these files.</summary>
    public AfterFiles After(IReadOnlyCollection<int> fileIds, bool archive)
    {
        using var connection = db.Open();
        var leaving = connection.ExecuteScalar<int>(
            $"""
            SELECT COUNT(*) FROM titles
            WHERE archived_at IS NULL
              AND id IN (SELECT ft.title_id FROM {TitleStore.ReviewedFiles} WHERE f.id IN {Listed})
              AND NOT EXISTS (SELECT 1 FROM {TitleStore.ReviewedFiles} WHERE ft.title_id = titles.id AND f.id NOT IN {Listed})
              {(archive ? "" : $"AND {TitleStore.Unlisted}")}
            """,
            new { ids = Json(fileIds) });
        return archive ? new AfterFiles(leaving, 0) : new AfterFiles(0, leaving);
    }

    /// <summary>Takes a library folder out, with the rows of its files. Nothing on disk is touched.</summary>
    /// <param name="archive"><inheritdoc cref="RemoveFiles" path="/param[@name='archive']"/></param>
    public Departure RemoveFolder(int folderId, bool archive)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var files = connection.Query<int>("SELECT id FROM files WHERE folder_id = @folderId", new { folderId }, transaction).ToList();
        var departure = Remove(connection, transaction, files, archive);
        connection.Execute(
            "DELETE FROM folders WHERE id = @folderId; DELETE FROM meta WHERE key = @key",
            new { folderId, key = DriveKey(folderId) }, transaction);
        transaction.Commit();
        return departure;
    }

    /// <summary>Archives the titles, whose files stay where they are. One that is archived keeps its date.</summary>
    /// <returns>How many titles moved.</returns>
    public int Archive(IReadOnlyCollection<int> titleIds)
    {
        using var connection = db.Open();
        return connection.Execute(
            $"UPDATE titles SET archived_at = @now WHERE id IN {Listed} AND archived_at IS NULL",
            new { ids = Json(titleIds), now = Now() });
    }

    /// <summary>Takes the titles that have a file out of the Archive.</summary>
    /// <returns>How many titles moved.</returns>
    public int Return(IReadOnlyCollection<int> titleIds)
    {
        using var connection = db.Open();
        return connection.Execute(
            $"""
            UPDATE titles SET archived_at = NULL
            WHERE id IN {Listed} AND archived_at IS NOT NULL AND {TitleStore.HasFile}
            """,
            new { ids = Json(titleIds) });
    }

    /// <summary>
    /// Takes archived titles out of the Archive for good, with the rows of these files of theirs that are gone. A title
    /// that still has another file stays.
    /// </summary>
    /// <returns>How many titles left the Archive, and what is to be cleaned up after them.</returns>
    public (int Titles, Departure Departure) Forget(IReadOnlyCollection<int> titleIds, IReadOnlyCollection<int> goneFileIds)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var files = connection.Execute(
            $"DELETE FROM files WHERE id IN {Listed} AND missing = 1", new { ids = Json(goneFileIds) }, transaction);
        var left = connection.Query<int>(
            $"""
            UPDATE titles SET archived_at = NULL
            WHERE id IN {Listed} AND archived_at IS NOT NULL AND NOT {TitleStore.HasFile}
            RETURNING id
            """,
            new { ids = Json(titleIds) }, transaction).ToList();
        var posters = DeleteUnplaced(connection, transaction, left);
        transaction.Commit();
        return (left.Count, new Departure(files, [], posters));
    }

    /// <summary>What <see cref="Forget"/> would do to the titles.</summary>
    public AfterFiles AfterForgetting(IReadOnlyCollection<int> titleIds, IReadOnlyCollection<int> goneFileIds)
    {
        using var connection = db.Open();
        return new AfterFiles(0, connection.ExecuteScalar<int>(
            $"""
            SELECT COUNT(*) FROM titles
            WHERE id IN {Listed} AND archived_at IS NOT NULL AND {TitleStore.Unlisted}
              AND NOT EXISTS (
                SELECT 1 FROM {TitleStore.ReviewedFiles} WHERE ft.title_id = titles.id AND f.id NOT IN (SELECT value FROM json_each(@gone)))
            """,
            new { ids = Json(titleIds), gone = Json(goneFileIds) }));
    }

    /// <summary>The titles by id, with the names they show. One that is not stored is left out.</summary>
    public IReadOnlyList<MovedTitle> Named(IReadOnlyCollection<int> titleIds)
    {
        using var connection = db.Open();
        return Named(connection, null, titleIds);
    }

    // ---- What a scan did not find ----

    /// <summary>The files of the folder that are marked missing, those marked "not a movie or show" left out.</summary>
    public IReadOnlyList<MissingFile> Missing(int folderId)
    {
        using var connection = db.Open();
        return connection.Query<(long Id, string RelPath, string FirstSeen, string Parsed)>(
                "SELECT id, rel_path, first_seen, parsed_json FROM files WHERE folder_id = @folderId AND missing = 1 AND status <> 'not_media'",
                new { folderId })
            .Select(f => new MissingFile((int)f.Id, f.RelPath, FileStore.ParseTime(f.FirstSeen), ParsedJson.Deserialize(f.Parsed)))
            .ToList();
    }

    /// <summary>The paths, below the folder, of files that are there and were already known at that time.</summary>
    public IReadOnlyList<string> KnownSince(int folderId, DateTime time, int limit)
    {
        using var connection = db.Open();
        return connection.Query<string>(
            "SELECT rel_path FROM files WHERE folder_id = @folderId AND missing = 0 AND first_seen <= @time ORDER BY id LIMIT @limit",
            new { folderId, time = FileStore.FormatTime(new DateTimeOffset(time)), limit }).ToList();
    }

    /// <summary>What the names say of the files that are there and wait to be identified, or for a choice in Needs review.</summary>
    public IReadOnlyList<ParsedMedia> Waiting()
    {
        using var connection = db.Open();
        return connection.Query<string>(
                """
                SELECT parsed_json FROM files
                WHERE missing = 0 AND status IN ('pending', 'offline', 'review')
                  AND folder_id IN (SELECT id FROM folders WHERE enabled = 1)
                """)
            .Select(ParsedJson.Deserialize).ToList();
    }

    /// <summary>The drive the folder's files were last seen on. Null before one was noted.</summary>
    public string? DriveOf(int folderId)
    {
        using var connection = db.Open();
        return connection.ExecuteScalar<string?>("SELECT value FROM meta WHERE key = @key", new { key = DriveKey(folderId) });
    }

    public void NoteDrive(int folderId, string drive)
    {
        using var connection = db.Open();
        connection.Execute("INSERT OR REPLACE INTO meta(key, value) VALUES (@key, @drive)", new { key = DriveKey(folderId), drive });
    }

    private static string DriveKey(int folderId) => "drive_of_folder_" + folderId.ToString(CultureInfo.InvariantCulture);

    // ---- One transaction ----

    // As JSON, so a folder of any size fits in one parameter.
    private const string Listed = "(SELECT value FROM json_each(@ids))";

    private static string Json(IEnumerable<int> ids) => JsonSerializer.Serialize(ids);

    private string Now() => FileStore.FormatTime(_time.GetUtcNow());

    private Departure Remove(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyCollection<int> fileIds, bool archive)
    {
        if (fileIds.Count == 0) return Departure.None;

        var ids = Json(fileIds);
        // Files that wait in Needs review don't hold their title in the library, and one that had no others was never in it.
        var emptied = connection.Query<(long Id, long WasListed, long Hidden)>(
            $"""
            SELECT ft.title_id, MAX(NOT {FileStore.Waits}),
                   COALESCE(MIN(CASE WHEN NOT {FileStore.Waits} THEN COALESCE(o.hidden, 0) OR COALESCE(d.hidden, 0) END), 0)
            FROM file_titles ft JOIN files f ON f.id = ft.file_id
            LEFT JOIN file_overrides o ON o.file_id = f.id
            LEFT JOIN folder_overrides d ON d.folder_id = f.folder_id
            WHERE ft.title_id IN (SELECT title_id FROM file_titles WHERE file_id IN {Listed})
            GROUP BY ft.title_id
            HAVING MIN(ft.file_id IN {Listed} OR {FileStore.Waits}) = 1
            """,
            new { ids }, transaction).ToList();
        var removed = connection.Execute($"DELETE FROM files WHERE id IN {Listed}", new { ids }, transaction);
        var posters = DeleteUnused(connection, transaction, [.. emptied.Where(t => t.WasListed == 0).Select(t => (int)t.Id)]);
        var titles = emptied.Where(t => t.WasListed != 0).Select(t => (int)t.Id).ToList();
        if (!archive) return new Departure(removed, [], [.. posters, .. DeleteUnplaced(connection, transaction, titles)]);

        var archived = connection.Query<int>(
            $"UPDATE titles SET archived_at = @now WHERE id IN {Listed} AND archived_at IS NULL RETURNING id",
            new { ids = Json(titles), now = Now() }, transaction).ToList();
        // Its files or their folder were what was hidden, and they are gone. The title must not come into view by that.
        connection.Execute(
            $"""
            INSERT INTO title_overrides(title_id, hidden) SELECT value, 1 FROM json_each(@ids) WHERE true
            ON CONFLICT(title_id) DO UPDATE SET hidden = 1
            """,
            new { ids = Json(emptied.Where(t => t.Hidden != 0).Select(t => (int)t.Id)) }, transaction);
        return new Departure(removed, Named(connection, transaction, archived), posters);
    }

    /// <summary>
    /// Deletes the watch history of those of the titles that are in no list any more, and then the titles. Whoever calls
    /// this has said so before, which is why the history doesn't keep them here as it does in
    /// <see cref="TitleStore.DeleteUnkept"/>. A pick remembered for a folder's files still does.
    /// </summary>
    /// <returns>The posters chosen for them.</returns>
    private static List<string> DeleteUnplaced(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyCollection<int> titleIds)
    {
        const string leaving =
            $"SELECT id FROM titles WHERE id IN {Listed} AND archived_at IS NULL AND NOT {TitleStore.HasFile} AND {TitleStore.Unlisted}";
        connection.Execute(
            $"""
            DELETE FROM title_watched WHERE title_id IN ({leaving});
            DELETE FROM episode_watched WHERE episode_id IN (SELECT id FROM episodes WHERE title_id IN ({leaving}));
            """,
            new { ids = Json(titleIds) }, transaction);
        return DeleteUnused(connection, transaction, titleIds);
    }

    /// <summary>Deletes those of the titles that nothing keeps.</summary>
    /// <returns>The posters chosen for them.</returns>
    private static List<string> DeleteUnused(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyCollection<int> titleIds)
    {
        var ids = Json(titleIds);
        const string unused = $"titles.id IN {Listed} AND archived_at IS NULL AND {TitleStore.Unused}";
        var posters = connection.Query<string>(
            $"SELECT o.poster_path FROM titles JOIN title_overrides o ON o.title_id = titles.id WHERE {unused} AND o.poster_path IS NOT NULL",
            new { ids }, transaction).ToList();
        connection.Execute($"DELETE FROM titles WHERE {unused}", new { ids }, transaction);
        return posters;
    }

    private static List<MovedTitle> Named(SqliteConnection connection, SqliteTransaction? transaction, IReadOnlyCollection<int> titleIds) =>
        connection.Query<(long Id, string Name, long Hidden)>(
                $"""
                SELECT t.id, COALESCE(o.display_name, t.name), COALESCE(o.hidden, 0)
                FROM titles t LEFT JOIN title_overrides o ON o.title_id = t.id
                WHERE t.id IN {Listed}
                ORDER BY COALESCE(o.display_name, t.name) COLLATE NOCASE
                """,
                new { ids = Json(titleIds) }, transaction)
            .Select(t => new MovedTitle((int)t.Id, t.Name, t.Hidden != 0)).ToList();
}

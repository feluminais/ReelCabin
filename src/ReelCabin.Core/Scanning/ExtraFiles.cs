using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Scanning;

/// <summary>Keeps a folder's trailers and other extras (<see cref="ExtraRules"/>) out of the library, as a scan finds them.</summary>
internal static class ExtraFiles
{
    /// <summary>
    /// Sets aside the extras that are in the library, also those an earlier scan took for films, and sends back to
    /// identification one that was moved or renamed to where nothing says it is an extra. A file matched by hand stays, and
    /// so does one that was added back.
    /// </summary>
    /// <param name="videos">Every video the scan found in the folder, by relative path.</param>
    /// <returns>How many files were set aside.</returns>
    public static int SetAside(SqliteConnection connection, SqliteTransaction transaction, int folderId, IReadOnlyCollection<string> videos, string now)
    {
        var extras = ExtraRules.Find(videos);
        var rows = connection.Query<Row>(
            """
            SELECT f.id, f.rel_path AS RelPath, f.extra = 1 AS IsSetAside
            FROM files f
            WHERE f.folder_id = @folderId AND f.missing = 0
              AND CASE WHEN f.status = 'not_media' THEN f.extra = 1
                       ELSE f.extra IS NULL AND NOT EXISTS (SELECT 1 FROM file_titles WHERE file_id = f.id AND source = 'user') END
            """,
            new { folderId }, transaction).ToList();

        foreach (var row in rows.Where(r => r.IsSetAside == 1 && !ExtraRules.LooksLikeExtra(r.RelPath)))
            connection.Execute("UPDATE files SET status = 'pending', extra = NULL WHERE id = @Id", new { row.Id }, transaction);

        var found = rows.Where(r => r.IsSetAside != 1 && extras.Contains(r.RelPath)).ToList();
        foreach (var row in found)
        {
            MatchStore.SetNotMedia(connection, transaction, (int)row.Id, now);
            connection.Execute("UPDATE files SET extra = 1 WHERE id = @Id", new { row.Id }, transaction);
        }

        if (found.Count > 0) TitleStore.DeleteUnkeptProvisional(connection, transaction);
        return found.Count;
    }

    private sealed class Row
    {
        public long Id { get; set; }
        public string RelPath { get; set; } = "";
        public long? IsSetAside { get; set; }
    }
}

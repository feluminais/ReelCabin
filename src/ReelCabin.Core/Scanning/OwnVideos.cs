using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Scanning;

/// <summary>
/// Keeps videos that are no movies or shows out of the library, as a scan finds them: those in a marked folder
/// (<see cref="FolderMarks"/>), and those with a name only a camera or phone gives.
/// </summary>
internal static class OwnVideos
{
    /// <summary>
    /// Sets such files aside, also those an earlier scan let in, and sends back to identification one that was moved or
    /// renamed since to where nothing keeps it out. A file matched by hand stays, and so does one that was added back.
    /// </summary>
    /// <returns>How many files their name alone set aside, which nobody asked for.</returns>
    public static int SetAside(SqliteConnection connection, SqliteTransaction transaction, int folderId, string now)
    {
        var marks = FolderMarks.Read(connection, transaction, folderId);
        var rows = connection.Query<Row>(
            """
            SELECT f.id, f.rel_path AS RelPath, f.status = 'not_media' AS IsAside, f.extra, f.other
            FROM files f
            WHERE f.folder_id = @folderId AND f.missing = 0
              AND CASE WHEN f.status = 'not_media' THEN f.extra IN (2, 3)
                       ELSE f.extra IS NULL AND NOT EXISTS (SELECT 1 FROM file_titles WHERE file_id = f.id AND source = 'user') END
            """,
            new { folderId }, transaction).ToList();

        var (recognised, changed) = (0, false);
        foreach (var row in rows)
        {
            var wanted = FolderMarks.Judge(marks, row.RelPath);
            if (wanted is not { } aside)
            {
                if (row.IsAside == 0) continue;
                connection.Execute("UPDATE files SET status = 'pending', extra = NULL, other = 0 WHERE id = @Id", new { row.Id }, transaction);
                continue;
            }

            if (row.IsAside == 0)
            {
                MatchStore.SetNotMedia(connection, transaction, (int)row.Id, now);
                changed = true;
                if (aside.By == AsideBy.Camera) recognised++;
            }
            else if (row.Extra == aside.By && row.Other == 1 == aside.Other)
            {
                continue;
            }

            connection.Execute("UPDATE files SET extra = @By, other = @Other WHERE id = @Id", new { aside.By, aside.Other, row.Id }, transaction);
        }

        if (changed) TitleStore.DeleteUnkeptProvisional(connection, transaction);
        return recognised;
    }

    private sealed class Row
    {
        public long Id { get; set; }
        public string RelPath { get; set; } = "";
        public long IsAside { get; set; }
        public long? Extra { get; set; }
        public long Other { get; set; }
    }
}

using Dapper;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Storage;

/// <summary>
/// What each account watched, per episode (episode_watched) and per title (title_watched), kept after the files go.
/// Every write runs inside the caller's transaction, next to the progress change it follows from.
/// </summary>
internal static class WatchHistory
{
    /// <summary>
    /// The position_s a progress row keeps when it stops counting as watched: a finished one
    /// (<see cref="Playback.WatchRules.IsWatched"/>, written in SQL) goes back to 0, so the next play starts at the beginning.
    /// </summary>
    internal const string UnwatchedPosition = "CASE WHEN duration_s > 0 AND position_s * 10 >= duration_s * 9 THEN 0 ELSE position_s END";

    /// <summary>
    /// Records the files as watched: each episode a file holds whole, an episode held in parts once every part has a
    /// watched file for the account, and a movie. A mark already there keeps its time and file.
    /// </summary>
    /// <param name="at">The time of the marks, as <see cref="FileStore.FormatTime"/> text.</param>
    public static void Mark(SqliteConnection connection, SqliteTransaction transaction, int userId, IReadOnlyCollection<int> fileIds, string at)
    {
        var rows = fileIds.Select(fileId => new { userId, fileId, at }).ToList();
        connection.Execute(
            """
            INSERT INTO episode_watched(user_id, episode_id, watched_at, via_file_id)
            SELECT @userId, fe.episode_id, @at, @fileId FROM file_episodes fe
            WHERE fe.file_id = @fileId
              AND (fe.part IS NULL
                   OR (SELECT COUNT(DISTINCT a.part) FROM file_episodes a
                       WHERE a.episode_id = fe.episode_id AND a.part IS NOT NULL)
                    = (SELECT COUNT(DISTINCT a.part) FROM file_episodes a
                       JOIN progress p ON p.file_id = a.file_id AND p.user_id = @userId AND p.watched = 1
                       WHERE a.episode_id = fe.episode_id AND a.part IS NOT NULL))
            ON CONFLICT DO NOTHING
            """,
            rows, transaction);
        connection.Execute(
            """
            INSERT INTO title_watched(user_id, title_id, watched_at, via_file_id)
            SELECT @userId, ft.title_id, @at, @fileId FROM file_titles ft JOIN titles t ON t.id = ft.title_id
            WHERE ft.file_id = @fileId AND t.kind = 'movie'
            ON CONFLICT DO NOTHING
            """,
            rows, transaction);
    }

    // The files an unwatch through @fileId speaks for: itself, every file of an episode it holds whole, and every
    // file of its movie.
    private const string SameEpisodeOrMovie =
        """
        SELECT other.file_id FROM file_episodes mine JOIN file_episodes other ON other.episode_id = mine.episode_id
        WHERE mine.file_id = @fileId AND mine.part IS NULL
        UNION
        SELECT other.file_id FROM file_titles mine
        JOIN titles t ON t.id = mine.title_id AND t.kind = 'movie'
        JOIN file_titles other ON other.title_id = mine.title_id
        WHERE mine.file_id = @fileId
        UNION
        SELECT @fileId
        """;

    /// <summary>
    /// The other files an unwatch through these takes the flag off too: the files of an episode one of them holds
    /// whole, and of its movie. Unwatching one part leaves the other parts alone.
    /// </summary>
    public static IReadOnlyList<int> OtherFiles(
        SqliteConnection connection, SqliteTransaction transaction, IReadOnlyCollection<int> fileIds) =>
        [.. fileIds.SelectMany(fileId => connection.Query<int>(SameEpisodeOrMovie, new { fileId }, transaction))
            .Distinct().Except(fileIds)];

    /// <summary>
    /// Takes back the marks of the episodes and the movie the files hold. A file of them still watched after the
    /// unwatch, its flag newer than the unwatch, marks them again at the time of its flag, the earliest first, as the
    /// marks stand when the reports arrive in time order.
    /// </summary>
    public static void Unmark(SqliteConnection connection, SqliteTransaction transaction, int userId, IReadOnlyCollection<int> fileIds)
    {
        var rows = fileIds.Select(fileId => new { userId, fileId }).ToList();
        connection.Execute(
            """
            DELETE FROM episode_watched
            WHERE user_id = @userId AND episode_id IN (SELECT episode_id FROM file_episodes WHERE file_id = @fileId)
            """,
            rows, transaction);
        connection.Execute(
            """
            DELETE FROM title_watched
            WHERE user_id = @userId AND title_id IN (
                SELECT ft.title_id FROM file_titles ft JOIN titles t ON t.id = ft.title_id
                WHERE ft.file_id = @fileId AND t.kind = 'movie')
            """,
            rows, transaction);

        var stillWatched = rows.SelectMany(row => connection.Query<(int FileId, string At)>(
            $"""
            SELECT file_id, watched_at FROM progress
            WHERE user_id = @userId AND watched = 1 AND file_id IN ({SameEpisodeOrMovie})
            """,
            row, transaction));
        foreach (var (fileId, at) in stillWatched.Distinct().OrderBy(file => file.At, StringComparer.Ordinal))
            Mark(connection, transaction, userId, [fileId], at);
    }

    /// <summary>
    /// Brings the marks in line with the file's new match. A mark the file gave an episode or movie it no longer holds
    /// passes to another watched file of the account that holds it whole, or goes. Each account that watched the file
    /// then has the episodes and movie it holds now marked, at the time of the file's earlier marks (else of its last
    /// play, else <paramref name="now"/>). Marks with no file (a show's own mark), and marks of what the file still holds,
    /// stay as they are.
    /// </summary>
    /// <param name="now">The time to mark at when the file has neither, as <see cref="FileStore.FormatTime"/> text.</param>
    public static void FollowFile(SqliteConnection connection, SqliteTransaction transaction, int fileId, string now)
    {
        var watchedBy = connection.Query<(long UserId, string? At)>(
            """
            SELECT p.user_id,
                   COALESCE((SELECT MIN(m.watched_at) FROM (
                                SELECT user_id, watched_at FROM episode_watched WHERE via_file_id = @fileId
                                UNION ALL
                                SELECT user_id, watched_at FROM title_watched WHERE via_file_id = @fileId) m
                             WHERE m.user_id = p.user_id),
                            p.last_played)
            FROM progress p WHERE p.file_id = @fileId AND p.watched = 1
            """,
            new { fileId }, transaction).ToList();

        connection.Execute(
            """
            DELETE FROM episode_watched
            WHERE via_file_id = @fileId
              AND episode_id NOT IN (SELECT episode_id FROM file_episodes WHERE file_id = @fileId)
              AND NOT EXISTS (SELECT 1 FROM file_episodes fe
                              JOIN progress p ON p.file_id = fe.file_id AND p.user_id = episode_watched.user_id AND p.watched = 1
                              WHERE fe.episode_id = episode_watched.episode_id AND fe.part IS NULL AND fe.file_id <> @fileId);
            UPDATE episode_watched SET via_file_id = (
                SELECT fe.file_id FROM file_episodes fe
                JOIN progress p ON p.file_id = fe.file_id AND p.user_id = episode_watched.user_id AND p.watched = 1
                WHERE fe.episode_id = episode_watched.episode_id AND fe.part IS NULL AND fe.file_id <> @fileId
                ORDER BY fe.file_id LIMIT 1)
            WHERE via_file_id = @fileId AND episode_id NOT IN (SELECT episode_id FROM file_episodes WHERE file_id = @fileId);

            DELETE FROM title_watched
            WHERE via_file_id = @fileId
              AND title_id NOT IN (SELECT title_id FROM file_titles WHERE file_id = @fileId)
              AND NOT EXISTS (SELECT 1 FROM file_titles ft
                              JOIN progress p ON p.file_id = ft.file_id AND p.user_id = title_watched.user_id AND p.watched = 1
                              WHERE ft.title_id = title_watched.title_id AND ft.file_id <> @fileId);
            UPDATE title_watched SET via_file_id = (
                SELECT ft.file_id FROM file_titles ft
                JOIN progress p ON p.file_id = ft.file_id AND p.user_id = title_watched.user_id AND p.watched = 1
                WHERE ft.title_id = title_watched.title_id AND ft.file_id <> @fileId
                ORDER BY ft.file_id LIMIT 1)
            WHERE via_file_id = @fileId AND title_id NOT IN (SELECT title_id FROM file_titles WHERE file_id = @fileId);
            """,
            new { fileId }, transaction);

        foreach (var (userId, at) in watchedBy)
        {
            Mark(connection, transaction, (int)userId, [fileId], at ?? now);
        }
    }
}

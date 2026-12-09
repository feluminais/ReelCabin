using System.Globalization;
using System.Text.Json.Serialization;
using ReelCabin.Core.Playback;
using Dapper;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Storage;

/// <param name="LastPlayed">When the file was last played, in UTC.</param>
public sealed record Progress(int FileId, double PositionS, double DurationS, bool Watched, DateTime LastPlayed);

/// <summary>One report of where a player got to.</summary>
/// <param name="DurationS">0 means "unknown" and keeps the stored one.</param>
/// <param name="Watched">Null keeps the stored flag.</param>
/// <param name="At">When the report was made, by the reporting device's clock.</param>
/// <remarks>Only <see cref="Watched"/> may be left out of the JSON: a position left out would bind to 0 and clear the saved one.</remarks>
public sealed record ProgressEntry(
    [property: JsonRequired] double PositionS,
    [property: JsonRequired] double DurationS,
    bool? Watched,
    [property: JsonRequired] DateTimeOffset At)
{
    /// <summary>Longer than any video. A position comes from another PC, and past this it would overflow the clock text that shows it.</summary>
    public const double MaxSeconds = 10 * 24 * 60 * 60;
}

/// <summary>
/// Where each file was left, and whether it was played to the end. Whether an episode or a title is watched is kept by
/// <see cref="WatchHistory"/>, which every change of the watched flag here updates in the same transaction. Any thread
/// may call these.
/// </summary>
public sealed class ProgressStore(LibraryDatabase db, TimeProvider? timeProvider = null)
{
    private const int SqliteConstraintForeignKey = 787;

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public Progress? Get(int userId, int fileId)
    {
        using var connection = db.Open();
        return connection.QuerySingleOrDefault<Row>(
            "SELECT file_id AS FileId, position_s AS PositionS, duration_s AS DurationS, watched AS Watched, " +
            "last_played AS LastPlayed FROM progress WHERE user_id = @userId AND file_id = @fileId", new { userId, fileId })?.ToProgress();
    }

    /// <summary>Where playing the file again starts for the account, in seconds: where it was left, or 0 once it is watched.</summary>
    public double ResumeS(int userId, int fileId) => Get(userId, fileId) is { Watched: false } saved ? saved.PositionS : 0;

    /// <summary>
    /// Stores where the file was left and stamps it as just played. The watched flag is kept as it is. A duration
    /// of 0 means "unknown" and keeps the stored one.
    /// </summary>
    public void Save(int userId, int fileId, double positionS, double durationS)
    {
        using var connection = db.Open();
        connection.Execute(
            """
            INSERT INTO progress(user_id, file_id, position_s, duration_s, watched, last_played, updated_at)
            VALUES (@userId, @fileId, @positionS, @durationS, 0, @now, @now)
            ON CONFLICT(user_id, file_id) DO UPDATE SET
                position_s = excluded.position_s,
                duration_s = CASE WHEN excluded.duration_s > 0 THEN excluded.duration_s ELSE progress.duration_s END,
                last_played = excluded.last_played,
                updated_at = excluded.updated_at
            """,
            new { userId, fileId, positionS, durationS, now = Now() });
    }

    /// <summary>
    /// Marks the file watched or unwatched, keeping its position. The one position unwatched forgets is a finished one
    /// (<see cref="WatchRules.IsWatched"/>), so the next play starts at the beginning instead of the end.
    /// </summary>
    public void SetWatched(int userId, int fileId, bool watched) => SetWatched(userId, [fileId], watched);

    /// <summary>
    /// All of them or none, so a failure can't leave half a show marked. <paramref name="showIds"/> are shows whose own
    /// mark is set or cleared in the same step (see <see cref="SetShowWatched"/>).
    /// </summary>
    public void SetWatched(int userId, IReadOnlyCollection<int> fileIds, bool watched, IReadOnlyCollection<int>? showIds = null)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        var now = Now();
        if (showIds is { Count: > 0 })
        {
            // A show already marked keeps the time of its mark.
            var sql = watched
                ? "INSERT INTO title_watched(user_id, title_id, watched_at) VALUES (@userId, @titleId, @now) ON CONFLICT DO NOTHING"
                : "DELETE FROM title_watched WHERE user_id = @userId AND title_id = @titleId";
            connection.Execute(sql, showIds.Select(titleId => new { userId, titleId, now }), transaction);
        }

        foreach (var fileId in fileIds)
        {
            if (watched)
            {
                connection.Execute(
                    """
                    INSERT INTO progress(user_id, file_id, position_s, duration_s, watched, last_played, updated_at)
                    VALUES (@userId, @fileId, 0, 0, 1, @now, @now)
                    ON CONFLICT(user_id, file_id) DO UPDATE SET watched = 1, updated_at = @now
                    """,
                    new { userId, fileId, now },
                    transaction);
            }
            else
            {
                connection.Execute(
                    $"""
                    UPDATE progress SET watched = 0, position_s = {WatchHistory.UnwatchedPosition}, updated_at = @now
                    WHERE user_id = @userId AND file_id = @fileId
                    """,
                    new { userId, fileId, now },
                    transaction);
            }
        }

        if (watched) WatchHistory.Mark(connection, transaction, userId, fileIds, now);
        else WatchHistory.Unmark(connection, transaction, userId, fileIds);
        transaction.Commit();
    }

    /// <summary>
    /// Sets or clears the watched mark of a whole show. The progress of its episodes is not touched, so clearing the mark
    /// gives back what was there before it.
    /// </summary>
    public void SetShowWatched(int userId, int titleId, bool watched) => SetWatched(userId, [], watched, [titleId]);

    /// <summary>
    /// Forgets that the file was watched and where it was left, and unmarks what it holds as
    /// <see cref="SetWatched(int, int, bool)"/> does. Its length and when it was last played stay.
    /// </summary>
    public void ResetProgress(int userId, int fileId)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        connection.Execute(
            "UPDATE progress SET watched = 0, position_s = 0, updated_at = @now WHERE user_id = @userId AND file_id = @fileId",
            new { userId, fileId, now = Now() }, transaction);
        WatchHistory.Unmark(connection, transaction, userId, [fileId]);
        transaction.Commit();
    }

    /// <summary>
    /// Stores an entry unless a newer one is already there, so devices settle by the newest time however their reports
    /// arrive. A time ahead of this clock counts as now: taken as given, a phone an hour fast would beat every honest
    /// entry for that hour. A tie goes to the later arrival, which two reports from such a phone can be.
    /// </summary>
    /// <returns>Whether the entry was stored.</returns>
    /// <exception cref="ArgumentException">The file or the user doesn't exist.</exception>
    public bool SaveIfNewer(int userId, int fileId, ProgressEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var now = _time.GetUtcNow();
        var at = FileStore.FormatTime(entry.At < now ? entry.At : now);
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        try
        {
            var stored = connection.Execute(
                """
                INSERT INTO progress(user_id, file_id, position_s, duration_s, watched, last_played, updated_at)
                VALUES (@userId, @fileId, @positionS, @durationS, COALESCE(@watched, 0), @at, @at)
                ON CONFLICT(user_id, file_id) DO UPDATE SET
                    position_s = excluded.position_s,
                    duration_s = CASE WHEN excluded.duration_s > 0 THEN excluded.duration_s ELSE progress.duration_s END,
                    watched = COALESCE(@watched, progress.watched),
                    last_played = excluded.last_played,
                    updated_at = excluded.updated_at
                WHERE COALESCE(progress.updated_at, progress.last_played) IS NULL
                   OR excluded.updated_at >= COALESCE(progress.updated_at, progress.last_played)
                """,
                new
                {
                    userId,
                    fileId,
                    positionS = entry.PositionS,
                    durationS = entry.DurationS,
                    watched = entry.Watched,
                    at,
                },
                transaction) > 0;
            // A report that loses to a newer one changes no mark.
            if (stored && entry.Watched is { } watched)
            {
                if (watched) WatchHistory.Mark(connection, transaction, userId, [fileId], at);
                else WatchHistory.Unmark(connection, transaction, userId, [fileId]);
            }

            transaction.Commit();
            return stored;
        }
        catch (Exception e) when (IsUnknownFile(e))
        {
            throw new ArgumentException($"There is no file {fileId} for this user to save.", nameof(fileId), e);
        }
    }

    /// <summary>
    /// Marks the file watched or unwatched unless a newer progress change is already stored. Used for queued watched-only
    /// reports from remote devices so a delayed mark cannot undo a later play, edit or reset.
    /// </summary>
    /// <returns>Whether the mark was applied.</returns>
    /// <exception cref="ArgumentException">The file or the user doesn't exist.</exception>
    public bool SetWatchedIfNewer(int userId, int fileId, bool watched, DateTimeOffset at)
    {
        var now = _time.GetUtcNow();
        var stamped = FileStore.FormatTime(at < now ? at : now);
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        try
        {
            bool stored;
            if (watched)
            {
                stored = connection.Execute(
                    """
                    INSERT INTO progress(user_id, file_id, position_s, duration_s, watched, last_played, updated_at)
                    VALUES (@userId, @fileId, 0, 0, 1, @at, @at)
                    ON CONFLICT(user_id, file_id) DO UPDATE SET
                        watched = 1,
                        updated_at = @at
                    WHERE COALESCE(progress.updated_at, progress.last_played) IS NULL
                       OR @at >= COALESCE(progress.updated_at, progress.last_played)
                    """,
                    new { userId, fileId, at = stamped },
                    transaction) > 0;
                if (stored) WatchHistory.Mark(connection, transaction, userId, [fileId], stamped);
            }
            else
            {
                var updated = connection.Execute(
                    $"""
                    UPDATE progress SET watched = 0, position_s = {WatchHistory.UnwatchedPosition}, updated_at = @at
                    WHERE user_id = @userId AND file_id = @fileId
                      AND (COALESCE(updated_at, last_played) IS NULL OR @at >= COALESCE(updated_at, last_played))
                    """,
                    new { userId, fileId, at = stamped },
                    transaction);
                stored = updated > 0 || connection.ExecuteScalar<int>(
                    "SELECT COUNT(*) FROM progress WHERE user_id = @userId AND file_id = @fileId",
                    new { userId, fileId },
                    transaction) == 0;
                if (stored) WatchHistory.Unmark(connection, transaction, userId, [fileId]);
            }

            transaction.Commit();
            return stored;
        }
        catch (Exception e) when (IsUnknownFile(e))
        {
            throw new ArgumentException($"There is no file {fileId} for this user to save.", nameof(fileId), e);
        }
    }

    /// <summary>
    /// Whether a save failed because its file or user has gone, which only the write can find out when it goes at the
    /// moment a request gets here. <see cref="SetWatched"/> lets this exception through for callers that handle every
    /// database failure alike.
    /// </summary>
    public static bool IsUnknownFile(Exception exception) => exception is SqliteException { SqliteExtendedErrorCode: SqliteConstraintForeignKey };

    /// <summary>
    /// Takes the title off Recently added until a file of it is added after <paramref name="addedAt"/>. Nothing else
    /// about the title changes.
    /// </summary>
    public void DismissRecent(int userId, int titleId, DateTime addedAt)
    {
        using var connection = db.Open();
        connection.Execute(
            """
            INSERT INTO recent_dismissed(user_id, title_id, added_at) VALUES (@userId, @titleId, @addedAt)
            ON CONFLICT(user_id, title_id) DO UPDATE SET added_at = excluded.added_at
            """,
            new { userId, titleId, addedAt = FileStore.FormatTime(new DateTimeOffset(DateTime.SpecifyKind(addedAt, DateTimeKind.Utc))) });
    }

    /// <summary>Takes back <see cref="DismissRecent"/>: the title is on Recently added again.</summary>
    public void RestoreRecent(int userId, int titleId)
    {
        using var connection = db.Open();
        connection.Execute("DELETE FROM recent_dismissed WHERE user_id = @userId AND title_id = @titleId", new { userId, titleId });
    }

    /// <summary>
    /// Forgets all the account watched of these titles, as if none was ever played: the watched flag and place of
    /// each of their files, a show's own mark, and the marks of episodes and movies, those with no file now included.
    /// When each file was last played stays, as <see cref="ResetProgress"/> keeps it.
    /// </summary>
    public void ResetTitles(int userId, IReadOnlyCollection<int> titleIds)
    {
        if (titleIds.Count == 0) return;

        var now = Now();
        var rows = titleIds.Distinct().Select(titleId => new { userId, titleId, now }).ToList();
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        connection.Execute(
            """
            UPDATE progress SET watched = 0, position_s = 0, updated_at = @now
            WHERE user_id = @userId AND file_id IN (SELECT file_id FROM file_titles WHERE title_id = @titleId)
            """,
            rows, transaction);
        connection.Execute(
            """
            DELETE FROM episode_watched
            WHERE user_id = @userId AND episode_id IN (SELECT id FROM episodes WHERE title_id = @titleId)
            """,
            rows, transaction);
        connection.Execute("DELETE FROM title_watched WHERE user_id = @userId AND title_id = @titleId", rows, transaction);
        transaction.Commit();
    }

    /// <summary>The ids of the episodes the account watched, in order.</summary>
    public IReadOnlyList<int> WatchedEpisodeIds(int userId)
    {
        using var connection = db.Open();
        return connection.Query<int>(
            "SELECT episode_id FROM episode_watched WHERE user_id = @userId ORDER BY episode_id", new { userId }).ToList();
    }

    private string Now() => FileStore.FormatTime(_time.GetUtcNow());

    private sealed class Row
    {
        public long FileId { get; set; }
        public double PositionS { get; set; }
        public double DurationS { get; set; }
        public long Watched { get; set; }
        public string? LastPlayed { get; set; }

        public Progress ToProgress() => new(
            (int)FileId, PositionS, DurationS, Watched != 0,
            LastPlayed is null
                ? DateTime.MinValue
                : DateTime.Parse(LastPlayed, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
    }
}

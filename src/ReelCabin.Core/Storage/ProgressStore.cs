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
/// <remarks>
/// Devices report at their own pace, and one that was offline sends what it did hours late. Each field therefore
/// settles on its own, by the newest report that states it: the position (with when the file was last played), the
/// watched flag and the duration. A report that leaves a field out (a player's position says nothing of watched, a
/// duration not yet known is 0) neither changes it nor blocks an older report that states it. A mark with no position
/// leaves the position alone. A file never played that is only marked gets the time of its earliest mark as when it was
/// last played. An unwatch newer than the stored position sends a finished position back to 0, whichever of the two
/// arrives first, so the next play starts at the beginning.
/// <para>
/// One case still depends on arrival: the newest position came with no duration, an unwatch is newer, and older
/// reports disagree on the duration. Played to 50 min on a phone that did not know the length yet, then unwatched, and
/// two older reports, the first saying 52 min and a later one 100 min, arrive in that order: for a moment 50 of 52 min
/// counts as finished, so the place goes back to 0, where the other order keeps 50 min. The reset is a write, and
/// undoing it would need the place kept twice.
/// </para>
/// </remarks>
public sealed class ProgressStore(LibraryDatabase db, TimeProvider? timeProvider = null)
{
    private const int SqliteConstraintForeignKey = 787;

    // A mark of a file never played tells when it was last played too. Several marks keep the earliest, as one
    // after another in time order would. A played file keeps the time of its play.
    private const string MarkSetsLastPlayed =
        "progress.last_played IS NULL OR (progress.updated_at IS NULL AND @at < progress.last_played)";

    /// <summary>
    /// SQL that is false for a row an unwatch or a reset left on a file never played (no place, not watched, never
    /// played). Such a row only holds the times the merge needs, and readers see the file as having no progress, as
    /// before the row existed.
    /// </summary>
    internal const string ShowsProgress = "(last_played IS NOT NULL OR watched <> 0 OR position_s <> 0)";

    // A reset states the position (0) and the flag (unwatched) at once.
    private const string ResetSet =
        "watched = 0, position_s = 0, updated_at = @now, watched_at = @now, unwatched_at = @now";

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public Progress? Get(int userId, int fileId)
    {
        using var connection = db.Open();
        return connection.QuerySingleOrDefault<Row>(
            "SELECT file_id AS FileId, position_s AS PositionS, duration_s AS DurationS, watched AS Watched, " +
            "last_played AS LastPlayed FROM progress WHERE user_id = @userId AND file_id = @fileId AND " + ShowsProgress,
            new { userId, fileId })?.ToProgress();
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
            INSERT INTO progress(user_id, file_id, position_s, duration_s, watched, last_played, updated_at,
                                 duration_at)
            VALUES (@userId, @fileId, @positionS, @durationS, 0, @now, @now, CASE WHEN @durationS > 0 THEN @now END)
            ON CONFLICT(user_id, file_id) DO UPDATE SET
                position_s = excluded.position_s,
                duration_s = CASE WHEN excluded.duration_s > 0 THEN excluded.duration_s ELSE progress.duration_s END,
                duration_at = CASE WHEN excluded.duration_s > 0 THEN excluded.duration_at ELSE progress.duration_at END,
                last_played = excluded.last_played,
                updated_at = excluded.updated_at
            """,
            new { userId, fileId, positionS, durationS, now = Now() });
    }

    /// <summary>
    /// Marks the file watched or unwatched, keeping its position. The one position unwatched forgets is a finished one
    /// (<see cref="WatchRules.IsWatched"/>), so the next play starts at the beginning instead of the end. An unwatch of
    /// a file with no progress yet leaves a row that shows nothing, so an older report that arrives later loses to it.
    /// </summary>
    public void SetWatched(int userId, int fileId, bool watched) => SetWatched(userId, [fileId], watched);

    /// <summary>
    /// All of them or none, so a failure can't leave half a show marked. <paramref name="titleIds"/> are the titles whose
    /// own mark is set or cleared in the same step: shows (see <see cref="SetShowWatched"/>), and movies with no file.
    /// </summary>
    public void SetWatched(int userId, IReadOnlyCollection<int> fileIds, bool watched, IReadOnlyCollection<int>? titleIds = null)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        var now = Now();
        if (titleIds is { Count: > 0 })
        {
            // A title already marked keeps the time of its mark.
            var sql = watched
                ? "INSERT INTO title_watched(user_id, title_id, watched_at) VALUES (@userId, @titleId, @now) ON CONFLICT DO NOTHING"
                : "DELETE FROM title_watched WHERE user_id = @userId AND title_id = @titleId";
            connection.Execute(sql, titleIds.Select(titleId => new { userId, titleId, now }), transaction);
        }

        // Made here and now, so the mark is the newest there is.
        foreach (var fileId in fileIds)
            StoreMark(connection, transaction, userId, fileId, watched, now, onlyIfNewer: false);

        if (watched) WatchHistory.Mark(connection, transaction, userId, fileIds, now);
        else Unwatch(connection, transaction, userId, fileIds, now, tookIt: true);
        transaction.Commit();
    }

    /// <summary>
    /// Sets or clears the watched mark of a whole show. The progress of its episodes is not touched, so clearing the mark
    /// gives back what was there before it.
    /// </summary>
    public void SetShowWatched(int userId, int titleId, bool watched) => SetWatched(userId, [], watched, [titleId]);

    /// <summary>
    /// Forgets that the file was watched and where it was left, and unmarks what it holds as
    /// <see cref="SetWatched(int, int, bool)"/> does. Its length and when it was last played stay. A file with no
    /// progress yet gets a row that shows nothing, so a report from before the reset that arrives later loses to it.
    /// </summary>
    public void ResetProgress(int userId, int fileId)
    {
        var now = Now();
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        connection.Execute(
            $"""
            INSERT INTO progress(user_id, file_id, position_s, duration_s, watched, last_played, updated_at,
                                 watched_at, unwatched_at)
            VALUES (@userId, @fileId, 0, 0, 0, NULL, @now, @now, @now)
            ON CONFLICT(user_id, file_id) DO UPDATE SET {ResetSet}
            """,
            new { userId, fileId, now }, transaction);
        Unwatch(connection, transaction, userId, [fileId], now, tookIt: true);
        transaction.Commit();
    }

    /// <summary>
    /// Merges a report from a device into what is stored, field by field (see the class remarks), so devices settle
    /// the same however their reports arrive. A time ahead of this clock counts as now: taken as given, a phone an hour
    /// fast would beat every honest report for that hour. A tie goes to the later arrival, which two reports from such
    /// a phone can be.
    /// </summary>
    /// <returns>
    /// Whether any of it was stored, on this file or, for an unwatch, on another file of what it holds. The watched
    /// flag may stay as it was while the position moves.
    /// </returns>
    /// <exception cref="ArgumentException">The file or the user doesn't exist.</exception>
    public bool SaveIfNewer(int userId, int fileId, ProgressEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var at = Stamp(entry.At);
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        try
        {
            const string position = "progress.updated_at IS NULL OR @at >= progress.updated_at";
            const string duration = "@durationS > 0 AND (progress.duration_at IS NULL OR @at >= progress.duration_at)";
            const string watched =
                "@watched IS NOT NULL AND (progress.watched_at IS NULL OR @at >= progress.watched_at)";
            const string unwatch = "@watched = 0 AND (progress.unwatched_at IS NULL OR @at > progress.unwatched_at)";
            var stored = connection.Query<string?>(
                $"""
                INSERT INTO progress(user_id, file_id, position_s, duration_s, watched, last_played, updated_at,
                                     watched_at, duration_at, unwatched_at)
                VALUES (@userId, @fileId, @positionS, @durationS, COALESCE(@watched, 0), @at, @at,
                        CASE WHEN @watched IS NOT NULL THEN @at END, CASE WHEN @durationS > 0 THEN @at END,
                        CASE WHEN @watched = 0 THEN @at END)
                ON CONFLICT(user_id, file_id) DO UPDATE SET
                    position_s = CASE WHEN {position} THEN excluded.position_s ELSE progress.position_s END,
                    last_played = CASE WHEN {position} THEN @at ELSE progress.last_played END,
                    updated_at = CASE WHEN {position} THEN @at ELSE progress.updated_at END,
                    duration_s = CASE WHEN {duration} THEN excluded.duration_s ELSE progress.duration_s END,
                    duration_at = CASE WHEN {duration} THEN @at ELSE progress.duration_at END,
                    watched = CASE WHEN {watched} THEN @watched ELSE progress.watched END,
                    watched_at = CASE WHEN {watched} THEN @at ELSE progress.watched_at END,
                    unwatched_at = CASE WHEN {unwatch} THEN @at ELSE progress.unwatched_at END
                WHERE {position} OR {duration} OR {watched} OR {unwatch}
                RETURNING watched_at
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
                transaction).ToList();
            // The report's own position is what its device held after its own unwatch, so only a newer one resets it.
            if (stored.Count > 0)
                ForgetFinishedPosition(connection, transaction, userId, fileId, arrivingUnwatch: null);

            // The flag a report lost on marks nothing. An unwatch still speaks for the other files of what it holds.
            var tookFlag = stored.Count > 0 && stored[0] == at;
            var changed = stored.Count > 0;
            if (entry.Watched == true && tookFlag) WatchHistory.Mark(connection, transaction, userId, [fileId], at);
            if (entry.Watched == false) changed |= Unwatch(connection, transaction, userId, [fileId], at, tookFlag);

            transaction.Commit();
            return changed;
        }
        catch (Exception e) when (IsUnknownFile(e))
        {
            throw new ArgumentException($"There is no file {fileId} for this user to save.", nameof(fileId), e);
        }
    }

    /// <summary>
    /// Marks the file watched or unwatched unless a newer statement of the flag is already stored. Used for queued
    /// watched-only reports from remote devices, so a delayed mark cannot undo a later mark or reset. A play since then
    /// says nothing of the flag and doesn't block it. Times are taken as in <see cref="SaveIfNewer"/>.
    /// </summary>
    /// <returns>Whether the mark was applied, for an unwatch on this file or another file of what it holds.</returns>
    /// <exception cref="ArgumentException">The file or the user doesn't exist.</exception>
    public bool SetWatchedIfNewer(int userId, int fileId, bool watched, DateTimeOffset at)
    {
        var stamped = Stamp(at);
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        try
        {
            var applied = StoreMark(connection, transaction, userId, fileId, watched, stamped, onlyIfNewer: true);
            if (watched && applied) WatchHistory.Mark(connection, transaction, userId, [fileId], stamped);
            if (!watched) applied = Unwatch(connection, transaction, userId, [fileId], stamped, applied);

            transaction.Commit();
            return applied;
        }
        catch (Exception e) when (IsUnknownFile(e))
        {
            throw new ArgumentException($"There is no file {fileId} for this user to save.", nameof(fileId), e);
        }
    }

    /// <summary>
    /// Stores a watched or unwatched statement made at <paramref name="at"/>, leaving the position as it is except that
    /// an unwatch newer than a finished position sends it back to 0. A file with no progress yet gets a row, so the
    /// statement still counts against an older report that arrives after it. Marks of episodes and titles are the
    /// caller's.
    /// </summary>
    /// <param name="onlyIfNewer">False for a statement made here and now: no stored one can be newer.</param>
    /// <returns>Whether the flag took this statement.</returns>
    private static bool StoreMark(
        SqliteConnection connection, SqliteTransaction transaction, int userId, int fileId, bool watched, string at,
        bool onlyIfNewer)
    {
        var wins = onlyIfNewer ? "progress.watched_at IS NULL OR @at >= progress.watched_at" : "1";
        var sql = watched
            ? $"""
               INSERT INTO progress(user_id, file_id, position_s, duration_s, watched, last_played, watched_at)
               VALUES (@userId, @fileId, 0, 0, 1, @at, @at)
               ON CONFLICT(user_id, file_id) DO UPDATE SET
                   watched = CASE WHEN {wins} THEN 1 ELSE progress.watched END,
                   watched_at = CASE WHEN {wins} THEN @at ELSE progress.watched_at END,
                   last_played = CASE WHEN {MarkSetsLastPlayed} THEN @at ELSE progress.last_played END
               WHERE {wins} OR {MarkSetsLastPlayed}
               RETURNING watched_at
               """
            : $"""
               INSERT INTO progress(user_id, file_id, position_s, duration_s, watched, watched_at, unwatched_at)
               VALUES (@userId, @fileId, 0, 0, 0, @at, @at)
               ON CONFLICT(user_id, file_id) DO UPDATE SET
                   watched = CASE WHEN {wins} THEN 0 ELSE progress.watched END,
                   watched_at = CASE WHEN {wins} THEN @at ELSE progress.watched_at END,
                   unwatched_at = MAX(COALESCE(progress.unwatched_at, @at), @at)
               RETURNING watched_at
               """;
        var applied = connection.Query<string?>(sql, new { userId, fileId, at }, transaction).SingleOrDefault() == at;
        if (!watched) ForgetFinishedPosition(connection, transaction, userId, fileId, arrivingUnwatch: at);
        return applied;
    }

    /// <summary>
    /// Applies an unwatch made at <paramref name="at"/> to the other files of what these hold
    /// (<see cref="WatchHistory.OtherFiles"/>) by the rule each file's own flag follows, then takes back the marks if
    /// any flag took it. The files themselves are stored already.
    /// </summary>
    /// <param name="tookIt">Whether the flag of these files took the unwatch.</param>
    /// <returns>Whether any flag took it.</returns>
    private static bool Unwatch(
        SqliteConnection connection, SqliteTransaction transaction, int userId, IReadOnlyCollection<int> fileIds,
        string at, bool tookIt)
    {
        foreach (var other in WatchHistory.OtherFiles(connection, transaction, fileIds))
            tookIt |= StoreMark(connection, transaction, userId, other, watched: false, at, onlyIfNewer: true);
        if (tookIt) WatchHistory.Unmark(connection, transaction, userId, fileIds);
        return tookIt;
    }

    /// <summary>
    /// Sends a finished position back to 0 when an unwatch is newer than it. Checked after every write that can change
    /// the position, the duration or the newest unwatch, so the outcome doesn't depend on which came first. At equal
    /// times the later arrival wins, as everywhere in the merge: <paramref name="arrivingUnwatch"/>, the time of an
    /// unwatch arriving now, also counts against a position of the same time. A stored one at that time came with the
    /// position or before it.
    /// </summary>
    private static void ForgetFinishedPosition(
        SqliteConnection connection, SqliteTransaction transaction, int userId, int fileId, string? arrivingUnwatch) =>
        connection.Execute(
            $"""
            UPDATE progress SET position_s = {WatchHistory.UnwatchedPosition}
            WHERE user_id = @userId AND file_id = @fileId
              AND (unwatched_at > updated_at OR @arrivingUnwatch >= updated_at)
            """,
            new { userId, fileId, arrivingUnwatch }, transaction);

    private string Stamp(DateTimeOffset at)
    {
        var now = _time.GetUtcNow();
        return FileStore.FormatTime(at < now ? at : now);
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
    /// Takes the title off Continue watching until it is played after <paramref name="playedAt"/>. Its positions and
    /// watched marks stay.
    /// </summary>
    public void DismissContinue(int userId, int titleId, DateTime playedAt)
    {
        using var connection = db.Open();
        connection.Execute(
            """
            INSERT INTO continue_dismissed(user_id, title_id, played_at) VALUES (@userId, @titleId, @playedAt)
            ON CONFLICT(user_id, title_id) DO UPDATE SET played_at = excluded.played_at
            """,
            new { userId, titleId, playedAt = FileStore.FormatTime(new DateTimeOffset(DateTime.SpecifyKind(playedAt, DateTimeKind.Utc))) });
    }

    /// <summary>Takes back <see cref="DismissContinue"/>: the title is on Continue watching again.</summary>
    public void RestoreContinue(int userId, int titleId)
    {
        using var connection = db.Open();
        connection.Execute("DELETE FROM continue_dismissed WHERE user_id = @userId AND title_id = @titleId", new { userId, titleId });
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
        // Files never played get a row that shows nothing, as in ResetProgress.
        connection.Execute(
            $"""
            INSERT INTO progress(user_id, file_id, position_s, duration_s, watched, last_played, updated_at,
                                 watched_at, unwatched_at)
            SELECT @userId, file_id, 0, 0, 0, NULL, @now, @now, @now FROM file_titles WHERE title_id = @titleId
            ON CONFLICT(user_id, file_id) DO UPDATE SET {ResetSet}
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
                : FileStore.ParseTime(LastPlayed));
    }
}

using Dapper;
using ReelCabin.Core.Players;

namespace ReelCabin.Core.Storage;

/// <summary>Per-title audio and subtitle overrides. A row exists only when at least one preference is set.</summary>
public sealed class TitleTracksStore(LibraryDatabase db)
{
    public PlaybackTracks? Get(int titleId)
    {
        using var connection = db.Open();
        var row = connection.QuerySingleOrDefault<Row>(
            "SELECT audio_language AS AudioLanguage, subtitles AS Subtitles FROM title_tracks WHERE title_id = @titleId",
            new { titleId });
        return row is null ? null : new PlaybackTracks(row.AudioLanguage, row.Subtitles);
    }

    public PlaybackTracks? GetForFile(int fileId)
    {
        using var connection = db.Open();
        var row = connection.QuerySingleOrDefault<Row>(
            """
            SELECT tt.audio_language AS AudioLanguage, tt.subtitles AS Subtitles
            FROM file_titles ft
            JOIN title_tracks tt ON tt.title_id = ft.title_id
            WHERE ft.file_id = @fileId
            LIMIT 1
            """,
            new { fileId });
        return row is null ? null : new PlaybackTracks(row.AudioLanguage, row.Subtitles);
    }

    public IReadOnlySet<int> AllEditedTitleIds()
    {
        using var connection = db.Open();
        return connection.Query<int>("SELECT title_id FROM title_tracks").ToHashSet();
    }

    /// <summary>Saves a per-title override. Null or empty clears it so global Settings apply again.</summary>
    public void Set(int titleId, PlaybackTracks? tracks)
    {
        var audio = string.IsNullOrWhiteSpace(tracks?.AudioLanguage) ? null : tracks.AudioLanguage.Trim().ToLowerInvariant();
        var subs = string.IsNullOrWhiteSpace(tracks?.Subtitles) ? null : tracks.Subtitles.Trim().ToLowerInvariant();
        using var connection = db.Open();
        if (audio is null && subs is null)
        {
            connection.Execute("DELETE FROM title_tracks WHERE title_id = @titleId", new { titleId });
            return;
        }

        connection.Execute(
            """
            INSERT INTO title_tracks(title_id, audio_language, subtitles) VALUES (@titleId, @audio, @subs)
            ON CONFLICT(title_id) DO UPDATE SET audio_language = excluded.audio_language, subtitles = excluded.subtitles
            """,
            new { titleId, audio, subs });
    }

    private sealed record Row(string? AudioLanguage, string? Subtitles);
}

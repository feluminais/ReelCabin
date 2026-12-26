using System.Globalization;
using ReelCabin.Core.Library;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;

namespace ReelCabin.Desktop.Player;

/// <summary>An episode that can be played from the player.</summary>
/// <param name="Tag">Its place in the show: "S1 E6".</param>
/// <param name="Part">Which of the episode's files it is, when it has several.</param>
public sealed record FilmEpisode(int FileId, string Season, int Number, string Tag, string Name, bool Watched, int? Part = null)
{
    /// <summary>"S1 E6 · A Fishful of Dollars".</summary>
    public string Line => Part is { } part ? $"{Tag} · {Name} · Part {part}" : Name.Length > 0 ? $"{Tag} · {Name}" : Tag;
}

/// <summary>What the library knows about the film that plays.</summary>
public sealed record FilmFacts(int FileId, string Title)
{
    public int? TitleId { get; init; }

    /// <summary>The title's poster, as the image cache takes it.</summary>
    public string? PosterPath { get; init; }

    /// <summary>The episode that plays. Null for a movie.</summary>
    public string? EpisodeLine { get; init; }

    /// <summary>Every episode of the show with a file to play, in order. Empty for a movie.</summary>
    public IReadOnlyList<FilmEpisode> Episodes { get; init; } = [];

    /// <summary>Which of <see cref="Episodes"/> plays. -1 for none.</summary>
    public int Current { get; init; } = -1;

    public FilmEpisode? Next { get; init; }

    public double? CreditsStartS { get; init; }

    /// <summary><see cref="CreditsStartS"/> is a person's, set in the player.</summary>
    public bool HasOwnCredits { get; init; }

    /// <summary>The tracks kept for the title. Null when there are none.</summary>
    public PlaybackTracks? Tracks { get; init; }

    /// <summary>
    /// Asks the library about the file a player was started with. Null when it isn't the library's. Reads the database, or asks
    /// the PC with the files, so never on the UI thread.
    /// </summary>
    public static FilmFacts? Find(string film, IPlaybackSource source, ILibrary library)
    {
        if (source.FindByLocator(film) is not { } file) return null;

        var facts = new FilmFacts(file.FileId, file.Title)
        {
            TitleId = file.TitleId,
            CreditsStartS = file.CreditsStartS,
            Tracks = file.TitleTracks,
        };
        return file.TitleId is { } id && library.Title(id) is { } title ? facts.Of(title) : facts;
    }

    // The rules of the phone's episode list: seasons and episodes by number, an episode's own file or its first part, and nothing
    // that isn't there.
    internal FilmFacts Of(TitleDetailsView title)
    {
        var rows = title.Seasons.OrderBy(season => season.Number)
            .SelectMany(season => season.Episodes.OrderBy(e => e.Number).Select(row => (Season: season.Name, Row: row)))
            .ToList();
        var playing = rows.Where(e => Holds(e.Row, FileId)).Select(e => e.Row).ToList();
        var episodes = rows.Select(e => (e.Season, e.Row, File: FileOf(e.Row)))
            .Where(e => e.File is not null)
            .Select(e => new FilmEpisode(e.File!.Value, e.Season, e.Row.Number, Tag(e.Row), e.Row.Name, e.Row.Watched))
            .ToList();

        // A file can hold several episodes, so the next one is after the last of them.
        var last = playing.Count > 0 ? episodes.FindLastIndex(e => playing.Any(row => FileOf(row) == e.FileId)) : -1;
        return this with
        {
            Title = title.Name,
            PosterPath = title.PosterPath,
            EpisodeLine = LineOf(playing),
            Episodes = episodes,
            Current = playing.Count > 0 ? episodes.FindIndex(e => playing.Any(row => FileOf(row) == e.FileId)) : -1,
            Next = NextPart(playing) ?? (last >= 0 ? episodes.Skip(last + 1).FirstOrDefault(e => e.FileId != FileId) : null),
        };
    }

    private FilmEpisode? NextPart(List<EpisodeRow> playing)
    {
        if (playing is not [{ Parts: { Count: > 1 } parts } row]) return null;

        var next = parts.SkipWhile(part => part.FileId != FileId).Skip(1).FirstOrDefault(part => !part.Missing);
        return next is null ? null : new FilmEpisode(next.FileId, "", row.Number, Tag(row), row.Name, next.Watched, next.Part);
    }

    private string? LineOf(List<EpisodeRow> playing)
    {
        if (playing.Count == 0) return null;
        if (playing.Count > 1) return string.Create(CultureInfo.InvariantCulture, $"{Tag(playing[0])}–{playing[^1].Number}");

        var part = playing[0].Parts is { Count: > 1 } parts ? parts.FirstOrDefault(p => p.FileId == FileId)?.Part : null;
        return new FilmEpisode(FileId, "", playing[0].Number, Tag(playing[0]), playing[0].Name, false, part).Line;
    }

    private static bool Holds(EpisodeRow row, int fileId) =>
        row.FileId == fileId || row.Parts?.Any(part => part.FileId == fileId) == true;

    private static int? FileOf(EpisodeRow row) =>
        row is { FileId: { } own, Missing: false } ? own : row.Parts?.FirstOrDefault(part => !part.Missing)?.FileId;

    private static string Tag(EpisodeRow row) => string.Create(CultureInfo.InvariantCulture, $"S{row.Season} E{row.Number}");
}

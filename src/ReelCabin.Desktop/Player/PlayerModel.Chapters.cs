using System.Globalization;
using ReelCabin.Core.Players.BuiltIn;

namespace ReelCabin.Desktop.Player;

/// <summary>A place in the film where something begins.</summary>
/// <param name="Name">Null when it has none to show.</param>
public sealed record FilmMark(string? Name, double TimeS);

// Chapters, and the closing credits as one more part of the film.
public sealed partial class PlayerModel
{
    // A chapter this near to the credits is theirs.
    private const double SamePlaceS = 10;

    private (IReadOnlyList<PlayerChapter> Chapters, double? Credits, IReadOnlyList<FilmMark> Marks) _marked = ([], null, []);

    /// <summary>The film's chapters with their names. Empty when it has one or none.</summary>
    public IReadOnlyList<FilmMark> Chapters =>
        State.Chapters is { Count: > 1 } chapters ? chapters.Select((c, i) => new FilmMark(NameOf(c, i), c.TimeS)).ToList() : [];

    /// <summary>
    /// Every part of the film, for the gaps in the seek bar. The credits are one where no chapter starts at them. The same list as
    /// long as nothing changed.
    /// </summary>
    public IReadOnlyList<FilmMark> Marks
    {
        get
        {
            var (chapters, credits) = (State.Chapters, CreditsStartS);
            if (ReferenceEquals(chapters, _marked.Chapters) && credits == _marked.Credits) return _marked.Marks;
            var marks = Chapters.ToList();
            if (credits is { } start && !marks.Any(m => Math.Abs(m.TimeS - start) < SamePlaceS))
            {
                if (marks.Count == 0) marks.Add(new FilmMark(null, 0));
                marks.Add(new FilmMark("Credits", start));
                marks.Sort((a, b) => a.TimeS.CompareTo(b.TimeS));
            }

            _marked = (chapters, credits, marks);
            return marks;
        }
    }

    /// <summary>The number of the chapter that plays, from 0. -1 before the first.</summary>
    public int ChapterAt => PlayerRules.ChapterAt(State.Chapters, Position);

    /// <summary>The name of the chapter that plays. Null when the film has one or none.</summary>
    public string? ChapterNow =>
        State.Chapters is { Count: > 1 } chapters && ChapterAt is >= 0 and var at ? NameOf(chapters[at], at) : null;

    /// <summary>What begins last before a place. Null when it has no name.</summary>
    public string? MarkAt(double placeS) => Marks.LastOrDefault(m => m.TimeS <= placeS)?.Name;

    private static string NameOf(PlayerChapter chapter, int index) =>
        chapter.Title ?? string.Create(CultureInfo.InvariantCulture, $"Chapter {index + 1}");
}

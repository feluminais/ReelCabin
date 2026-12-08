using System.Globalization;
using Dapper;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Identification;

/// <summary>
/// OVA folders of a show ("Show OVA-1 2013", "Show OVA-2 2014") hold files numbered from E01 each, so their numbers
/// are not TMDB's. TMDB lists them as the show's specials (season 0) in air order, and the files carry no episode
/// titles. They are placed by position instead: the folders in year order against the specials in air order, the
/// files of a folder in name order. A placement is made only when exactly one run of specials fits every folder's
/// year and every file's length; anything less sure stays for review.
/// </summary>
internal static class OvaSpecials
{
    private const string DoneKey = "ova_specials";

    // The folder's year is the disc's, the special may have aired the year before or after.
    private const int YearSlack = 1;

    // TMDB's runtimes are rounded and some include the credits the file lacks.
    private const double RuntimeSlackSeconds = 180;
    private const double RuntimeSlackShare = 0.2;

    private static readonly CompareInfo Natural = CultureInfo.InvariantCulture.CompareInfo;

    /// <param name="Directory">The folder's path below the library folder.</param>
    /// <param name="Year">The year in the folder's name; null when it has none.</param>
    internal sealed record Group(string Directory, int? Year, IReadOnlyList<Member> Files);

    internal sealed record Member(int FileId, string Name, double? DurationS);

    /// <summary>The folder a file with no episode number of its own belongs to: season 0, as the parser reads an OVA.</summary>
    public static bool IsOva(ParsedMedia parsed) =>
        parsed is { Kind: MediaKind.Episode, Season: 0, Episodes.Count: 0, TmdbId: null, ImdbId: null, ShowFolder.Length: > 0 };

    /// <summary>The OVA folders among files below a show folder, for one parsed title.</summary>
    public static IReadOnlyList<Group> GroupsOf(IEnumerable<MediaFileRow> below, string title)
    {
        var key = TitleNormalizer.Normalize(title);
        return
        [
            .. below
                .Where(f => IsOva(f.Parsed) && TitleNormalizer.Normalize(f.Parsed.Title) == key)
                .GroupBy(f => f.RelPath[..f.RelPath.LastIndexOf('\\')], StringComparer.OrdinalIgnoreCase)
                .Select(g => new Group(
                    g.Key,
                    g.Select(f => f.Parsed.AirYear).FirstOrDefault(y => y is not null),
                    [.. g.Select(f => new Member(f.Id, f.RelPath[(f.RelPath.LastIndexOf('\\') + 1)..], f.DurationS))])),
        ];
    }

    /// <summary>
    /// The special that falls to the file, or null when the folders cannot be placed against the specials in one
    /// way only.
    /// </summary>
    public static EpisodeDetails? Assign(int fileId, IReadOnlyList<Group> groups, SeasonDetails specials)
    {
        var slots = groups
            .OrderBy(g => g.Year ?? int.MaxValue)
            .ThenBy(g => g.Directory, Comparer<string>.Create(Compare))
            .SelectMany(g => g.Files.OrderBy(f => f.Name, Comparer<string>.Create(Compare)).Select(f => (Group: g, File: f)))
            .ToList();
        var own = slots.FindIndex(s => s.File.FileId == fileId);
        if (own < 0) return null;

        // A short (a Chibi episode of three minutes) is no file's special, and would break the run the others make.
        var aired = specials.Episodes
            .Where(e => e.AirDate is not null && slots.Any(s => LengthFits(e, s.File)))
            .OrderBy(e => e.AirDate)
            .ThenBy(e => e.Number)
            .ToList();

        var starts = Enumerable.Range(0, Math.Max(0, aired.Count - slots.Count + 1))
            .Where(start => slots.Select((slot, i) => Fits(aired[start + i], slot.Group, slot.File)).All(fits => fits))
            .Take(2)
            .ToList();
        return starts.Count == 1 ? aired[starts[0] + own] : null;
    }

    private static bool Fits(EpisodeDetails special, Group group, Member file)
    {
        if (group.Year is { } year && Math.Abs(special.AirDate!.Value.Year - year) > YearSlack) return false;

        return LengthFits(special, file);
    }

    private static bool LengthFits(EpisodeDetails special, Member file)
    {
        if (special.RuntimeMin is not { } minutes || file.DurationS is not { } seconds) return true;

        return Math.Abs(minutes * 60 - seconds) <= Math.Max(RuntimeSlackSeconds, seconds * RuntimeSlackShare);
    }

    // "OVA-2" before "OVA-10".
    private static int Compare(string? a, string? b) => Natural.Compare(a, b, CompareOptions.NumericOrdering | CompareOptions.IgnoreCase);

    /// <summary>
    /// Libraries identified before OVA folders were placed hold their files in review. Once per library they are
    /// queued again; the ones set aside or matched by hand are not touched. Returns how many files were queued.
    /// </summary>
    public static int QueueOnce(LibraryDatabase db)
    {
        using var connection = db.Open();
        if (connection.ExecuteScalar<string?>("SELECT value FROM meta WHERE key = @key", new { key = DoneKey }) is not null) return 0;

        var waiting = connection.Query<(long Id, string ParsedJson)>(
            "SELECT id, parsed_json FROM files WHERE status = 'review' AND missing = 0").ToList();
        var queue = waiting.Where(f => IsOva(ParsedJson.Deserialize(f.ParsedJson))).Select(f => f.Id).ToList();

        using var transaction = connection.BeginTransaction();
        connection.Execute("UPDATE files SET status = 'pending' WHERE id IN @queue AND status = 'review'", new { queue }, transaction);
        connection.Execute("INSERT OR REPLACE INTO meta(key, value) VALUES (@key, '1')", new { key = DoneKey }, transaction);
        transaction.Commit();
        return queue.Count;
    }
}

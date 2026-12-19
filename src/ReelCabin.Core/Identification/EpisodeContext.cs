using ReelCabin.Core.Metadata;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Identification;

/// <summary>
/// What the episode lookup may read besides the file's own name: the folders it lies in, the other files of its show
/// folder, its length and the show's other numberings. Everything is optional: without it a file is matched by its
/// name alone, as before.
/// </summary>
public sealed record EpisodeContext
{
    public static EpisodeContext None { get; } = new();

    /// <summary>The folders between the library folder and the file, outermost first.</summary>
    public IReadOnlyList<string> Folders { get; init; } = [];

    /// <summary>The other files of the file's show folder, as parsed. Read only to tell a merged episode's end.</summary>
    public Func<IReadOnlyList<ParsedMedia>>? Neighbors { get; init; }

    /// <summary>The file's probed length in seconds, when known.</summary>
    public double? DurationS { get; init; }

    /// <summary>The show's name and the year it started, to tell a season's own words from the show's.</summary>
    public string? ShowName { get; init; }

    public int? ShowYear { get; init; }

    /// <summary>The show's season names and alternative orders. Asked only when the file's numbers do not fit.</summary>
    public Func<Task<ShowNumbering?>>? Numbering { get; init; }

    /// <summary>
    /// A stored file's folders and length, and the other files of its show folder (read only when a double file's end
    /// has to be told).
    /// </summary>
    internal static EpisodeContext Of(MediaFileRow file, double? durationS, FileStore files) => new()
    {
        Folders = FoldersOf(file.RelPath),
        DurationS = durationS,
        Neighbors = file.Parsed.ShowFolder is { Length: > 0 } showFolder
            ? () => [.. files.Below(file.FolderId, showFolder).Where(f => f.Id != file.Id).Select(f => f.Parsed)]
            : null,
    };

    /// <summary>The context with the show the file is looked up in.</summary>
    internal EpisodeContext ForShow(string name, int? year, Func<Task<ShowNumbering?>> numbering) =>
        this with { ShowName = name, ShowYear = year, Numbering = numbering };

    /// <summary>The folders of a library-relative path, outermost first, without the file name.</summary>
    public static IReadOnlyList<string> FoldersOf(string relPath)
    {
        var parts = relPath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length <= 1 ? [] : parts[..^1];
    }
}

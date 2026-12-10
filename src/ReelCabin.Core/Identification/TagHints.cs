using System.Text.RegularExpressions;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Probing;

namespace ReelCabin.Core.Identification;

/// <summary>
/// What a file's own tags name, read like a file name, for a second search when the file's name found no match.
/// Release groups often put a site's address in the title tag, and many files carry their release name there:
/// neither says more than the file name, so both are left out.
/// </summary>
internal static partial class TagHints
{
    /// <summary>The file as its tags describe it, or null when they add nothing to its name.</summary>
    public static ParsedMedia? Parse(ParsedMedia parsed, FileTags? tags)
    {
        if (tags is null) return null;

        // iTunes tags a TV episode with its show, season and episode.
        if (Usable(tags.Show) is { } show && tags.Episode is { } episode)
        {
            var season = tags.Season ?? 1;
            var same = Same(show, parsed.Title) && parsed.Season == season && parsed.Episodes.SequenceEqual([episode]);
            return same ? null : new ParsedMedia(MediaKind.Episode, show, null, season, [episode], [], parsed.ShowFolder, null, null);
        }

        // An episode's title tag names the episode, not the show.
        if (parsed.Kind == MediaKind.Episode || Usable(tags.Title) is not { } title) return null;

        var named = PathParser.Parse(Slashless().Replace(title, " ") + ".mkv", []);
        if (named.Title.Length == 0 || Same(named.Title, parsed.Title)) return null;

        return named.Kind == MediaKind.Episode
            ? named with { ShowFolder = parsed.ShowFolder }
            : named with { Kind = MediaKind.Movie, Year = named.Year ?? tags.Year };
    }

    private static string? Usable(string? text) =>
        string.IsNullOrWhiteSpace(text) || WebAddress().IsMatch(text) ? null : text.Trim();

    private static bool Same(string a, string b) => TitleNormalizer.Normalize(a) == TitleNormalizer.Normalize(b);

    // A domain ends the word: "Back.to.the.Future" names no site, "[rarbg.to]" does.
    [GeneratedRegex(@"https?://|www\.|[A-Za-z0-9]\.(?:com|net|org|info|to|ru|io|me|tv|cc|mx|re|xyz|club|site|top|biz|lol|se|nl)(?![A-Za-z0-9.])", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex WebAddress();

    // A slash in a title ("AC/DC") would read as a folder.
    [GeneratedRegex(@"[\\/]", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Slashless();
}

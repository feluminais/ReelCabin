using System.Text.RegularExpressions;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Identification;

/// <summary>
/// Reads a title that is several episode names in a row: "Extreme Spots-Squirrel Record", "Sold! + Lame and Fortune",
/// "Spot Returns The Check-Up". Releases join the names with a hyphen, a comma, "and" or nothing at all, and the same
/// characters occur inside names, so the names themselves tell where one ends and the next begins.
/// </summary>
internal static partial class JoinedNames
{
    [GeneratedRegex(@"[&♥]|[\p{L}\p{N}\p{M}'’‘`]+", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    /// <summary>
    /// The episodes a title names, when consecutive names account for every word of it and there are at least two.
    /// Of several readings the one with the fewest names is taken. Null for any other title.
    /// </summary>
    /// <param name="find">The one episode with this name (normalized), or null when none or several have it.</param>
    public static IReadOnlyList<EpisodeDetails>? Read(string title, Func<string, EpisodeDetails?> find)
    {
        var (words, separated) = Split(title);

        // read[i]: the episodes the first i words name. Null when those words are not a row of whole names.
        var read = new List<EpisodeDetails>?[words.Count + 1];
        read[0] = [];
        for (var start = 0; start < words.Count; start++)
        {
            if (read[start] is not { } before) continue;

            if (before.Count > 0 && words[start] == "and") Keep(start + 1, before);
            for (var end = start + 1; end <= words.Count; end++)
            {
                // "Gone" or "Texas" is as often a word of a longer name, so on its own it counts only between separators.
                if (end == start + 1 && !(separated[start] && separated[end])) continue;

                var name = TitleNormalizer.Normalize(string.Join(' ', words.Skip(start).Take(end - start)));
                if (find(name) is { } episode && !before.Contains(episode)) Keep(end, [.. before, episode]);
            }
        }

        return read[^1] is { Count: > 1 } all ? all : null;

        void Keep(int end, List<EpisodeDetails> episodes)
        {
            if (read[end] is not { } other || other.Count > episodes.Count) read[end] = episodes;
        }
    }

    /// <summary>The normalized words, and for each gap (the ends of the title too) whether it holds more than a space.</summary>
    private static (List<string> Words, List<bool> Separated) Split(string title)
    {
        var words = new List<string>();
        var separated = new List<bool>();
        var last = 0;
        var afterAmpersand = false;
        foreach (Match match in Word().Matches(title))
        {
            var word = TitleNormalizer.Normalize(match.Value);
            if (word.Length == 0) continue;

            // An "&" is the word "and" and a separator at once.
            var ampersand = match.Value == "&";
            separated.Add(words.Count == 0 || ampersand || afterAmpersand || title[last..match.Index].Any(c => !char.IsWhiteSpace(c)));
            words.Add(word);
            last = match.Index + match.Length;
            afterAmpersand = ampersand;
        }

        separated.Add(true);
        return (words, separated);
    }
}

using System.Buffers;
using System.Text;

namespace ReelCabin.Core.Remote;

/// <summary>
/// Checks the playlist of a playback at a lower quality before a player gets it. A player follows whatever a playlist
/// names, to any host or file, so only the lines a server of ours writes go through.
/// </summary>
public static class QualityPlaylist
{
    private const string Start = "#EXTM3U";
    private const string Length = "#EXTINF:";

    private static readonly SearchValues<char> NumberLetters = SearchValues.Create("0123456789.");

    private static readonly string[] Known =
        ["#EXT-X-PLAYLIST-TYPE:VOD", "#EXT-X-INDEPENDENT-SEGMENTS", $"#EXT-X-MAP:URI=\"{QualityNames.Init}\"", "#EXT-X-ENDLIST"];

    private static readonly string[] Numbers = ["#EXT-X-VERSION:", "#EXT-X-TARGETDURATION:", "#EXT-X-MEDIA-SEQUENCE:"];

    /// <returns>The same playlist, or null when any line of it is something else.</returns>
    public static string? Check(string playlist)
    {
        ArgumentNullException.ThrowIfNull(playlist);

        var lines = playlist.Split('\n');
        if (lines[0].TrimEnd('\r') != Start) return null;

        var safe = new StringBuilder(playlist.Length).Append(Start).Append('\n');
        foreach (var line in lines.Skip(1).Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0))
        {
            if (!IsSafe(line)) return null;

            safe.Append(line).Append('\n');
        }

        return safe.ToString();
    }

    private static bool IsSafe(string line) =>
        QualityNames.PartOf(line) is not null
        || Known.Contains(line, StringComparer.Ordinal)
        || Numbers.Any(tag => line.StartsWith(tag, StringComparison.Ordinal) && IsNumber(line.AsSpan(tag.Length)))
        || (line.StartsWith(Length, StringComparison.Ordinal) && line[^1] == ',' && IsNumber(line.AsSpan(Length.Length..^1)));

    private static bool IsNumber(ReadOnlySpan<char> text) =>
        !text.IsEmpty && !text.ContainsAnyExcept(NumberLetters) && text.Count('.') <= 1 && char.IsAsciiDigit(text[0]) && char.IsAsciiDigit(text[^1]);
}

using System.Globalization;
using System.Text.Json.Serialization;

namespace ReelCabin.Core.Remote;

/// <summary>A file's own quality and the lower ones the server can play it at.</summary>
/// <param name="SourceHeight">The picture's height in pixels.</param>
/// <param name="SourceBitsPerSecond">The whole file's average.</param>
/// <param name="Choices">Best first. None is above the file's own quality, and the list is empty when a lower one would save nothing.</param>
public sealed record QualityOffer(int SourceHeight, long SourceBitsPerSecond, IReadOnlyList<QualityOption> Choices);

/// <param name="Id">What <see cref="OpenQualityRequest.Choice"/> names, such as "720p".</param>
/// <param name="BitsPerSecond">About what it takes, picture and sound.</param>
public sealed record QualityOption(string Id, int Height, long BitsPerSecond);

/// <param name="Choice">A <see cref="QualityOption.Id"/>.</param>
/// <param name="StartS">Where the player starts, so that part is made first.</param>
/// <param name="AudioTrack">Counted from 0 among the file's audio tracks. Null for the file's own choice.</param>
public sealed record OpenQualityRequest(string? Choice, double StartS = 0, int? AudioTrack = null);

/// <param name="Session">Names the playback. It belongs to the device that opened it, and a device has one at a time.</param>
/// <param name="Playlist">The route of an HLS playlist over the whole film.</param>
/// <param name="Subtitles">The subtitles inside the file, which the playlist does not name.</param>
public sealed record OpenQualityReply(string Session, string Playlist, IReadOnlyList<QualitySubtitleFile> Subtitles);

/// <param name="Name">Its name beside the playlist, such as "0.ass".</param>
/// <param name="Language">As the video gives it, such as "eng".</param>
/// <param name="Default">The video marks it to be shown.</param>
/// <param name="Forced">It covers only foreign speech and signs.</param>
public sealed record QualitySubtitleFile(string Name, string? Language, string? Title, bool Default, bool Forced);

/// <param name="Choice">A <see cref="QualityOption.Id"/>.</param>
public sealed record SmallerCopyRequest(string? Choice);

[JsonConverter(typeof(JsonStringEnumConverter<SmallerCopyProgress>))]
public enum SmallerCopyProgress
{
    /// <summary>It is being made. Ask again.</summary>
    Working,

    /// <summary>Its bytes can be downloaded.</summary>
    Ready,

    /// <summary>It could not be made. Asking for it again tries again.</summary>
    Failed,
}

/// <summary>A copy of a file at a lower quality, made to be downloaded.</summary>
/// <param name="Copy">Names it, and is the ETag of its bytes. It belongs to the device that asked, which has one at a time.</param>
/// <param name="Percent">How much of it is made.</param>
/// <param name="SizeBytes">Null until it is ready.</param>
/// <param name="FileName">What to save it as, such as "Heat (1995) (720p).mkv".</param>
public sealed record SmallerCopyReply(string Copy, SmallerCopyProgress State, int Percent, long? SizeBytes, string FileName);

/// <summary>
/// The only names a playback at a lower quality is made of. Both ends turn a name into a number or refuse it, so no name
/// from outside is ever joined to a path or a URL.
/// </summary>
public static class QualityNames
{
    public const string Playlist = "index.m3u8";

    public const string Init = "init.mp4";

    private const string PartExtension = "m4s";
    private const int MostDigits = 6;
    private const int MostSessionLetters = 64;

    private static readonly string[] SubtitleFormats = ["ass", "srt", "sup", "mks"];

    /// <summary>Whether this can be the name of a playback: letters and digits, so it is only ever one part of a route.</summary>
    public static bool IsSession(string? name) => name is { Length: > 0 and <= MostSessionLetters } && name.All(char.IsAsciiLetterOrDigit);

    /// <summary>The number in a part's name ("12.m4s"), or null for any other name.</summary>
    public static int? PartOf(string name) => Split(name) is ({ } number, PartExtension) ? number : null;

    /// <summary>The number and format in a subtitle's name ("0.ass"), or null for any other name.</summary>
    public static (int Number, string Format)? SubtitleOf(string name) =>
        Split(name) is ({ } number, { } format) && SubtitleFormats.Contains(format, StringComparer.Ordinal) ? (number, format) : null;

    public static string SubtitleName(int number, string format) => string.Create(CultureInfo.InvariantCulture, $"{number}.{format}");

    private static (int? Number, string? Extension) Split(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        var dot = name.IndexOf('.', StringComparison.Ordinal);
        if (dot is < 1 or > MostDigits) return default;

        var digits = name.AsSpan(0, dot);
        // One spelling for each number: "007" is not a name the playlist has.
        if (digits.ContainsAnyExceptInRange('0', '9') || (dot > 1 && digits[0] == '0')) return default;

        return (int.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture), name[(dot + 1)..]);
    }
}

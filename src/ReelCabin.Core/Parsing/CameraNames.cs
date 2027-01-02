using System.Globalization;
using System.Text.RegularExpressions;

namespace ReelCabin.Core.Parsing;

/// <summary>
/// Names only a camera or a phone gives a video ("IMG_4021.MOV", "PXL_20210704_123456789.mp4"). Such a name says nothing
/// that could be a film or a show. A name someone could have typed, or a download can have, is not one of them, and
/// neither is a file whose folder is named like a film or a season.
/// </summary>
public static partial class CameraNames
{
    // What cameras and phones write. A film from somewhere else is mostly an .mkv.
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mov", ".mp4", ".m4v", ".3gp", ".3g2", ".avi", ".mts", ".m2ts",
    };

    public static bool IsMatch(string relativePath)
    {
        if (!Extensions.Contains(Path.GetExtension(relativePath))) return false;

        var stem = Path.GetFileNameWithoutExtension(relativePath);
        if (!Counter().IsMatch(stem) && !(Dated().Match(stem) is { Success: true } dated && IsMoment(dated.Groups["day"].Value, dated.Groups["time"].Value)))
            return false;

        return !EpisodeOfDsc().IsMatch(stem)
            && !relativePath.Split(['\\', '/'])[..^1].Any(folder => PathParser.IsSeasonFolder(folder) || Labelled().IsMatch(folder));
    }

    private static bool IsMoment(string day, string time) =>
        DateTime.TryParseExact(day, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date.Year >= 2000
        && (time.Length == 0 || TimeSpan.TryParseExact(time, "hhmmss", CultureInfo.InvariantCulture, out _));

    // A camera's letters and its counter, and what a copy or an edit adds to them.
    [GeneratedRegex(@"^(?:IMG_E?\d{4}|MVI_\d{4}|DSC[NF_]\d{4}|DSC\d{5}|GOPR\d{4}|G[HXPL]\d{6}|DJI_\d{4})(?: ?\(\d{1,2}\)| - Copy|_\d)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Counter();

    // "DSC_0101" is a Nikon's, and how Star Trek: Discovery's first episode is shortened.
    [GeneratedRegex(@"^DSC_0[1-5](?:0[1-9]|1[0-5])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EpisodeOfDsc();

    // The moment it was taken, which a Samsung writes alone. "VID-20210704-WA0001" is one sent over WhatsApp.
    [GeneratedRegex(@"^(?:(?:(?:VID|PXL|IMG|MVIMG)_)?(?<day>\d{8})_(?<time>\d{6})\d{0,3}(?:[._](?:TS|LS|MP|NIGHT|HDR|exported\w{0,12}|\d{1,3})){0,2}(?:~\d{1,2})?|DJI_(?<day>\d{8})(?<time>\d{6})_\d{4}_\w|VID-(?<day>\d{8})-WA\d{4}(?<time>))(?: ?\(\d{1,2}\))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Dated();

    // A folder named after one title: "Heat (1995)", "Heat {tmdb-949}".
    [GeneratedRegex(@"[\(\[](?:19|20)\d\d[\)\]]|\b(?:tmdb|imdb|tvdb)(?:id)?-", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Labelled();
}

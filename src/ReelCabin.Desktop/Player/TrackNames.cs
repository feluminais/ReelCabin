using System.Globalization;
using ReelCabin.Core.Library;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Probing;

namespace ReelCabin.Desktop.Player;

/// <summary>What the tracks of a film are called.</summary>
internal static class TrackNames
{
    /// <summary>"English 5.1", "English (SDH)", or the track's own title when its language isn't known.</summary>
    /// <param name="track">The track.</param>
    /// <param name="number">Its number among the tracks of its kind, from 1.</param>
    public static string Of(PlayerTrack track, int number)
    {
        var name = LanguageOf(track) is { } code ? Language(code)
            : string.IsNullOrWhiteSpace(track.Title) ? string.Create(CultureInfo.InvariantCulture, $"Track {number}")
            : track.Title.Trim();
        if (track.Kind == TrackKind.Audio)
            return Speakers(track.Channels) is { } speakers ? $"{name} {speakers}" : name;
        if (track.Forced) return $"{name} (forced)";
        return track.HearingImpaired ? $"{name} (SDH)" : name;
    }

    /// <summary>The track's own title, when it says more than <see cref="Of"/>: "Commentary".</summary>
    public static string? Detail(PlayerTrack track)
    {
        if (LanguageOf(track) is not { } code || string.IsNullOrWhiteSpace(track.Title)) return null;

        var title = track.Title.Trim();
        var known = new[] { Language(code), CultureName(code, c => c.NativeName), "SDH", "Forced", "Full", "Surround", "Stereo", "Mono", "5.1", "7.1", "2.0" };
        var rest = known.Aggregate(title, (left, word) => word is null ? left : left.Replace(word, "", StringComparison.OrdinalIgnoreCase));
        return rest.Any(char.IsLetterOrDigit) ? title : null;
    }

    /// <summary>The two letters of its language, or null.</summary>
    public static string? LanguageOf(PlayerTrack track) =>
        FfprobeMediaInfoProbe.NormalizeLanguage(track.Language) is { Length: > 0 } code && code != "und" ? code : null;

    /// <summary>"5.1", as discs and shops write it.</summary>
    public static string? Speakers(int? channels) => channels switch
    {
        1 => "1.0",
        2 => "2.0",
        6 => "5.1",
        8 => "7.1",
        > 0 => string.Create(CultureInfo.InvariantCulture, $"{channels} ch"),
        _ => null,
    };

    private static string Language(string code) => CultureName(code, c => c.EnglishName) ?? TitleFilter.LanguageName(code);

    private static string? CultureName(string code, Func<CultureInfo, string> name)
    {
        try
        {
            return name(CultureInfo.GetCultureInfo(code, predefinedOnly: true));
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
    }
}

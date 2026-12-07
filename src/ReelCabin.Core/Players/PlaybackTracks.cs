namespace ReelCabin.Core.Players;

/// <summary>Startup track preferences. Null lets the player choose. Subtitles can also be on or off.</summary>
public sealed record PlaybackTracks(string? AudioLanguage = null, string? Subtitles = null)
{
    public const string On = "on";
    public const string Off = "off";

    internal string? AudioCode => LanguageCode(AudioLanguage);

    internal string? SubtitleCode => Subtitles is On or Off ? null : LanguageCode(Subtitles);

    public bool IsEmpty => AudioLanguage is null && Subtitles is null;

    /// <summary>Merges a per-title override over the global Settings defaults, field by field.</summary>
    public static PlaybackTracks Resolve(PlaybackTracks? title, PlaybackTracks? global) => new(
        title?.AudioLanguage ?? global?.AudioLanguage,
        title?.Subtitles ?? global?.Subtitles);

    private static string? LanguageCode(string? value)
    {
        if (value is not { Length: 2 or 3 } || !value.All(char.IsAsciiLetter)) return null;
        var code = value.ToLowerInvariant();
        return code is "ru" or "rus" ? null : code;
    }
}

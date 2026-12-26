using System.Text.Json.Serialization;
using ReelCabin.Core.Remote;

namespace ReelCabin.Core.Settings;

[JsonConverter(typeof(JsonStringEnumConverter<ScreenCorner>))]
public enum ScreenCorner
{
    BottomRight,
    BottomLeft,
    TopRight,
    TopLeft,
}

/// <summary>What the built-in player keeps from one film to the next.</summary>
public sealed record PlayerSettings
{
    public const int MaxVolume = 100;
    public const int MaxBoost = 200;

    /// <summary>How far a skip goes, in seconds.</summary>
    public static readonly IReadOnlyList<int> SkipLengths = [5, 10, 15, 30];

    /// <summary>What films can start with on a PC that joined a library, as <see cref="IPlaybackQuality.PickAsync"/> takes it.</summary>
    public static readonly IReadOnlyList<string> Qualities = [QualityPick.Auto, QualityPick.Original, "1080p", "720p", "480p"];

    /// <summary>"Ends at" leaves the closing credits out where their start is known.</summary>
    public bool EndsAtCredits { get; init; } = true;

    public int SkipSeconds { get; init; } = 10;

    /// <summary>One of <see cref="Qualities"/>.</summary>
    public string Quality { get; init; } = QualityPick.Auto;

    /// <summary>The time beside the seek bar counts down to the end.</summary>
    public bool ShowTimeLeft { get; init; }

    /// <summary>In percent, without <see cref="VolumeBoost"/>.</summary>
    public int Volume { get; init; } = MaxVolume;

    public bool Muted { get; init; }

    /// <summary>What the volume is multiplied by, in percent, from 100 to <see cref="MaxBoost"/>.</summary>
    public int VolumeBoost { get; init; } = 100;

    public bool ReduceLoudSounds { get; init; }

    /// <summary>With subtitles off, a short skip back shows them until the film is where it was.</summary>
    public bool SubtitlesAfterSkip { get; init; } = true;

    public double SubtitleScale { get; init; } = 1;

    /// <summary>100 is the subtitles' own place at the bottom, 0 the top.</summary>
    public int SubtitlePosition { get; init; } = 100;

    /// <summary>Where the mini player was left.</summary>
    public ScreenCorner MiniCorner { get; init; }

    /// <summary>
    /// The same values with what the settings page alone sets taken from <paramref name="page"/>. The player writes the rest while
    /// a film plays, and the page may have been changed since it read them.
    /// </summary>
    public PlayerSettings WithChoicesOf(PlayerSettings page) => this with { SkipSeconds = page.SkipSeconds, Quality = page.Quality };

    /// <summary>The same values, kept within what the player takes: the file can be edited by hand.</summary>
    public PlayerSettings Kept() => this with
    {
        SkipSeconds = SkipLengths.Contains(SkipSeconds) ? SkipSeconds : 10,
        Quality = Qualities.Contains(Quality) ? Quality : QualityPick.Auto,
        Volume = Math.Clamp(Volume, 0, MaxVolume),
        VolumeBoost = Math.Clamp(VolumeBoost, 100, MaxBoost),
        SubtitleScale = double.IsFinite(SubtitleScale) ? Math.Clamp(SubtitleScale, 0.5, 2) : 1,
        SubtitlePosition = Math.Clamp(SubtitlePosition, 0, 100),
    };
}
